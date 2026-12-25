using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace BeMusicSeeker.Models.Utils;

/// <summary>一つの検索で受信した資源ファイルの末尾名を、ディレクトリ別に保持します。一つの検索スレッドだけが書き込みます。</summary>
internal sealed class EverythingResourceNames
{
    private readonly Dictionary<string, NameBlockList<byte>> namesByDirectory = new(StringComparer.Ordinal);

    private readonly Dictionary<string, NameBlockList<byte>>.AlternateLookup<ReadOnlySpan<char>> namesByDirectorySpan;

    private byte[] currentDirectory = [];

    private char[] decodedDirectory = [];

    private int currentDirectoryLength;

    private NameBlockList<byte> currentNames;

    internal EverythingResourceNames()
    {
        namesByDirectorySpan = namesByDirectory.GetAlternateLookup<ReadOnlySpan<char>>();
    }

    internal IReadOnlyDictionary<string, NameBlockList<byte>> NamesByDirectory => namesByDirectory;

    /// <summary>
    /// 拡張子を除いた末尾名をUTF-8のまま保持します。拡張子を除くと空になる名前は、参照できないため保持しません。
    /// </summary>
    /// <remarks>照合値の計算には譜面ディレクトリからの相対パスが必要で、譜面の検索が終わるまで所有者が決まらないため、名前を残します。</remarks>
    internal void Add(EverythingRow row)
    {
        EverythingText.Validate(row.Name);
        ReadOnlySpan<byte> directory = row.ParentDirectory;
        if (currentNames == null || !directory.SequenceEqual(currentDirectory.AsSpan(0, currentDirectoryLength)))
        {
            SelectDirectory(directory);
        }
        int extension = row.Name.LastIndexOf((byte)'.');
        if (extension > 0)
        {
            currentNames.Add(row.Name[..extension]);
        }
    }

    /// <summary>親が直前の行と同じなら復号を省きます。応答は親の順とは限らず、同じ親へ何度も戻るため、文字列は初めての親にだけ作ります。</summary>
    private void SelectDirectory(ReadOnlySpan<byte> directory)
    {
        if (currentDirectory.Length < directory.Length)
        {
            currentDirectory = new byte[Math.Max(1024, directory.Length)];
            decodedDirectory = new char[currentDirectory.Length];
        }
        directory.CopyTo(currentDirectory);
        currentDirectoryLength = directory.Length;
        ReadOnlySpan<char> key = decodedDirectory.AsSpan(0, EverythingText.Decode(directory, decodedDirectory));
        ref NameBlockList<byte> names = ref CollectionsMarshal.GetValueRefOrAddDefault(namesByDirectorySpan, key, out _);
        currentNames = names ??= new NameBlockList<byte>();
    }

    /// <summary>所有者を割り当てた後、名前の領域を早く回収できるように手放します。</summary>
    internal void Clear()
    {
        namesByDirectory.Clear();
        currentNames = null;
    }
}

/// <summary>一つの資源種別の、譜面ディレクトリ順の照合値です。</summary>
/// <param name="Hashes">配下すべての資源の照合値。昇順で重複はありません。</param>
/// <param name="SelfOwnedHashes">最も近い譜面ディレクトリとして所有する資源の照合値。<paramref name="Hashes"/> と同じ配列の場合があります。</param>
/// <param name="AssignedCount">所有する譜面ディレクトリがある資源の数。</param>
internal sealed record EverythingResourceOwnership(uint[][] Hashes, uint[][] SelfOwnedHashes, ulong AssignedCount);

/// <summary>
/// 資源の名前を譜面ディレクトリへ割り当て、照合値と逆引きを直接構築します。
/// </summary>
internal static class EverythingResourceIndexBuilder
{
    /// <summary>
    /// 資源を、そのディレクトリと祖先にあるすべての譜面ディレクトリへ割り当てます。
    /// </summary>
    /// <param name="chartDirectories">譜面ディレクトリ。戻り値の配列はこの順です。</param>
    /// <param name="maximumParallelism">照合値の計算に使う最大の並列度。</param>
    internal static EverythingResourceOwnership AssignOwners(string[] chartDirectories, EverythingResourceNames resources, int maximumParallelism)
    {
        var directoryIndexes = new Dictionary<string, int>(chartDirectories.Length, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < chartDirectories.Length; i++)
        {
            directoryIndexes.Add(chartDirectories[i], i);
        }

        var assignments = new List<Assignment>[chartDirectories.Length];
        ulong assignedCount = 0uL;
        foreach ((string directory, NameBlockList<byte> names) in resources.NamesByDirectory)
        {
            if (names.Count == 0)
            {
                continue;
            }
            bool isNearest = true;
            for (string owner = directory; owner != null; owner = Path.GetDirectoryName(owner))
            {
                if (!directoryIndexes.TryGetValue(owner, out int index))
                {
                    continue;
                }
                (assignments[index] ??= []).Add(CreateAssignment(directory, owner, names, isNearest));
                if (isNearest)
                {
                    assignedCount += (ulong)names.Count;
                    isNearest = false;
                }
            }
        }

        uint[][] hashes = new uint[chartDirectories.Length][];
        uint[][] selfOwnedHashes = new uint[chartDirectories.Length][];
        Parallel.For(0, chartDirectories.Length, new ParallelOptions { MaxDegreeOfParallelism = maximumParallelism },
            index => (hashes[index], selfOwnedHashes[index]) = ComputeHashes(assignments[index]));
        return new EverythingResourceOwnership(hashes, selfOwnedHashes, assignedCount);
    }

    /// <summary>
    /// 照合値から譜面ディレクトリを引く辞書を作ります。候補は <paramref name="chartDirectories"/> の順です。
    /// </summary>
    /// <remarks>
    /// キーと番号を一つの値へ詰めて並べ替え、キーごとの中間リストを作りません。上位8ビットで分けた区間は独立に並べ替えられ、
    /// 区間の順がそのまま全体の順になります。候補が一つのキーは、ディレクトリごとに一つの配列を共有します。
    /// </remarks>
    internal static Dictionary<uint, string[]> BuildReverseLookup(string[] chartDirectories, uint[][] hashes, int maximumParallelism)
    {
        const int PartitionCount = 256;
        int[] offsets = new int[PartitionCount + 1];
        foreach (uint[] directoryHashes in hashes)
        {
            foreach (uint hash in directoryHashes)
            {
                offsets[(hash >> 24) + 1]++;
            }
        }
        for (int i = 1; i < offsets.Length; i++)
        {
            offsets[i] = checked(offsets[i] + offsets[i - 1]);
        }

        ulong[] pairs = new ulong[offsets[^1]];
        int[] cursors = [.. offsets];
        for (int directoryIndex = 0; directoryIndex < hashes.Length; directoryIndex++)
        {
            foreach (uint hash in hashes[directoryIndex])
            {
                pairs[cursors[hash >> 24]++] = ((ulong)hash << 32) | (uint)directoryIndex;
            }
        }
        Parallel.For(0, PartitionCount, new ParallelOptions { MaxDegreeOfParallelism = maximumParallelism },
            partition => Array.Sort(pairs, offsets[partition], offsets[partition + 1] - offsets[partition]));

        int keyCount = 0;
        for (int i = 0; i < pairs.Length; i++)
        {
            if (i == 0 || GetHash(pairs[i]) != GetHash(pairs[i - 1]))
            {
                keyCount++;
            }
        }

        string[][] singleCandidates = Array.ConvertAll(chartDirectories, directory => new[] { directory });
        var lookup = new Dictionary<uint, string[]>(keyCount);
        for (int start = 0; start < pairs.Length;)
        {
            uint hash = GetHash(pairs[start]);
            int end = start + 1;
            while (end < pairs.Length && GetHash(pairs[end]) == hash)
            {
                end++;
            }
            if (end == start + 1)
            {
                lookup.Add(hash, singleCandidates[(uint)pairs[start]]);
            }
            else
            {
                string[] candidates = new string[end - start];
                for (int i = 0; i < candidates.Length; i++)
                {
                    candidates[i] = chartDirectories[(uint)pairs[start + i]];
                }
                lookup.Add(hash, candidates);
            }
            start = end;
        }
        return lookup;
    }

    private static uint GetHash(ulong pair) => (uint)(pair >> 32);

    /// <summary>
    /// 譜面ディレクトリからの相対接頭辞を、譜面の参照と同じ正規化（全体の先頭の空白、続く区切りの順に除く）で作ります。
    /// </summary>
    private static Assignment CreateAssignment(string directory, string owner, NameBlockList<byte> names, bool isNearest)
    {
        ReadOnlySpan<char> relative = directory.AsSpan(owner.Length).TrimStart('\\');
        if (relative.IsEmpty)
        {
            return new Assignment(string.Empty, names, isNearest, TrimsName: true);
        }
        string prefix = string.Concat(relative.TrimStart(), "\\").TrimStart('\\').ToUpperInvariant();
        return new Assignment(prefix, names, isNearest, TrimsName: false);
    }

    private static (uint[] Hashes, uint[] SelfOwnedHashes) ComputeHashes(List<Assignment> assignments)
    {
        if (assignments == null)
        {
            return ([], []);
        }
        int count = 0;
        int selfOwnedCount = 0;
        foreach (Assignment assignment in assignments)
        {
            count = checked(count + assignment.Names.Count);
            selfOwnedCount += assignment.IsNearest ? assignment.Names.Count : 0;
        }

        // 子の譜面ディレクトリがない大半の場合は、自己所有が総所有と一致するため同じ配列を使う。
        bool sharesSelfOwned = count == selfOwnedCount;
        var hashes = new List<uint>(count);
        List<uint> selfOwnedHashes = sharesSelfOwned ? null : new List<uint>(selfOwnedCount);
        Span<char> initialBuffer = stackalloc char[512];
        foreach (Assignment assignment in assignments)
        {
            foreach (ReadOnlySpan<byte> name in assignment.Names)
            {
                Span<char> buffer = name.Length <= initialBuffer.Length ? initialBuffer : new char[name.Length];
                ReadOnlySpan<char> stem = buffer[..EverythingText.Decode(name, buffer)];
                uint hash = ChartResourceKeyHash.GetLookupHash(assignment.UpperPrefix, assignment.TrimsName ? stem.TrimStart() : stem);
                if (hash == 0u)
                {
                    continue;
                }
                hashes.Add(hash);
                if (!sharesSelfOwned && assignment.IsNearest)
                {
                    selfOwnedHashes.Add(hash);
                }
            }
        }
        uint[] distinctHashes = ToSortedDistinct(hashes);
        return (distinctHashes, sharesSelfOwned ? distinctHashes : ToSortedDistinct(selfOwnedHashes));
    }

    private static uint[] ToSortedDistinct(List<uint> values)
    {
        Span<uint> span = CollectionsMarshal.AsSpan(values);
        if (span.IsEmpty)
        {
            return [];
        }
        span.Sort();
        int count = 1;
        for (int i = 1; i < span.Length; i++)
        {
            if (span[i] != span[count - 1])
            {
                span[count++] = span[i];
            }
        }
        return span[..count].ToArray();
    }

    private readonly record struct Assignment(string UpperPrefix, NameBlockList<byte> Names, bool IsNearest, bool TrimsName);
}
