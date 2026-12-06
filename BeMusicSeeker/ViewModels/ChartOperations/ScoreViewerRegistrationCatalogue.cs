#nullable enable

using System;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.Utils;

namespace BeMusicSeeker.ViewModels;

/// <summary>照会・送信の確定結果としてプロファイルに記録する除外理由です。</summary>
internal enum ScoreViewerExclusionReason
{
    Private,
    FileTooLarge,
    InvalidBms,
}

/// <summary>公開一覧・この起動で確認した登録・永続除外の照合に使う変更不能な参照です。</summary>
internal sealed record ScoreViewerRegistrationCatalogueSnapshot
{
    /// <summary>サーバーが公開一覧に含めたMD5です。</summary>
    internal FrozenSet<string> PublicHashes { get; init; } = FrozenSet<string>.Empty;

    /// <summary>この起動の個別照会・送信で確認した登録済みMD5です。</summary>
    internal ImmutableHashSet<string> RegisteredHashes { get; init; } = ImmutableHashSet.Create<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>永続化の対象として確定したMD5と除外理由です。</summary>
    internal ImmutableDictionary<string, ScoreViewerExclusionReason> Exclusions { get; init; } =
        ImmutableDictionary.Create<string, ScoreViewerExclusionReason>(StringComparer.OrdinalIgnoreCase);

    /// <summary>このMD5が登録候補から外れるかを返します。</summary>
    internal bool Contains(string md5) =>
        PublicHashes.Contains(md5) || RegisteredHashes.Contains(md5) || Exclusions.ContainsKey(md5);
}

/// <summary>一つのプロファイルで、起動中の登録情報とTSVへの永続除外を所有します。</summary>
/// <param name="exclusionsPath">プロファイル内の除外TSVの絶対パス。</param>
internal sealed class ScoreViewerRegistrationCatalogue(string exclusionsPath)
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly UTF8Encoding Utf8Input = new(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: true);
    private readonly object stateGate = new();
    private readonly object storageGate = new();
    private ScoreViewerRegistrationCatalogueSnapshot snapshot = new();
    private ImmutableDictionary<string, ScoreViewerExclusionReason>? savedExclusions;

    /// <summary>個別照会・送信で確定したMD5を通知します。発行元のロックは保持していません。</summary>
    internal event Action<string>? Changed;

    /// <summary>整合した現在の照合用参照を、集合をコピーせずに取得します。</summary>
    internal ScoreViewerRegistrationCatalogueSnapshot Snapshot => Volatile.Read(ref snapshot);

    /// <summary>初回取得した公開一覧を、その間に判明したローカルの事実と同じ参照に掲載します。</summary>
    internal void PublishPublicHashes(FrozenSet<string> hashes)
    {
        lock (stateGate)
        {
            Volatile.Write(ref snapshot, snapshot with { PublicHashes = hashes });
        }
    }

    /// <summary>確認した登録済みMD5、または永続除外の事実を確定時に反映します。</summary>
    internal void Record(string md5, ScoreViewerExclusionReason? reason = null)
    {
        lock (stateGate)
        {
            if (reason is ScoreViewerExclusionReason exclusion)
            {
                // 非公開の確認は、同じ譜面を過去に拒否した理由に優先します。
                if (snapshot.Exclusions.TryGetValue(md5, out ScoreViewerExclusionReason previous)
                    && (previous == exclusion || previous == ScoreViewerExclusionReason.Private))
                {
                    return;
                }
                Volatile.Write(ref snapshot, snapshot with { Exclusions = snapshot.Exclusions.SetItem(md5, exclusion) });
            }
            else
            {
                ImmutableHashSet<string> registered = snapshot.RegisteredHashes.Add(md5);
                if (ReferenceEquals(registered, snapshot.RegisteredHashes)) { return; }
                Volatile.Write(ref snapshot, snapshot with { RegisteredHashes = registered });
            }
        }

        PublishChanged(md5);
    }

    /// <summary>TSVを最初の成功まで明示操作ごとに読み、先に確定した事実と結合します。</summary>
    internal void LoadExclusions()
    {
        lock (storageGate)
        {
            if (savedExclusions != null) { return; }
            ImmutableDictionary<string, ScoreViewerExclusionReason> loaded = ReadExclusions();
            lock (stateGate)
            {
                ImmutableDictionary<string, ScoreViewerExclusionReason> combined = loaded;
                foreach ((string md5, ScoreViewerExclusionReason reason) in snapshot.Exclusions)
                {
                    if (!loaded.TryGetValue(md5, out ScoreViewerExclusionReason stored) || stored != ScoreViewerExclusionReason.Private)
                    {
                        combined = combined.SetItem(md5, reason);
                    }
                }
                savedExclusions = loaded;
                Volatile.Write(ref snapshot, snapshot with { Exclusions = combined });
            }
        }
    }

    /// <summary>読込みに成功したTSVへ、未保存の確定結果を原子的に反映します。</summary>
    internal void SaveExclusions()
    {
        lock (storageGate)
        {
            ImmutableDictionary<string, ScoreViewerExclusionReason> current = Snapshot.Exclusions;
            if (savedExclusions == null || ReferenceEquals(savedExclusions, current)) { return; }

            LongPathFileSystem.CreateDirectory(Path.GetDirectoryName(exclusionsPath)
                ?? throw new InvalidOperationException("The exclusion file must have a parent directory."));
            AtomicFileWriter.Write(exclusionsPath, stream =>
            {
                using var writer = new StreamWriter(stream, Utf8, leaveOpen: true) { NewLine = "\n" };
                foreach ((string md5, ScoreViewerExclusionReason reason) in current.OrderBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase))
                {
                    writer.Write(md5.ToLowerInvariant());
                    writer.Write('\t');
                    writer.WriteLine(reason);
                }
            });
            savedExclusions = current;
        }
    }

    private ImmutableDictionary<string, ScoreViewerExclusionReason> ReadExclusions()
    {
        ImmutableDictionary<string, ScoreViewerExclusionReason>.Builder loaded = ImmutableDictionary.CreateBuilder<string, ScoreViewerExclusionReason>(StringComparer.OrdinalIgnoreCase);
        FileStream stream;
        try
        {
            stream = LongPathFileSystem.OpenRead(exclusionsPath);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return loaded.ToImmutable();
        }

        using (stream)
        using (var reader = new StreamReader(stream, Utf8Input, detectEncodingFromByteOrderMarks: false))
        {
            while (reader.ReadLine() is string line)
            {
                string[] fields = line.Split('\t');
                if (fields.Length != 2 || !RightClickActionSettingsSerializer.IsValidMd5(fields[0])
                    || !Enum.TryParse(fields[1], out ScoreViewerExclusionReason reason)
                    || !Enum.IsDefined(reason) || reason.ToString() != fields[1]
                    || loaded.ContainsKey(fields[0]))
                {
                    throw new InvalidDataException("Invalid Score Viewer exclusion file.");
                }
                loaded.Add(fields[0], reason);
            }
        }
        return loaded.ToImmutable();
    }

    private void PublishChanged(string md5)
    {
        foreach (Action<string> handler in Changed?.GetInvocationList() ?? [])
        {
            try { handler(md5); }
            catch (Exception ex) { Debug.WriteLine(ex); }
        }
    }
}
