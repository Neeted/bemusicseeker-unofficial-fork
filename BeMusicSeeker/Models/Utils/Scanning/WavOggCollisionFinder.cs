using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;

namespace BeMusicSeeker.Models.Utils;

/// <summary>
/// 同じディレクトリに、拡張子を除いた名前が一致する <c>.wav</c> と <c>.ogg</c> が両方ある名前です。
/// </summary>
/// <param name="Directory">ディレクトリのパス。表記は <c>.wav</c> のファイルのものです。</param>
/// <param name="Name">拡張子を含まない名前。表記は <c>.wav</c> のファイルのものです。</param>
internal readonly record struct WavOggCollision(string Directory, string Name);

/// <summary>衝突名の列挙の結果です。成功は0組でも完全な結果で、失敗の結果は部分集合を持ちません。</summary>
internal sealed class WavOggCollisionSearchResult
{
    private WavOggCollisionSearchResult()
    {
    }

    /// <summary>列挙が完全に成功したか。</summary>
    internal bool Success { get; private init; }

    /// <summary>列挙の経路の名前（診断用）。</summary>
    internal string BackendName { get; private init; } = string.Empty;

    /// <summary>失敗の理由。成功時は空です。</summary>
    internal string FailureReason { get; private init; } = string.Empty;

    /// <summary>成功時の組。ディレクトリ、名前の序数順です。</summary>
    internal IReadOnlyList<WavOggCollision> Collisions { get; private init; } = [];

    /// <summary>列挙（問い合わせまたは走査）の所要時間。</summary>
    internal long EnumerationMs { get; private init; }

    /// <summary>列挙の後に組を照合・整列した時間。</summary>
    internal long AggregateMs { get; private init; }

    /// <summary>集計したファイルのヒット数（診断用）。ヒット数を取得できなかった失敗の結果と、未計測の結果は <see langword="null"/> で、実測の0と区別します。</summary>
    internal ulong? HitCount { get; private init; }

    internal static WavOggCollisionSearchResult Succeeded(
        string backendName, IReadOnlyList<WavOggCollision> collisions, long enumerationMs, long aggregateMs, ulong? hitCount)
        => new()
        {
            Success = true,
            BackendName = backendName ?? string.Empty,
            Collisions = collisions ?? [],
            EnumerationMs = enumerationMs,
            AggregateMs = aggregateMs,
            HitCount = hitCount
        };

    internal static WavOggCollisionSearchResult Failed(string backendName, string reason)
        => new()
        {
            Success = false,
            BackendName = backendName ?? string.Empty,
            FailureReason = string.IsNullOrWhiteSpace(reason) ? "unknown" : reason
        };
}

/// <summary>
/// 音源のパスから、同じディレクトリで拡張子なしの名前が一致する <c>.wav</c> と <c>.ogg</c> の組を集めます。
/// Everythingの応答と管理側の列挙が、同じ規則で使います。
/// </summary>
/// <remarks>
/// 名前・拡張子・ディレクトリの比較は大文字小文字を区別しません。拡張子は最後のピリオドより後ろで、拡張子なしの名前が空のファイル（<c>.wav</c>）、
/// および <c>.wav</c>・<c>.ogg</c> 以外のファイルは数えません。表記は <c>.wav</c> のファイルのものを返します。
/// 大半のディレクトリは一方の拡張子しか持たないため、受信中は名前をそのまま保持し、両方があるディレクトリだけを照合します。
/// </remarks>
internal sealed class WavOggCollisionAggregator
{
    private readonly Dictionary<string, DirectoryNames> namesByDirectory = new(StringComparer.Ordinal);

    private readonly Dictionary<string, DirectoryNames>.AlternateLookup<ReadOnlySpan<char>> namesByDirectorySpan;

    private char[] currentDirectory = [];

    private int currentDirectoryLength;

    private DirectoryNames currentNames;

    internal WavOggCollisionAggregator()
    {
        namesByDirectorySpan = namesByDirectory.GetAlternateLookup<ReadOnlySpan<char>>();
    }

    /// <summary>ファイルのパスを集計し、組をディレクトリ、名前の序数順で返します。</summary>
    /// <param name="filePaths">ファイル（ディレクトリを含まない）のパス。</param>
    internal static List<WavOggCollision> Collect(IEnumerable<string> filePaths)
    {
        var aggregator = new WavOggCollisionAggregator();
        foreach (string path in filePaths ?? [])
        {
            aggregator.Add(path);
        }
        return aggregator.BuildCollisions();
    }

    /// <summary>一つのファイルのパスを加えます。順序は問いません。</summary>
    internal void Add(ReadOnlySpan<char> path)
    {
        int separator = path.LastIndexOfAny('\\', '/');
        if (separator <= 0)
        {
            return;
        }
        ReadOnlySpan<char> name = path[(separator + 1)..];
        int dot = name.LastIndexOf('.');
        if (dot <= 0)
        {
            // ピリオドがない、または拡張子なしの名前が空。
            return;
        }
        ReadOnlySpan<char> extension = name[(dot + 1)..];
        bool isWav = extension.Equals("wav", StringComparison.OrdinalIgnoreCase);
        if (!isWav && !extension.Equals("ogg", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        // ドライブのルート直下（C:\x.wav）のディレクトリは C:\ とする。
        ReadOnlySpan<char> directory = separator == 2 && path[1] == ':' ? path[..3] : path[..separator];
        if (currentNames == null || !directory.SequenceEqual(currentDirectory.AsSpan(0, currentDirectoryLength)))
        {
            // パスは親の順とは限らず、同じ親へ何度も戻るため、文字列は初めての親にだけ作る。
            if (currentDirectory.Length < directory.Length)
            {
                currentDirectory = new char[Math.Max(512, directory.Length)];
            }
            Span<char> key = currentDirectory.AsSpan(0, directory.Length);
            directory.Replace(key, '/', '\\');
            currentDirectoryLength = directory.Length;
            ref DirectoryNames names = ref CollectionsMarshal.GetValueRefOrAddDefault(namesByDirectorySpan, key, out _);
            currentNames = names ??= new DirectoryNames();
        }
        ref NameBlockList<char> target = ref isWav ? ref currentNames.Wav : ref currentNames.Ogg;
        (target ??= new NameBlockList<char>()).Add(name[..dot]);
    }

    /// <summary>加えたファイルから組を確定し、ディレクトリ、名前の序数順で返します。</summary>
    internal List<WavOggCollision> BuildCollisions()
    {
        List<WavOggCollision> collisions = [];
        // 表記の大文字小文字だけが異なるディレクトリも、同じディレクトリとして照合する。
        foreach (IGrouping<string, KeyValuePair<string, DirectoryNames>> directory in namesByDirectory.GroupBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (!directory.Any(entry => entry.Value.Wav != null) || !directory.Any(entry => entry.Value.Ogg != null))
            {
                continue;
            }
            var wavFiles = new Dictionary<string, WavOggCollision>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, WavOggCollision>.AlternateLookup<ReadOnlySpan<char>> wavFilesByName = wavFiles.GetAlternateLookup<ReadOnlySpan<char>>();
            foreach ((string path, DirectoryNames names) in directory.Where(entry => entry.Value.Wav != null))
            {
                foreach (ReadOnlySpan<char> name in names.Wav)
                {
                    string text = name.ToString();
                    wavFiles.TryAdd(text, new WavOggCollision(path, text));
                }
            }
            foreach ((_, DirectoryNames names) in directory.Where(entry => entry.Value.Ogg != null))
            {
                foreach (ReadOnlySpan<char> name in names.Ogg)
                {
                    if (wavFilesByName.Remove(name, out _, out WavOggCollision collision))
                    {
                        collisions.Add(collision);
                    }
                }
            }
        }
        collisions.Sort(static (x, y) =>
        {
            int byDirectory = string.CompareOrdinal(x.Directory, y.Directory);
            return byDirectory != 0 ? byDirectory : string.CompareOrdinal(x.Name, y.Name);
        });
        return collisions;
    }

    private sealed class DirectoryNames
    {
        internal NameBlockList<char> Wav;

        internal NameBlockList<char> Ogg;
    }
}

/// <summary>
/// 登録BMSルートの配下にある、同名の <c>.wav</c> と <c>.ogg</c> の組を列挙します。
/// Everythingを利用できる場合は索引から、利用できない場合は管理側の列挙で、同じ範囲を同じ規則で集めます。
/// </summary>
internal static class WavOggCollisionFinder
{
    private const string AudioGroupName = "wav_ogg";

    private const string ManagedBackendName = "fast";

    private static readonly string[] AudioExtensions = [".wav", ".ogg"];

    /// <summary>
    /// 組を列挙します。範囲と除外はライブラリの走査と同じ（登録ルートの配下全体）です。
    /// </summary>
    /// <remarks>
    /// <paramref name="rootFileEnumerator"/> があればそれだけで列挙し、Everythingを使いません。なければEverythingで列挙し、
    /// 結果の採用と切替えは <see cref="SelectResult"/> に従います。登録ルートが存在しないなど、列挙が不完全な場合は失敗です。
    /// Everythingから管理側の列挙へ切り替えたときは、その理由を診断ログへ残し、管理側も失敗した場合は失敗の理由にEverything側の理由を含めます。
    /// </remarks>
    /// <param name="rootDirectories">登録BMSルート。</param>
    /// <param name="everythingClient">Everythingへの問い合わせの入口。</param>
    /// <param name="rootFileEnumerator">呼出し元が所有する列挙役。本番では <see langword="null"/> です。</param>
    internal static WavOggCollisionSearchResult Find(
        IEnumerable<string> rootDirectories,
        EverythingClient everythingClient,
        IRootFileEnumerator rootFileEnumerator = null)
    {
        List<string> requested = [.. rootDirectories ?? []];
        if (rootFileEnumerator != null)
        {
            return EnumerateManaged(rootFileEnumerator, requested);
        }

        var rootState = new RootFileEnumerationResult();
        List<string> roots = RootFileEnumerationService.NormalizeExecutionRoots(requested, rootState);
        if (!rootState.IsComplete)
        {
            // 管理側の列挙でも同じ登録ルートが不完全になるため、切り替えずに失敗とする。
            return WavOggCollisionSearchResult.Failed(ManagedBackendName, RootFileEnumerationService.GetNonAuthoritativeReason(rootState));
        }
        if (roots.Count == 0)
        {
            return WavOggCollisionSearchResult.Succeeded(ManagedBackendName, [], 0L, 0L, hitCount: 0UL);
        }

        WavOggCollisionSearchResult everything = FindWithEverything(roots, everythingClient);
        WavOggCollisionSearchResult selected = SelectResult(everything, () => EnumerateManaged(new FastRootFileEnumerator(), roots));
        if (!ReferenceEquals(selected, everything))
        {
            // Everythingから管理側の列挙へ切り替えた。理由を残し、管理側も失敗した場合は両方の理由を失敗に含める。
            LogFallback(everything.FailureReason, selected);
            if (!selected.Success)
            {
                selected = WavOggCollisionSearchResult.Failed(
                    selected.BackendName, selected.FailureReason + " (everything: " + everything.FailureReason + ")");
            }
        }
        return selected;
    }

    private static void LogFallback(string everythingReason, WavOggCollisionSearchResult managed)
    {
        try
        {
            Ribbit.Logging.NLogWrapper.FileLogger?.Info(
                "wav_ogg_collisions fallback=managed everythingReason={0} managedSuccess={1} managedHits={2} managedReason={3}",
                everythingReason, managed.Success, managed.HitCount?.ToString() ?? "unknown", managed.FailureReason);
        }
        catch
        {
            // 診断出力で探索の成功・失敗を変えない。
        }
    }

    /// <summary>
    /// Everythingの結果を採用するか、管理側の列挙へ切り替えるか、探索の失敗とするかを選びます。
    /// </summary>
    /// <remarks>
    /// 成功は組が0件でも完全な結果として採用し、管理側で確かめ直しません。
    /// Everythingを利用できない場合と問い合わせの失敗だけ、<paramref name="fallbackFactory"/> を一回実行します。
    /// </remarks>
    /// <param name="everything">Everythingによる列挙の結果。</param>
    /// <param name="fallbackFactory">管理側の列挙を実行する処理。</param>
    internal static WavOggCollisionSearchResult SelectResult(
        WavOggCollisionSearchResult everything,
        Func<WavOggCollisionSearchResult> fallbackFactory)
    {
        if (everything != null && everything.Success)
        {
            return everything;
        }
        return fallbackFactory?.Invoke()
            ?? WavOggCollisionSearchResult.Failed(ManagedBackendName, "enumeration_result_missing");
    }

    private static WavOggCollisionSearchResult FindWithEverything(IReadOnlyList<string> roots, EverythingClient everythingClient)
    {
        var aggregator = new WavOggCollisionAggregator();
        char[] buffer = new char[512];
        var query = new EverythingQuery(EverythingQueryBuilder.BuildFilesQuery([.. roots], AudioExtensions), folders: false, includeLastWriteTime: false, row =>
        {
            if (buffer.Length < row.Path.Length)
            {
                buffer = new char[row.Path.Length];
            }
            aggregator.Add(buffer.AsSpan(0, EverythingText.Decode(row.Path, buffer)));
        });
        try
        {
            everythingClient.CreateSession().Execute(query);
        }
        catch (EverythingQueryException ex)
        {
            return WavOggCollisionSearchResult.Failed(EverythingRootFileEnumerator.EverythingBackendName, ex.Reason);
        }
        var aggregateStopwatch = Stopwatch.StartNew();
        List<WavOggCollision> collisions = aggregator.BuildCollisions();
        return WavOggCollisionSearchResult.Succeeded(
            EverythingRootFileEnumerator.EverythingBackendName, collisions, query.ElapsedMs, aggregateStopwatch.ElapsedMilliseconds, query.HitCount);
    }

    private static WavOggCollisionSearchResult EnumerateManaged(IRootFileEnumerator enumerator, IEnumerable<string> roots)
    {
        RootFileEnumerationGroup[] groups = [new RootFileEnumerationGroup(AudioGroupName, AudioExtensions)];
        RootFileEnumerationResult enumeration = enumerator.EnumerateFiles(roots, groups, verboseLog: false);
        string backend = string.IsNullOrWhiteSpace(enumeration?.BackendName) ? ManagedBackendName : enumeration.BackendName;
        if (!RootFileEnumerationService.IsAuthoritativeComplete(enumeration))
        {
            return WavOggCollisionSearchResult.Failed(backend, RootFileEnumerationService.GetNonAuthoritativeReason(enumeration));
        }
        var aggregateStopwatch = Stopwatch.StartNew();
        List<WavOggCollision> collisions = WavOggCollisionAggregator.Collect(enumeration.GetPaths(AudioGroupName));
        aggregateStopwatch.Stop();
        return WavOggCollisionSearchResult.Succeeded(
            backend, collisions, enumeration.EnumerationMs, aggregateStopwatch.ElapsedMilliseconds, (ulong)enumeration.GetPaths(AudioGroupName).Count);
    }
}
