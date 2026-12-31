using System;
using System.Collections.Generic;
using System.IO;
using BeMusicSeeker.Models.Utils;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

/// <summary>一種類の資源（音声・画像・動画のどれか）について、譜面フォルダ一つから外す照合値と、足す照合値です。</summary>
internal sealed class ResourceCategoryDelta
{
    /// <summary>配下すべての照合値から外す値です。</summary>
    internal List<uint> RemovedAll { get; } = [];

    /// <summary>最寄りの譜面フォルダとして所有する照合値から外す値です。</summary>
    internal List<uint> RemovedSelfOwned { get; } = [];

    /// <summary>配下すべての照合値へ足す値です。</summary>
    internal List<uint> AddedAll { get; } = [];

    /// <summary>最寄りの譜面フォルダとして所有する照合値へ足す値です。</summary>
    internal List<uint> AddedSelfOwned { get; } = [];
}

/// <summary>資源索引の Entry 一件へ適用する差分です。Entry がなければ、足す値だけで新しく作ります。</summary>
/// <param name="directoryPath">Entry の譜面フォルダです。</param>
internal sealed class DirectoryResourceDelta(string directoryPath)
{
    internal string DirectoryPath { get; } = directoryPath;

    internal ResourceCategoryDelta Audio { get; } = new();

    internal ResourceCategoryDelta Image { get; } = new();

    internal ResourceCategoryDelta Movie { get; } = new();
}

/// <summary>
/// 一つの操作の前後で、どのフォルダが資源索引の Entry を持つかを表します。ファイルシステムには触れません。
/// </summary>
/// <remarks>フォルダは末尾の区切りを除いた正規化済みパスで渡します。移動は、互いに入れ子でない成功済みの移動だけを渡します。</remarks>
internal sealed class ResourceEntryTransition
{
    private readonly Func<string, bool> hadEntry;
    private readonly Dictionary<string, string> oldPathsByMovedPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> vacatedScopes = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="hadEntry">変更前の索引に、指定したフォルダの Entry があるかを返します。</param>
    /// <param name="moves">移動・改名したフォルダの旧新パス。</param>
    /// <param name="removedScopes">配下の Entry をすべて失うフォルダ（削除したフォルダと統合元）。</param>
    internal ResourceEntryTransition(
        Func<string, bool> hadEntry,
        IEnumerable<LibraryFolderPathChange> moves,
        IEnumerable<string> removedScopes)
    {
        this.hadEntry = hadEntry ?? throw new ArgumentNullException(nameof(hadEntry));
        foreach (LibraryFolderPathChange move in moves ?? [])
        {
            oldPathsByMovedPath[move.NewFolderPath] = move.OldFolderPath;
            vacatedScopes.Add(move.OldFolderPath);
        }
        vacatedScopes.UnionWith(removedScopes ?? []);
    }

    /// <summary>最後の譜面を失い、自身の Entry だけがなくなるフォルダです。配下の Entry は残ります。</summary>
    internal HashSet<string> Lost { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>最初の譜面が入り、Entry を新しく作るフォルダです。</summary>
    internal HashSet<string> Gained { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 統合元に譜面ファイルが残ったフォルダです。Entry は作り直しませんが、資源の最寄りの所有者ではあるため、
    /// 残った資源を祖先の自己所有へ入れません。
    /// </summary>
    internal HashSet<string> RetainedWithoutEntry { get; } = new(StringComparer.OrdinalIgnoreCase);

    internal bool HadEntry(string directory) => hadEntry(directory);

    /// <summary>変更後に、フォルダが資源の所有者になるかを返します。</summary>
    internal bool OwnsAfter(string directory)
    {
        if (Gained.Contains(directory)) { return true; }
        if (Lost.Contains(directory)) { return false; }
        if (TryGetOldPath(directory, out string oldPath)) { return hadEntry(oldPath); }
        return IsVacated(directory) ? RetainedWithoutEntry.Contains(directory) : hadEntry(directory);
    }

    /// <summary>
    /// 差分を当てる Entry かどうかを返します。新しく作る Entry と、移動・除去の範囲の外に残る Entry が該当します。
    /// 移動した配下の Entry は照合値が変わらず、丸ごと移すため含みません。
    /// </summary>
    internal bool ReceivesDelta(string directory)
        => Gained.Contains(directory)
            || (hadEntry(directory) && !Lost.Contains(directory) && !IsVacated(directory));

    /// <summary>指定したフォルダの厳密な上位に、差分を当てる Entry があるかを返します。</summary>
    internal bool HasReceivingAncestor(string directory)
    {
        for (string ancestor = Path.GetDirectoryName(directory); !string.IsNullOrEmpty(ancestor); ancestor = Path.GetDirectoryName(ancestor))
        {
            if (ReceivesDelta(ancestor)) { return true; }
        }
        return false;
    }

    /// <summary>移動先のフォルダまたはファイルを、移動前のパスへ読み替えます。移動していないパスは同じ値を返します。</summary>
    internal string ToOldPath(string path) => TryGetOldPath(path, out string oldPath) ? oldPath : path;

    private bool TryGetOldPath(string path, out string oldPath)
    {
        if (oldPathsByMovedPath.Count > 0)
        {
            for (string scope = path; !string.IsNullOrEmpty(scope); scope = Path.GetDirectoryName(scope))
            {
                if (oldPathsByMovedPath.TryGetValue(scope, out string oldScope))
                {
                    oldPath = string.Concat(oldScope, path.AsSpan(scope.Length));
                    return true;
                }
            }
        }
        oldPath = null;
        return false;
    }

    private bool IsVacated(string directory)
    {
        if (vacatedScopes.Count > 0)
        {
            for (string scope = directory; !string.IsNullOrEmpty(scope); scope = Path.GetDirectoryName(scope))
            {
                if (vacatedScopes.Contains(scope)) { return true; }
            }
        }
        return false;
    }
}

/// <summary>
/// 変更に触れた資源ファイルのパスから、影響を受ける Entry ごとの差分を作ります。ファイルシステムとロックには触れません。
/// </summary>
/// <remarks>
/// 旧パスの所属は変更前の Entry で、新パスの所属は変更後の Entry で決めます。除去と追加は全操作の分を集めてから一回で適用するため、
/// 操作の順序によらず、同じファイルを重ねて渡しても結果は変わりません。場所も所有者も変わらないファイルは渡す必要がありません。
/// </remarks>
internal sealed class ResourceOwnershipDeltaBuilder(ResourceEntryTransition transition)
{
    private readonly Dictionary<string, DirectoryResourceDelta> deltas = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>変更前の所属を外すファイルを加えます。資源でないファイルは無視します。</summary>
    internal void Remove(IEnumerable<string> filePaths) => Assign(filePaths, isAddition: false);

    /// <summary>変更後の所属を足すファイルを加えます。資源でないファイルは無視します。</summary>
    internal void Add(IEnumerable<string> filePaths) => Assign(filePaths, isAddition: true);

    /// <summary>新しく作る Entry を、資源がない場合も含めて一件ずつ持つ差分を返します。</summary>
    internal IReadOnlyCollection<DirectoryResourceDelta> Build()
    {
        foreach (string directory in transition.Gained) { GetDelta(directory); }
        return deltas.Values;
    }

    private void Assign(IEnumerable<string> filePaths, bool isAddition)
    {
        string currentDirectory = null;
        List<(string UpperPrefix, DirectoryResourceDelta Delta, bool IsNearest)> owners = [];
        foreach (string filePath in filePaths ?? [])
        {
            string extension = Path.GetExtension(filePath);
            Func<DirectoryResourceDelta, ResourceCategoryDelta> category =
                ChartResourceExtensions.IsAudioExtension(extension) ? static delta => delta.Audio
                : ChartResourceExtensions.IsImageExtension(extension) ? static delta => delta.Image
                : ChartResourceExtensions.IsMovieExtension(extension) ? static delta => delta.Movie
                : null;
            if (category == null) { continue; }
            string path = LongPathFileSystem.NormalizePathForStorage(filePath);
            ReadOnlySpan<char> directory = Path.GetDirectoryName(path.AsSpan());
            if (currentDirectory == null || !directory.SequenceEqual(currentDirectory))
            {
                currentDirectory = directory.ToString();
                CollectOwners(currentDirectory, isAddition, owners);
            }
            ReadOnlySpan<char> stem = Path.GetFileNameWithoutExtension(path.AsSpan());
            if (stem.IsEmpty) { continue; }
            foreach ((string upperPrefix, DirectoryResourceDelta delta, bool isNearest) in owners)
            {
                uint hash = ChartResourceKeyHash.GetLookupHash(upperPrefix, stem);
                ResourceCategoryDelta values = category(delta);
                (isAddition ? values.AddedAll : values.RemovedAll).Add(hash);
                if (isNearest) { (isAddition ? values.AddedSelfOwned : values.RemovedSelfOwned).Add(hash); }
            }
        }
    }

    private void CollectOwners(
        string directory,
        bool isAddition,
        List<(string UpperPrefix, DirectoryResourceDelta Delta, bool IsNearest)> owners)
    {
        owners.Clear();
        bool isNearest = true;
        for (string owner = directory; !string.IsNullOrEmpty(owner); owner = Path.GetDirectoryName(owner))
        {
            if (!(isAddition ? transition.OwnsAfter(owner) : transition.HadEntry(owner))) { continue; }
            if (transition.ReceivesDelta(owner))
            {
                owners.Add((EverythingResourceIndexBuilder.CreateUpperPrefix(directory, owner), GetDelta(owner), isNearest));
            }
            // 差分を当てない所有者（移動・除去の範囲の中）でも、最寄りであれば祖先の自己所有にはしません。
            isNearest = false;
        }
    }

    private DirectoryResourceDelta GetDelta(string directory)
    {
        if (!deltas.TryGetValue(directory, out DirectoryResourceDelta delta))
        {
            delta = new DirectoryResourceDelta(directory);
            deltas.Add(directory, delta);
        }
        return delta;
    }
}
