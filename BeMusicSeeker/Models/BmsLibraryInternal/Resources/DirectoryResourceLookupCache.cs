using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using BeMusicSeeker.Models.Utils;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

internal sealed class DirectoryResourceLookupCache
{
    internal readonly struct ReverseLookupMutationResult(
        bool changed,
        int addedDirectoryCount,
        int removedDirectoryCount,
        int replacedDirectoryCount,
        int updatedHashCount,
        bool cancelledWarmup,
        bool maintainedFullReverseLookup,
        bool requiresDeferredWarmup)
    {
        public static ReverseLookupMutationResult Empty => new(
            changed: false,
            addedDirectoryCount: 0,
            removedDirectoryCount: 0,
            replacedDirectoryCount: 0,
            updatedHashCount: 0,
            cancelledWarmup: false,
            maintainedFullReverseLookup: false,
            requiresDeferredWarmup: false);

        public bool Changed { get; } = changed;

        public int AddedDirectoryCount { get; } = addedDirectoryCount;

        public int RemovedDirectoryCount { get; } = removedDirectoryCount;

        public int ReplacedDirectoryCount { get; } = replacedDirectoryCount;

        /// <summary>逆引きのハッシュ候補を更新した遷移の回数です。</summary>
        /// <remarks>
        /// ディレクトリの差替えでは、同じハッシュでも除去と追加をそれぞれ一回と数えるため、正味の書込み件数ではありません。
        /// 最終の候補一覧が同一でも遷移として数えます。パスの書換えでは、候補が実際に変わったハッシュごとに一回と数えます。
        /// </remarks>
        public int UpdatedHashCount { get; } = updatedHashCount;

        public bool CancelledWarmup { get; } = cancelledWarmup;

        public bool MaintainedFullReverseLookup { get; } = maintainedFullReverseLookup;

        public bool RequiresDeferredWarmup { get; } = requiresDeferredWarmup;

        public ReverseLookupMutationResult Combine(ReverseLookupMutationResult other)
        {
            if (!Changed)
            {
                return other;
            }
            if (!other.Changed)
            {
                return this;
            }
            return new ReverseLookupMutationResult(
                changed: true,
                addedDirectoryCount: AddedDirectoryCount + other.AddedDirectoryCount,
                removedDirectoryCount: RemovedDirectoryCount + other.RemovedDirectoryCount,
                replacedDirectoryCount: ReplacedDirectoryCount + other.ReplacedDirectoryCount,
                updatedHashCount: UpdatedHashCount + other.UpdatedHashCount,
                cancelledWarmup: CancelledWarmup || other.CancelledWarmup,
                maintainedFullReverseLookup: MaintainedFullReverseLookup && other.MaintainedFullReverseLookup,
                requiresDeferredWarmup: RequiresDeferredWarmup || other.RequiresDeferredWarmup);
        }
    }

    internal sealed class Entry
    {
        private readonly uint[] audioRelativePathHashArray;

        private readonly uint[] imageRelativePathHashArray;

        private readonly uint[] movieRelativePathHashArray;

        private readonly uint[] selfOwnedAudioRelativePathHashArray;

        private readonly uint[] selfOwnedImageRelativePathHashArray;

        private readonly uint[] selfOwnedMovieRelativePathHashArray;

        private ISet<uint> audioRelativePathHashes;

        private ISet<uint> imageRelativePathHashes;

        private ISet<uint> movieRelativePathHashes;

        private ISet<uint> selfOwnedAudioRelativePathHashes;

        private ISet<uint> selfOwnedImageRelativePathHashes;

        private ISet<uint> selfOwnedMovieRelativePathHashes;

        public ISet<uint> AudioRelativePathHashes => GetOrCreateReadOnlySet(ref audioRelativePathHashes, audioRelativePathHashArray);

        public ISet<uint> ImageRelativePathHashes => GetOrCreateReadOnlySet(ref imageRelativePathHashes, imageRelativePathHashArray);

        public ISet<uint> MovieRelativePathHashes => GetOrCreateReadOnlySet(ref movieRelativePathHashes, movieRelativePathHashArray);

        public ISet<uint> SelfOwnedAudioRelativePathHashes => GetOrCreateReadOnlySet(ref selfOwnedAudioRelativePathHashes, selfOwnedAudioRelativePathHashArray);

        public ISet<uint> SelfOwnedImageRelativePathHashes => GetOrCreateReadOnlySet(ref selfOwnedImageRelativePathHashes, selfOwnedImageRelativePathHashArray);

        public ISet<uint> SelfOwnedMovieRelativePathHashes => GetOrCreateReadOnlySet(ref selfOwnedMovieRelativePathHashes, selfOwnedMovieRelativePathHashArray);

        public uint[] AudioRelativePathHashArray => [.. audioRelativePathHashArray];

        public uint[] ImageRelativePathHashArray => [.. imageRelativePathHashArray];

        public uint[] MovieRelativePathHashArray => [.. movieRelativePathHashArray];

        public uint[] SelfOwnedAudioRelativePathHashArray => [.. selfOwnedAudioRelativePathHashArray];

        public uint[] SelfOwnedImageRelativePathHashArray => [.. selfOwnedImageRelativePathHashArray];

        public uint[] SelfOwnedMovieRelativePathHashArray => [.. selfOwnedMovieRelativePathHashArray];

        /// <summary>音声の全照合値と自己所有の照合値を、複製せずに返します。呼出し元は配列を変更しません。</summary>
        internal (uint[] All, uint[] SelfOwned) AudioHashes => (audioRelativePathHashArray, selfOwnedAudioRelativePathHashArray);

        /// <summary>画像の全照合値と自己所有の照合値を、複製せずに返します。呼出し元は配列を変更しません。</summary>
        internal (uint[] All, uint[] SelfOwned) ImageHashes => (imageRelativePathHashArray, selfOwnedImageRelativePathHashArray);

        /// <summary>動画の全照合値と自己所有の照合値を、複製せずに返します。呼出し元は配列を変更しません。</summary>
        internal (uint[] All, uint[] SelfOwned) MovieHashes => (movieRelativePathHashArray, selfOwnedMovieRelativePathHashArray);

        /// <summary>
        /// フォルダが自身で所有する音声キー（整列・重複排除済み）を、複製せずに読み取り専用で返します。
        /// 大規模な走査で、フォルダごとの配列の複製を避けるための口です。呼出し側は内容を書き換えられません。
        /// </summary>
        internal ReadOnlyMemory<uint> SelfOwnedAudioRelativePathHashMemory => selfOwnedAudioRelativePathHashArray;

        public int AudioFileNameHashCount => audioRelativePathHashArray.Length;

        public int ImageFileNameHashCount => imageRelativePathHashArray.Length;

        public int MovieFileNameHashCount => movieRelativePathHashArray.Length;

        public bool ContainsAudioRelativePathHash(uint hash)
        {
            return ContainsSortedHash(audioRelativePathHashArray, hash);
        }

        public bool ContainsImageRelativePathHash(uint hash)
        {
            return ContainsSortedHash(imageRelativePathHashArray, hash);
        }

        public bool ContainsMovieRelativePathHash(uint hash)
        {
            return ContainsSortedHash(movieRelativePathHashArray, hash);
        }

        /// <summary>
        /// Enumerates audio hashes without exposing the immutable backing array.
        /// </summary>
        internal IEnumerable<uint> EnumerateAudioRelativePathHashes()
        {
            foreach (uint hash in audioRelativePathHashArray)
            {
                yield return hash;
            }
        }

        /// <summary>
        /// Enumerates image hashes without exposing the immutable backing array.
        /// </summary>
        internal IEnumerable<uint> EnumerateImageRelativePathHashes()
        {
            foreach (uint hash in imageRelativePathHashArray)
            {
                yield return hash;
            }
        }

        /// <summary>
        /// Enumerates movie hashes without exposing the immutable backing array.
        /// </summary>
        internal IEnumerable<uint> EnumerateMovieRelativePathHashes()
        {
            foreach (uint hash in movieRelativePathHashArray)
            {
                yield return hash;
            }
        }

        public Entry()
            : this([], [], [], [], [], [])
        {
        }

        public Entry(
            IEnumerable<uint> audioRelativePathHashes,
            IEnumerable<uint> imageRelativePathHashes,
            IEnumerable<uint> movieRelativePathHashes,
            IEnumerable<uint> selfOwnedAudioRelativePathHashes = null,
            IEnumerable<uint> selfOwnedImageRelativePathHashes = null,
            IEnumerable<uint> selfOwnedMovieRelativePathHashes = null)
            : this(
                audioRelativePathHashes,
                imageRelativePathHashes,
                movieRelativePathHashes,
                selfOwnedAudioRelativePathHashes,
                selfOwnedImageRelativePathHashes,
                selfOwnedMovieRelativePathHashes,
                trustSortedDistinctArrays: false,
                takeOwnership: false)
        {
        }

        private Entry(
            IEnumerable<uint> audioRelativePathHashes,
            IEnumerable<uint> imageRelativePathHashes,
            IEnumerable<uint> movieRelativePathHashes,
            IEnumerable<uint> selfOwnedAudioRelativePathHashes,
            IEnumerable<uint> selfOwnedImageRelativePathHashes,
            IEnumerable<uint> selfOwnedMovieRelativePathHashes,
            bool trustSortedDistinctArrays,
            bool takeOwnership)
        {
            audioRelativePathHashArray = MaterializeHashes(audioRelativePathHashes, trustSortedDistinctArrays, takeOwnership);
            imageRelativePathHashArray = MaterializeHashes(imageRelativePathHashes, trustSortedDistinctArrays, takeOwnership);
            movieRelativePathHashArray = MaterializeHashes(movieRelativePathHashes, trustSortedDistinctArrays, takeOwnership);
            selfOwnedAudioRelativePathHashArray = selfOwnedAudioRelativePathHashes == null
                ? audioRelativePathHashArray
                : MaterializeHashes(selfOwnedAudioRelativePathHashes, trustSortedDistinctArrays, takeOwnership);
            selfOwnedImageRelativePathHashArray = selfOwnedImageRelativePathHashes == null
                ? imageRelativePathHashArray
                : MaterializeHashes(selfOwnedImageRelativePathHashes, trustSortedDistinctArrays, takeOwnership);
            selfOwnedMovieRelativePathHashArray = selfOwnedMovieRelativePathHashes == null
                ? movieRelativePathHashArray
                : MaterializeHashes(selfOwnedMovieRelativePathHashes, trustSortedDistinctArrays, takeOwnership);
        }

        internal static Entry FromSortedDistinctArrays(
            IEnumerable<uint> audioRelativePathHashes,
            IEnumerable<uint> imageRelativePathHashes,
            IEnumerable<uint> movieRelativePathHashes,
            IEnumerable<uint> selfOwnedAudioRelativePathHashes = null,
            IEnumerable<uint> selfOwnedImageRelativePathHashes = null,
            IEnumerable<uint> selfOwnedMovieRelativePathHashes = null,
            bool takeOwnership = false)
        {
            return new Entry(
                audioRelativePathHashes,
                imageRelativePathHashes,
                movieRelativePathHashes,
                selfOwnedAudioRelativePathHashes,
                selfOwnedImageRelativePathHashes,
                selfOwnedMovieRelativePathHashes,
                trustSortedDistinctArrays: true,
                takeOwnership);
        }

        public Entry Clone()
        {
            return new Entry(
                audioRelativePathHashArray,
                imageRelativePathHashArray,
                movieRelativePathHashArray,
                selfOwnedAudioRelativePathHashArray,
                selfOwnedImageRelativePathHashArray,
                selfOwnedMovieRelativePathHashArray);
        }

        private static uint[] MaterializeHashes(
            IEnumerable<uint> hashes,
            bool trustSortedDistinctArrays = false,
            bool takeOwnership = false)
        {
            if (hashes == null)
            {
                return [];
            }
            uint[] hashArray = hashes as uint[] ?? [.. hashes];
            if (trustSortedDistinctArrays)
            {
                return takeOwnership ? hashArray : [.. hashArray];
            }
            if (hashArray.Length <= 1)
            {
                return takeOwnership ? hashArray : [.. hashArray];
            }
            uint[] sorted = [.. hashArray.Distinct()];
            Array.Sort(sorted);
            return sorted;
        }

        internal bool SemanticallyEquals(Entry other)
        {
            return other != null
                && audioRelativePathHashArray.SequenceEqual(other.audioRelativePathHashArray)
                && imageRelativePathHashArray.SequenceEqual(other.imageRelativePathHashArray)
                && movieRelativePathHashArray.SequenceEqual(other.movieRelativePathHashArray)
                && selfOwnedAudioRelativePathHashArray.SequenceEqual(other.selfOwnedAudioRelativePathHashArray)
                && selfOwnedImageRelativePathHashArray.SequenceEqual(other.selfOwnedImageRelativePathHashArray)
                && selfOwnedMovieRelativePathHashArray.SequenceEqual(other.selfOwnedMovieRelativePathHashArray);
        }

        private static HashSet<uint> CreateHashSet(IEnumerable<uint> hashes)
        {
            return hashes == null ? [] : [.. hashes];
        }

        private static ISet<uint> GetOrCreateReadOnlySet(ref ISet<uint> target, uint[] hashes)
        {
            ISet<uint> current = Volatile.Read(ref target);
            if (current != null)
            {
                return current;
            }
            ISet<uint> created = new ReadOnlySet(CreateHashSet(hashes));
            return Interlocked.CompareExchange(ref target, created, null) ?? created;
        }

        private sealed class ReadOnlySet(HashSet<uint> values) : ISet<uint>
        {
            public int Count => values.Count;
            public bool IsReadOnly => true;
            bool ISet<uint>.Add(uint item) => throw new NotSupportedException();
            void ICollection<uint>.Add(uint item) => throw new NotSupportedException();
            public void Clear() => throw new NotSupportedException();
            public bool Contains(uint item) => values.Contains(item);
            public void CopyTo(uint[] array, int arrayIndex) => values.CopyTo(array, arrayIndex);
            public void ExceptWith(IEnumerable<uint> other) => throw new NotSupportedException();
            public IEnumerator<uint> GetEnumerator() => values.GetEnumerator();
            public void IntersectWith(IEnumerable<uint> other) => throw new NotSupportedException();
            public bool IsProperSubsetOf(IEnumerable<uint> other) => values.IsProperSubsetOf(other);
            public bool IsProperSupersetOf(IEnumerable<uint> other) => values.IsProperSupersetOf(other);
            public bool IsSubsetOf(IEnumerable<uint> other) => values.IsSubsetOf(other);
            public bool IsSupersetOf(IEnumerable<uint> other) => values.IsSupersetOf(other);
            public bool Overlaps(IEnumerable<uint> other) => values.Overlaps(other);
            public bool Remove(uint item) => throw new NotSupportedException();
            public bool SetEquals(IEnumerable<uint> other) => values.SetEquals(other);
            public void SymmetricExceptWith(IEnumerable<uint> other) => throw new NotSupportedException();
            public void UnionWith(IEnumerable<uint> other) => throw new NotSupportedException();
            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        }

        private static bool ContainsSortedHash(uint[] hashes, uint hash)
        {
            return hash != 0u && hashes != null && Array.BinarySearch(hashes, hash) >= 0;
        }
    }

    private readonly object lockEntries = new();

    private DirectoryResourceEntryStore entries = new();

    private ResourceReverseLookupMap audioDirectoriesByRelativeHash;

    private ResourceReverseLookupMap imageDirectoriesByRelativeHash;

    private ResourceReverseLookupMap movieDirectoriesByRelativeHash;

    private readonly object lockLazyDirectoriesByHash = new();

    private long lazyHashBuildMs;

    private long lazyHashLookupCount;

    private bool isFullReverseLookupBuilt;

    // Test-only synchronization seam. It is intentionally private so production callers cannot
    // coordinate or delay lookup publication.
    private Action lazyReverseLookupEntrySnapshotCapturedObserver = null;

    /// <summary>
    /// Observes actual entry-store mutations in deterministic work-contract tests.
    /// Production leaves this unset; callbacks must not reenter the cache or throw.
    /// </summary>
    internal Action<string> EntryStoreMutationObserver
    {
        get => entries.MutationObserver;
        set => entries.MutationObserver = value;
    }

    /// <summary>
    /// Observes actual entry visits during an explicit store traversal.
    /// Production leaves this unset; callbacks must not reenter the cache or throw.
    /// </summary>
    internal Action<string> EntryStoreEntryVisitedObserver
    {
        get => entries.EntryVisitedObserver;
        set => entries.EntryVisitedObserver = value;
    }

    /// <summary>
    /// subtree探索で実行したentryとancestorのmembership照合を一つずつ観測する。
    /// productionでは未設定とし、callbackはcacheへ再入せず例外を投げない。
    /// </summary>
    internal Action<string, string> EntryAncestorCheckObserver { get; set; }

    /// <summary>
    /// Observes actual reverse-bucket writes, not attempted or simulated changes.
    /// Production leaves this unset; callbacks must not reenter the cache or throw.
    /// </summary>
    internal Action<ChartResourceKind, uint> ReverseBucketWrittenObserver { get; set; }

    public DirectoryResourceLookupCache()
        : this(
            new ResourceReverseLookupMap(),
            new ResourceReverseLookupMap(),
            new ResourceReverseLookupMap())
    {
    }

    private DirectoryResourceLookupCache(
        ResourceReverseLookupMap audioDirectoriesByRelativeHash,
        ResourceReverseLookupMap imageDirectoriesByRelativeHash,
        ResourceReverseLookupMap movieDirectoriesByRelativeHash,
        DirectoryResourceEntryStore entries = null)
    {
        this.audioDirectoriesByRelativeHash = audioDirectoriesByRelativeHash;
        this.imageDirectoriesByRelativeHash = imageDirectoriesByRelativeHash;
        this.movieDirectoriesByRelativeHash = movieDirectoriesByRelativeHash;
        this.entries = entries ?? new DirectoryResourceEntryStore();
    }

    /// <summary>
    /// Creates an unpublished structural copy of the current directory and reverse-lookup state.
    /// </summary>
    /// <remarks>
    /// Entries share immutable path/order roots and detach only the changed map paths. Reverse
    /// lookups share an owned scan base and immutable change roots; writes replace only affected
    /// buckets. A fork never enumerates or copies the complete entry or reverse lookup.
    /// </remarks>
    internal DirectoryResourceLookupCache CloneForMutation()
    {
        DirectoryResourceEntryStore sharedEntries;
        lock (lockEntries)
        {
            sharedEntries = entries.Fork();
        }

        ResourceReverseLookupMap sharedAudioReverseLookup;
        ResourceReverseLookupMap sharedImageReverseLookup;
        ResourceReverseLookupMap sharedMovieReverseLookup;
        bool fullReverseLookupBuilt;
        lock (lockLazyDirectoriesByHash)
        {
            sharedAudioReverseLookup = audioDirectoriesByRelativeHash.Fork();
            sharedImageReverseLookup = imageDirectoriesByRelativeHash.Fork();
            sharedMovieReverseLookup = movieDirectoriesByRelativeHash.Fork();
            fullReverseLookupBuilt = isFullReverseLookupBuilt;
        }

        var clone = new DirectoryResourceLookupCache(
            sharedAudioReverseLookup,
            sharedImageReverseLookup,
            sharedMovieReverseLookup,
            sharedEntries)
        {
            isFullReverseLookupBuilt = fullReverseLookupBuilt,
            lazyHashBuildMs = Interlocked.Read(ref lazyHashBuildMs),
            lazyHashLookupCount = Interlocked.Read(ref lazyHashLookupCount),
            EntryAncestorCheckObserver = EntryAncestorCheckObserver,
            ReverseBucketWrittenObserver = ReverseBucketWrittenObserver
        };
        return clone;
    }

    public IEnumerable<string> Keys
    {
        get
        {
            lock (lockEntries)
            {
                return [.. entries.EnumeratePaths()];
            }
        }
    }

    public int Count
    {
        get
        {
            lock (lockEntries)
            {
                return entries.Count;
            }
        }
    }

    public long LazyHashBuildMs => Interlocked.Read(ref lazyHashBuildMs);

    public long LazyHashLookupCount => Interlocked.Read(ref lazyHashLookupCount);

    public int LazyHashCacheEntryCount
    {
        get
        {
            return 0;
        }
    }

    public int CategoryReverseLookupEntryCount
    {
        get
        {
            lock (lockLazyDirectoriesByHash)
            {
                return audioDirectoriesByRelativeHash.Count + imageDirectoriesByRelativeHash.Count + movieDirectoriesByRelativeHash.Count;
            }
        }
    }

    public static DirectoryResourceLookupCache CreateFromScanResult(ChartScanResult scanResult)
    {
        var cache = new DirectoryResourceLookupCache();
        foreach (string chartDirectory in scanResult?.ChartDirectories ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase))
        {
            cache.SetEntry(chartDirectory, CreateEntry(scanResult, chartDirectory));
        }
        return cache;
    }

    /// <summary>
    /// ソート済み・重複なしのディレクトリ別配列と逆引きの所有権を受け取り、複製せずにcacheを作成する。
    /// </summary>
    public static DirectoryResourceLookupCache CreateFromCanonicalArrays(
        string[] chartDirectories,
        uint[][] audioRelativePathHashesByDirectoryIndex,
        uint[][] imageRelativePathHashesByDirectoryIndex,
        uint[][] movieRelativePathHashesByDirectoryIndex,
        uint[][] selfOwnedAudioRelativePathHashesByDirectoryIndex,
        uint[][] selfOwnedImageRelativePathHashesByDirectoryIndex,
        uint[][] selfOwnedMovieRelativePathHashesByDirectoryIndex,
        IReadOnlyDictionary<uint, string[]> audioRelativeReverseDirectories,
        IReadOnlyDictionary<uint, string[]> imageRelativeReverseDirectories,
        IReadOnlyDictionary<uint, string[]> movieRelativeReverseDirectories)
    {
        var cache = new DirectoryResourceLookupCache(
            new ResourceReverseLookupMap(PrepareReverseMap(audioRelativeReverseDirectories)),
            new ResourceReverseLookupMap(PrepareReverseMap(imageRelativeReverseDirectories)),
            new ResourceReverseLookupMap(PrepareReverseMap(movieRelativeReverseDirectories)));
        int count = chartDirectories?.Length ?? 0;
        for (int i = 0; i < count; i++)
        {
            string chartDirectory = chartDirectories[i];
            if (string.IsNullOrWhiteSpace(chartDirectory))
            {
                continue;
            }
            cache.entries.Set(
                chartDirectory,
                Entry.FromSortedDistinctArrays(
                    GetHashes(audioRelativePathHashesByDirectoryIndex, i),
                    GetHashes(imageRelativePathHashesByDirectoryIndex, i),
                    GetHashes(movieRelativePathHashesByDirectoryIndex, i),
                    GetHashes(selfOwnedAudioRelativePathHashesByDirectoryIndex, i),
                    GetHashes(selfOwnedImageRelativePathHashesByDirectoryIndex, i),
                    GetHashes(selfOwnedMovieRelativePathHashesByDirectoryIndex, i),
                    takeOwnership: true));
        }
        cache.isFullReverseLookupBuilt = cache.CategoryReverseLookupEntryCount > 0;
        return cache;
    }

    public ReverseLookupMutationResult AddDir(
        string directoryPath,
        IEnumerable<uint> audioRelativePathHashes,
        IEnumerable<uint> imageRelativePathHashes,
        IEnumerable<uint> movieRelativePathHashes,
        IEnumerable<uint> selfOwnedAudioRelativePathHashes = null,
        IEnumerable<uint> selfOwnedImageRelativePathHashes = null,
        IEnumerable<uint> selfOwnedMovieRelativePathHashes = null)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            return ReverseLookupMutationResult.Empty;
        }

        var entry = new Entry(
            audioRelativePathHashes,
            imageRelativePathHashes,
            movieRelativePathHashes,
            selfOwnedAudioRelativePathHashes,
            selfOwnedImageRelativePathHashes,
            selfOwnedMovieRelativePathHashes);
        return SetEntry(directoryPath, entry);
    }

    public ReverseLookupMutationResult AddDir(string directoryPath, IEnumerable<string> fileNames)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            return ReverseLookupMutationResult.Empty;
        }

        HashSet<uint> audioRelativePathHashes = [];
        HashSet<uint> imageRelativePathHashes = [];
        HashSet<uint> movieRelativePathHashes = [];
        foreach (string fileName in fileNames ?? [])
        {
            string normalizedPath = ChartResourcePathNormalizer.NormalizeResourceKeyForLookup(fileName);
            string normalizedFileName = ChartResourcePathNormalizer.NormalizeFileNameForLookup(fileName);
            if (string.IsNullOrEmpty(normalizedFileName))
            {
                continue;
            }
            uint resourceKeyHash = ChartResourceKeyHash.GetLookupHash(
                string.IsNullOrEmpty(normalizedPath) ? normalizedFileName : normalizedPath);
            switch (ChartResourcePathNormalizer.ClassifyPath(fileName))
            {
                case ChartResourceKind.Audio:
                    if (!string.IsNullOrEmpty(normalizedPath))
                    {
                        audioRelativePathHashes.Add(resourceKeyHash);
                    }
                    break;
                case ChartResourceKind.Image:
                    if (!string.IsNullOrEmpty(normalizedPath))
                    {
                        imageRelativePathHashes.Add(resourceKeyHash);
                    }
                    break;
                case ChartResourceKind.Movie:
                    if (!string.IsNullOrEmpty(normalizedPath))
                    {
                        movieRelativePathHashes.Add(resourceKeyHash);
                    }
                    break;
            }
        }
        return SetEntry(directoryPath, new Entry(
            audioRelativePathHashes,
            imageRelativePathHashes,
            movieRelativePathHashes,
            audioRelativePathHashes,
            imageRelativePathHashes,
            movieRelativePathHashes));
    }

    public ReverseLookupMutationResult AddDir(string directoryPath, ChartScanResult scanResult)
    {
        if (scanResult == null || string.IsNullOrWhiteSpace(directoryPath))
        {
            return ReverseLookupMutationResult.Empty;
        }
        return SetEntry(directoryPath, CreateEntry(scanResult, directoryPath));
    }

    internal ReverseLookupMutationResult RemoveUnderSourceDirectory(string sourceDirectory)
    {
        return RemoveUnderSourceDirectories([sourceDirectory]);
    }

    /// <summary>
    /// 確定済みsource subtreeを現在のentryの一走査で削除する。
    /// </summary>
    /// <param name="sourceDirectories">削除対象として確定したsource root。</param>
    /// <param name="matchedDirectories">削除した現在のkeyを受け取る任意のcollection。</param>
    /// <remarks>
    /// rootはentry keyを読む前に正規化・縮約する。各entryはroot集合に対して祖先をたどるため、
    /// 重複するrootによる二重処理を避けられる。
    /// </remarks>
    internal ReverseLookupMutationResult RemoveUnderSourceDirectories(
        IEnumerable<string> sourceDirectories,
        ICollection<string> matchedDirectories = null)
    {
        HashSet<string> normalizedRoots = NormalizeSourceRoots(sourceDirectories);
        if (normalizedRoots.Count == 0)
        {
            return ReverseLookupMutationResult.Empty;
        }

        List<string> removedDirectories;
        lock (lockEntries)
        {
            removedDirectories = entries.CollectPaths(
                directory => IsUnderAnySourceRoot(directory, normalizedRoots));
        }

        ReverseLookupMutationResult mutation = ReverseLookupMutationResult.Empty;
        foreach (string directory in removedDirectories)
        {
            matchedDirectories?.Add(directory);
            mutation = mutation.Combine(RemoveDirWithResult(directory));
        }
        return mutation;
    }

    /// <summary>
    /// Entry一件へ、照合値の除去と追加を適用します。Entryがなければ、追加する値だけで作ります。
    /// </summary>
    /// <remarks>
    /// 自己所有を先に確定し、配下すべての値は「(以前の値 − 除去) ∪ 追加 ∪ 新しい自己所有」とします。照合値は32bitのため、
    /// 子の資源を外すときに別の資源の値と一致し得ますが、自己所有の値はこの順序で必ず残ります。
    /// 逆引きは、値が変わったキーだけを更新し、変わらないキーでの候補の位置を保ちます。配下の資源が多い祖先でも、
    /// 処理するキーは差分の件数に比例します。
    /// </remarks>
    internal ReverseLookupMutationResult ApplyDelta(DirectoryResourceDelta delta)
    {
        ArgumentNullException.ThrowIfNull(delta);
        Entry oldEntry;
        string directoryPath;
        ResourceCategoryChange audio;
        ResourceCategoryChange image;
        ResourceCategoryChange movie;
        lock (lockEntries)
        {
            entries.TryGetValue(delta.DirectoryPath, out oldEntry);
            directoryPath = entries.GetStoredPathOrNull(delta.DirectoryPath) ?? delta.DirectoryPath;
            audio = ResourceCategoryChange.Create(oldEntry?.AudioHashes ?? default, delta.Audio);
            image = ResourceCategoryChange.Create(oldEntry?.ImageHashes ?? default, delta.Image);
            movie = ResourceCategoryChange.Create(oldEntry?.MovieHashes ?? default, delta.Movie);
            if (oldEntry != null && !audio.Changed && !image.Changed && !movie.Changed)
            {
                return ReverseLookupMutationResult.Empty;
            }
            entries.Set(directoryPath, Entry.FromSortedDistinctArrays(
                audio.All, image.All, movie.All, audio.SelfOwned, image.SelfOwned, movie.SelfOwned, takeOwnership: true));
        }
        int updatedHashCount;
        bool maintainedFullReverseLookup;
        lock (lockLazyDirectoriesByHash)
        {
            updatedHashCount = ApplyDirectoryChangeToCachedHashes(ReverseLookupCategory.Audio, directoryPath, audio.Added, directoryPath, audio.Removed)
                + ApplyDirectoryChangeToCachedHashes(ReverseLookupCategory.Image, directoryPath, image.Added, directoryPath, image.Removed)
                + ApplyDirectoryChangeToCachedHashes(ReverseLookupCategory.Movie, directoryPath, movie.Added, directoryPath, movie.Removed);
            maintainedFullReverseLookup = isFullReverseLookupBuilt;
        }
        return new ReverseLookupMutationResult(
            changed: true,
            addedDirectoryCount: 1,
            removedDirectoryCount: oldEntry == null ? 0 : 1,
            replacedDirectoryCount: 0,
            updatedHashCount: updatedHashCount,
            cancelledWarmup: false,
            maintainedFullReverseLookup: maintainedFullReverseLookup,
            requiresDeferredWarmup: false);
    }

    /// <summary>一種類の資源の、適用後の照合値と、配下すべての値で実際に変わったキーです。</summary>
    private readonly record struct ResourceCategoryChange(uint[] All, uint[] SelfOwned, uint[] Added, uint[] Removed, bool Changed)
    {
        internal static ResourceCategoryChange Create((uint[] All, uint[] SelfOwned) old, ResourceCategoryDelta delta)
        {
            uint[] oldAll = old.All ?? [];
            uint[] oldSelfOwned = old.SelfOwned ?? [];
            uint[] addedSelfOwned = EverythingResourceIndexBuilder.ToSortedDistinct(delta.AddedSelfOwned);
            uint[] selfOwned = Merge(
                oldSelfOwned,
                [.. EverythingResourceIndexBuilder.ToSortedDistinct(delta.RemovedSelfOwned).Where(hash => Contains(oldSelfOwned, hash) && !Contains(addedSelfOwned, hash))],
                [.. addedSelfOwned.Where(hash => !Contains(oldSelfOwned, hash))]);

            uint[] addedAll = EverythingResourceIndexBuilder.ToSortedDistinct(delta.AddedAll);
            uint[] removed = [.. EverythingResourceIndexBuilder.ToSortedDistinct(delta.RemovedAll)
                .Where(hash => Contains(oldAll, hash) && !Contains(addedAll, hash) && !Contains(selfOwned, hash))];
            uint[] added = [.. addedAll.Where(hash => !Contains(oldAll, hash))];
            uint[] all = Merge(oldAll, removed, added);
            // 子の譜面フォルダの資源を含まない大半の場合は両者が一致するため、初回構築と同じく一つの配列を使います。
            uint[] sharedSelfOwned = selfOwned.Length == all.Length ? all : selfOwned;
            return new ResourceCategoryChange(all, sharedSelfOwned, added, removed,
                !ReferenceEquals(all, oldAll) || !ReferenceEquals(selfOwned, oldSelfOwned));
        }

        private static bool Contains(uint[] sortedHashes, uint hash) => Array.BinarySearch(sortedHashes, hash) >= 0;

        /// <summary>整列済みの値から除去し、追加します。除去する値は必ず含まれ、追加する値は含まれないものだけを渡します。変更がなければ同じ配列を返します。</summary>
        private static uint[] Merge(uint[] source, uint[] removed, uint[] added)
        {
            if (removed.Length == 0 && added.Length == 0)
            {
                return source;
            }
            uint[] merged = new uint[source.Length - removed.Length + added.Length];
            int removedIndex = 0;
            int addedIndex = 0;
            int count = 0;
            foreach (uint hash in source)
            {
                if (removedIndex < removed.Length && removed[removedIndex] == hash)
                {
                    removedIndex++;
                    continue;
                }
                while (addedIndex < added.Length && added[addedIndex] < hash)
                {
                    merged[count++] = added[addedIndex++];
                }
                merged[count++] = hash;
            }
            added.AsSpan(addedIndex).CopyTo(merged.AsSpan(count));
            return merged;
        }
    }

    public bool RemoveDir(string directoryPath)
    {
        return RemoveDirWithResult(directoryPath).Changed;
    }

    internal ReverseLookupMutationResult RemoveDirWithResult(string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            return ReverseLookupMutationResult.Empty;
        }
        Entry removedEntry = null;
        lock (lockEntries)
        {
            entries.Remove(directoryPath, out removedEntry);
        }
        if (removedEntry == null)
        {
            return ReverseLookupMutationResult.Empty;
        }
        return ApplyReverseLookupMutation(
            addedDirectoryPath: null,
            addedEntry: null,
            removedDirectoryPath: directoryPath,
            removedEntry: removedEntry,
            replacedDirectoryCount: 0);
    }

    internal ReverseLookupMutationResult ReplaceDirsWithResult(IEnumerable<KeyValuePair<string, string>> pathReplacements)
    {
        List<KeyValuePair<string, string>> replacements = [.. (pathReplacements ?? [])
            .Where(pair => !string.IsNullOrWhiteSpace(pair.Key)
                && !string.IsNullOrWhiteSpace(pair.Value)
                && !string.Equals(pair.Key, pair.Value, StringComparison.Ordinal))
            .GroupBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.Last())];
        if (replacements.Count == 0)
        {
            return ReverseLookupMutationResult.Empty;
        }

        var replacementsByOldPath = replacements.ToDictionary(
            pair => pair.Key,
            pair => pair.Value,
            StringComparer.OrdinalIgnoreCase);
        int replacedDirectoryCount = 0;
        int overwrittenDirectoryCount = 0;
        bool hasExternalOverwrite = false;
        var entriesToMove = new List<Tuple<string, string, Entry>>();
        lock (lockEntries)
        {
            foreach (KeyValuePair<string, string> replacement in replacements)
            {
                if (!entries.TryGetValue(replacement.Key, out Entry entry))
                {
                    continue;
                }
                entriesToMove.Add(Tuple.Create(replacement.Key, replacement.Value, entry));
            }
            foreach (Tuple<string, string, Entry> entryToMove in entriesToMove)
            {
                entries.Remove(entryToMove.Item1, out _);
            }
            foreach (Tuple<string, string, Entry> entryToMove in entriesToMove)
            {
                if (entries.TryGetValue(entryToMove.Item2, out _))
                {
                    overwrittenDirectoryCount++;
                    hasExternalOverwrite = true;
                }
                entries.Set(entryToMove.Item2, entryToMove.Item3);
                replacedDirectoryCount++;
            }
        }
        if (replacedDirectoryCount == 0)
        {
            return ReverseLookupMutationResult.Empty;
        }

        if (hasExternalOverwrite)
        {
            bool wasFullReverseLookupBuilt = IsFullReverseLookupBuilt;
            InvalidateLazyReverseLookupCache();
            return new ReverseLookupMutationResult(
                changed: true,
                addedDirectoryCount: overwrittenDirectoryCount,
                removedDirectoryCount: overwrittenDirectoryCount,
                replacedDirectoryCount: replacedDirectoryCount,
                updatedHashCount: 0,
                cancelledWarmup: false,
                maintainedFullReverseLookup: false,
                requiresDeferredWarmup: wasFullReverseLookupBuilt);
        }

        HashSet<uint> affectedAudioHashes = [];
        HashSet<uint> affectedImageHashes = [];
        HashSet<uint> affectedMovieHashes = [];
        foreach (Tuple<string, string, Entry> entryToMove in entriesToMove)
        {
            affectedAudioHashes.UnionWith(
                EnumerateLookupHashes(entryToMove.Item3.EnumerateAudioRelativePathHashes()));
            affectedImageHashes.UnionWith(
                EnumerateLookupHashes(entryToMove.Item3.EnumerateImageRelativePathHashes()));
            affectedMovieHashes.UnionWith(
                EnumerateLookupHashes(entryToMove.Item3.EnumerateMovieRelativePathHashes()));
        }

        int updatedHashCount = 0;
        bool maintainedFullReverseLookup;
        bool requiresDeferredWarmup;
        lock (lockLazyDirectoriesByHash)
        {
            updatedHashCount += RewriteCachedDirectoryPaths(
                ReverseLookupCategory.Audio, affectedAudioHashes, replacementsByOldPath);
            updatedHashCount += RewriteCachedDirectoryPaths(
                ReverseLookupCategory.Image, affectedImageHashes, replacementsByOldPath);
            updatedHashCount += RewriteCachedDirectoryPaths(
                ReverseLookupCategory.Movie, affectedMovieHashes, replacementsByOldPath);
            maintainedFullReverseLookup = isFullReverseLookupBuilt;
            requiresDeferredWarmup = false;
        }

        return new ReverseLookupMutationResult(
            changed: true,
            addedDirectoryCount: overwrittenDirectoryCount,
            removedDirectoryCount: overwrittenDirectoryCount,
            replacedDirectoryCount: replacedDirectoryCount,
            updatedHashCount: updatedHashCount,
            cancelledWarmup: false,
            maintainedFullReverseLookup: maintainedFullReverseLookup,
            requiresDeferredWarmup: requiresDeferredWarmup);
    }

    public IReadOnlyCollection<string> GetDirectoriesByAudioRelativeHash(uint relativePathHash)
    {
        if (relativePathHash == 0u)
        {
            return [];
        }
        EnsureRelativeDirectoriesByHashes(ReverseLookupCategory.Audio, entry => entry?.EnumerateAudioRelativePathHashes(), [relativePathHash]);
        lock (lockLazyDirectoriesByHash)
        {
            if (audioDirectoriesByRelativeHash.TryGetValue(relativePathHash, out string[] directories))
            {
                return Array.AsReadOnly(directories);
            }
        }
        return [];
    }

    public IReadOnlyCollection<string> GetDirectoriesByImageRelativeHash(uint relativePathHash)
    {
        if (relativePathHash == 0u)
        {
            return [];
        }
        EnsureRelativeDirectoriesByHashes(ReverseLookupCategory.Image, entry => entry?.EnumerateImageRelativePathHashes(), [relativePathHash]);
        lock (lockLazyDirectoriesByHash)
        {
            if (imageDirectoriesByRelativeHash.TryGetValue(relativePathHash, out string[] directories))
            {
                return Array.AsReadOnly(directories);
            }
        }
        return [];
    }

    public IReadOnlyCollection<string> GetDirectoriesByMovieRelativeHash(uint relativePathHash)
    {
        if (relativePathHash == 0u)
        {
            return [];
        }
        EnsureRelativeDirectoriesByHashes(ReverseLookupCategory.Movie, entry => entry?.EnumerateMovieRelativePathHashes(), [relativePathHash]);
        lock (lockLazyDirectoriesByHash)
        {
            if (movieDirectoriesByRelativeHash.TryGetValue(relativePathHash, out string[] directories))
            {
                return Array.AsReadOnly(directories);
            }
        }
        return [];
    }

    public void EnsureAudioRelativeDirectoriesByHashes(IEnumerable<uint> hashes)
    {
        EnsureRelativeDirectoriesByHashes(ReverseLookupCategory.Audio, entry => entry?.EnumerateAudioRelativePathHashes(), hashes);
    }

    public void EnsureImageRelativeDirectoriesByHashes(IEnumerable<uint> hashes)
    {
        EnsureRelativeDirectoriesByHashes(ReverseLookupCategory.Image, entry => entry?.EnumerateImageRelativePathHashes(), hashes);
    }

    public void EnsureMovieRelativeDirectoriesByHashes(IEnumerable<uint> hashes)
    {
        EnsureRelativeDirectoriesByHashes(ReverseLookupCategory.Movie, entry => entry?.EnumerateMovieRelativePathHashes(), hashes);
    }

    public bool IsFullReverseLookupBuilt
    {
        get
        {
            lock (lockLazyDirectoriesByHash)
            {
                return isFullReverseLookupBuilt;
            }
        }
    }

    public Entry GetEntryOrNull(string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            return null;
        }
        lock (lockEntries)
        {
            return entries.TryGetValue(directoryPath, out Entry entry) ? entry : null;
        }
    }

    /// <summary>
    /// 限定した物理キーの現在表記と資源内容を比較します。大小文字だけの表記変更も新しい世代として公開します。
    /// </summary>
    internal bool HasSameDirectoryEntries(
        DirectoryResourceLookupCache other,
        IEnumerable<string> directoryPaths)
    {
        if (other == null)
        {
            return false;
        }
        foreach (string directoryPath in (directoryPaths ?? [])
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            Entry currentEntry = GetEntryOrNull(directoryPath);
            Entry otherEntry = other.GetEntryOrNull(directoryPath);
            if (currentEntry == null || otherEntry == null)
            {
                if (!ReferenceEquals(currentEntry, otherEntry))
                {
                    return false;
                }
                continue;
            }
            if (!string.Equals(GetStoredDirectoryPath(directoryPath), other.GetStoredDirectoryPath(directoryPath), StringComparison.Ordinal)
                || !currentEntry.SemanticallyEquals(otherEntry))
            {
                return false;
            }
        }
        return true;
    }

    private string GetStoredDirectoryPath(string directoryPath)
    {
        lock (lockEntries) { return entries.GetStoredPathOrNull(directoryPath); }
    }

    private static IEnumerable<uint> TryGetHashes(Dictionary<string, uint[]> hashesByDirectory, string directoryPath)
    {
        if (hashesByDirectory != null && hashesByDirectory.TryGetValue(directoryPath, out uint[] hashes))
        {
            return hashes ?? [];
        }
        return [];
    }

    private static IReadOnlyDictionary<uint, string[]> PrepareReverseMap(
        IReadOnlyDictionary<uint, string[]> source)
    {
        if (source == null)
        {
            return new Dictionary<uint, string[]>();
        }
        if (!source.ContainsKey(0u))
        {
            return source;
        }

        Dictionary<uint, string[]> withoutZero = new(source.Count);
        foreach (KeyValuePair<uint, string[]> pair in source)
        {
            if (pair.Key != 0u)
            {
                withoutZero[pair.Key] = pair.Value;
            }
        }
        return withoutZero;
    }

    private static uint[] GetHashes(uint[][] hashesByDirectoryIndex, int directoryIndex)
    {
        if (hashesByDirectoryIndex == null || directoryIndex < 0 || directoryIndex >= hashesByDirectoryIndex.Length)
        {
            return [];
        }
        return hashesByDirectoryIndex[directoryIndex] ?? [];
    }

    private ReverseLookupMutationResult SetEntry(string directoryPath, Entry entry)
    {
        Entry oldEntry = null;
        lock (lockEntries)
        {
            entries.TryGetValue(directoryPath, out oldEntry);
            Entry replacement = entry ?? new Entry();
            if (oldEntry?.SemanticallyEquals(replacement) == true)
            {
                return ReverseLookupMutationResult.Empty;
            }
            entries.Set(directoryPath, replacement);
        }
        return ApplyReverseLookupMutation(
            addedDirectoryPath: directoryPath,
            addedEntry: entry ?? new Entry(),
            removedDirectoryPath: oldEntry == null ? null : directoryPath,
            removedEntry: oldEntry,
            replacedDirectoryCount: 0);
    }

    private ResourceReverseLookupMap GetReverseLookupRootUnsafe(ReverseLookupCategory category)
    {
        return category switch
        {
            ReverseLookupCategory.Audio => audioDirectoriesByRelativeHash,
            ReverseLookupCategory.Image => imageDirectoriesByRelativeHash,
            ReverseLookupCategory.Movie => movieDirectoriesByRelativeHash,
            _ => throw new ArgumentOutOfRangeException(nameof(category))
        };
    }

    private bool SetReverseBucketUnsafe(ReverseLookupCategory category, uint hash, string[] directories)
    {
        if (!GetReverseLookupRootUnsafe(category).Set(hash, directories))
        {
            return false;
        }

        if (ReverseBucketWrittenObserver != null)
        {
            ChartResourceKind kind = category switch
            {
                ReverseLookupCategory.Audio => ChartResourceKind.Audio,
                ReverseLookupCategory.Image => ChartResourceKind.Image,
                ReverseLookupCategory.Movie => ChartResourceKind.Movie,
                _ => throw new ArgumentOutOfRangeException(nameof(category))
            };
            ReverseBucketWrittenObserver.Invoke(kind, hash);
        }
        return true;
    }

    private void InvalidateLazyReverseLookupCache()
    {
        lock (lockLazyDirectoriesByHash)
        {
            audioDirectoriesByRelativeHash = new ResourceReverseLookupMap();
            imageDirectoriesByRelativeHash = new ResourceReverseLookupMap();
            movieDirectoriesByRelativeHash = new ResourceReverseLookupMap();
            isFullReverseLookupBuilt = false;
        }
        Interlocked.Exchange(ref lazyHashBuildMs, 0L);
        Interlocked.Exchange(ref lazyHashLookupCount, 0L);
    }

    private ReverseLookupMutationResult ApplyReverseLookupMutation(
        string addedDirectoryPath,
        Entry addedEntry,
        string removedDirectoryPath,
        Entry removedEntry,
        int replacedDirectoryCount)
    {
        bool hasAdded = !string.IsNullOrWhiteSpace(addedDirectoryPath) && addedEntry != null;
        bool hasRemoved = !string.IsNullOrWhiteSpace(removedDirectoryPath) && removedEntry != null;
        if (!hasAdded && !hasRemoved && replacedDirectoryCount <= 0)
        {
            return ReverseLookupMutationResult.Empty;
        }

        int updatedHashCount = 0;
        bool maintainedFullReverseLookup;
        bool requiresDeferredWarmup;
        lock (lockLazyDirectoriesByHash)
        {
            updatedHashCount += ApplyDirectoryChangeToCachedHashes(
                ReverseLookupCategory.Audio,
                hasAdded ? addedDirectoryPath : null,
                hasAdded ? addedEntry.EnumerateAudioRelativePathHashes() : null,
                hasRemoved ? removedDirectoryPath : null,
                hasRemoved ? removedEntry.EnumerateAudioRelativePathHashes() : null);
            updatedHashCount += ApplyDirectoryChangeToCachedHashes(
                ReverseLookupCategory.Image,
                hasAdded ? addedDirectoryPath : null,
                hasAdded ? addedEntry.EnumerateImageRelativePathHashes() : null,
                hasRemoved ? removedDirectoryPath : null,
                hasRemoved ? removedEntry.EnumerateImageRelativePathHashes() : null);
            updatedHashCount += ApplyDirectoryChangeToCachedHashes(
                ReverseLookupCategory.Movie,
                hasAdded ? addedDirectoryPath : null,
                hasAdded ? addedEntry.EnumerateMovieRelativePathHashes() : null,
                hasRemoved ? removedDirectoryPath : null,
                hasRemoved ? removedEntry.EnumerateMovieRelativePathHashes() : null);

            maintainedFullReverseLookup = isFullReverseLookupBuilt;
            requiresDeferredWarmup = false;
        }

        return new ReverseLookupMutationResult(
            changed: true,
            addedDirectoryCount: hasAdded ? 1 : 0,
            removedDirectoryCount: hasRemoved ? 1 : 0,
            replacedDirectoryCount: replacedDirectoryCount,
            updatedHashCount: updatedHashCount,
            cancelledWarmup: false,
            maintainedFullReverseLookup: maintainedFullReverseLookup,
            requiresDeferredWarmup: requiresDeferredWarmup);
    }

    private int ApplyDirectoryChangeToCachedHashes(
        ReverseLookupCategory category,
        string addedDirectoryPath,
        IEnumerable<uint> addedHashes,
        string removedDirectoryPath,
        IEnumerable<uint> removedHashes)
    {
        // Work is bounded by this directory's keys. Skip a write only when the final candidate
        // sequence, including its order, is unchanged. A SelfOwned-only edit can still move this
        // directory to the end of a shared bucket to preserve remove-then-add compatibility.
        HashSet<uint> removed = [.. EnumerateLookupHashes(removedHashes)];
        HashSet<uint> added = [.. EnumerateLookupHashes(addedHashes)];
        if (removed.Count == 0 && added.Count == 0)
        {
            return 0;
        }

        ResourceReverseLookupMap root = GetReverseLookupRootUnsafe(category);
        int updatedHashCount = 0;
        foreach (uint hash in removed.Concat(added).Distinct())
        {
            bool existed = root.TryGetValue(hash, out string[] directories);
            string[] next = directories;
            if (existed && removed.Contains(hash))
            {
                string[] remaining = [.. directories
                    .Where(dir => !string.Equals(dir, removedDirectoryPath, StringComparison.OrdinalIgnoreCase))
                    .Distinct(StringComparer.OrdinalIgnoreCase)];
                if (remaining.Length != directories.Length)
                {
                    next = remaining;
                    updatedHashCount++;
                }
            }
            if (added.Contains(hash))
            {
                if (existed)
                {
                    if (!next.Any(dir => string.Equals(dir, addedDirectoryPath, StringComparison.OrdinalIgnoreCase)))
                    {
                        next = [.. next.Concat([addedDirectoryPath]).Distinct(StringComparer.OrdinalIgnoreCase)];
                        updatedHashCount++;
                    }
                }
                else if (isFullReverseLookupBuilt)
                {
                    next = [addedDirectoryPath];
                    updatedHashCount++;
                }
            }
            if (next != null)
            {
                // Preserve remove-then-add candidate order and the existing transition count,
                // but do not allocate change nodes when the final candidate list is identical.
                SetReverseBucketUnsafe(category, hash, next);
            }
        }
        return updatedHashCount;
    }

    private int RewriteCachedDirectoryPaths(
        ReverseLookupCategory category,
        IReadOnlyCollection<uint> affectedHashes,
        IReadOnlyDictionary<string, string> replacementsByOldPath)
    {
        ResourceReverseLookupMap directoriesByTargetHash = GetReverseLookupRootUnsafe(category);
        if (directoriesByTargetHash.Count == 0
            || affectedHashes == null
            || affectedHashes.Count == 0
            || replacementsByOldPath == null
            || replacementsByOldPath.Count == 0)
        {
            return 0;
        }

        int updatedHashCount = 0;
        foreach (uint hash in affectedHashes)
        {
            if (!directoriesByTargetHash.TryGetValue(hash, out string[] directories)
                || directories == null
                || directories.Length == 0)
            {
                continue;
            }

            bool hasReplacement = false;
            foreach (string directory in directories)
            {
                if (!string.IsNullOrWhiteSpace(directory)
                    && replacementsByOldPath.ContainsKey(directory))
                {
                    hasReplacement = true;
                    break;
                }
            }
            if (!hasReplacement)
            {
                continue;
            }

            // 移動対象の候補を含むbucketだけ、実変更用の配列を確保する。
            string[] nextDirectories = new string[directories.Length];
            for (int i = 0; i < directories.Length; i++)
            {
                string directory = directories[i];
                nextDirectories[i] = !string.IsNullOrWhiteSpace(directory)
                    && replacementsByOldPath.TryGetValue(directory, out string replacement)
                    ? replacement
                    : directory;
            }

            string[] distinctDirectories = [.. nextDirectories.Distinct(StringComparer.OrdinalIgnoreCase)];
            if (SetReverseBucketUnsafe(category, hash, distinctDirectories))
            {
                updatedHashCount++;
            }
        }
        return updatedHashCount;
    }

    /// <summary>走査・subtree変更のrootを正規化し、別rootに含まれる下位rootだけを除きます。置換Entryの集合には使いません。</summary>
    internal static HashSet<string> NormalizeSourceRoots(IEnumerable<string> sourceDirectories)
    {
        List<string> candidates = [];
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        foreach (string sourceDirectory in sourceDirectories ?? [])
        {
            string normalized = Lr2FolderPath.NormalizeDirectoryPath(sourceDirectory);
            if (!string.IsNullOrWhiteSpace(normalized)
                && seen.Add(normalized))
            {
                candidates.Add(normalized);
            }
        }

        candidates.Sort((left, right) => GetPathDepth(left).CompareTo(GetPathDepth(right)));
        HashSet<string> roots = new(StringComparer.OrdinalIgnoreCase);
        foreach (string candidate in candidates)
        {
            if (!IsUnderAnySourceRoot(candidate, roots, observer: null))
            {
                roots.Add(candidate);
            }
        }
        return roots;
    }

    private bool IsUnderAnySourceRoot(
        string directoryPath,
        IReadOnlySet<string> normalizedRoots)
    {
        return IsUnderAnySourceRoot(
            directoryPath,
            normalizedRoots,
            EntryAncestorCheckObserver);
    }

    private static bool IsUnderAnySourceRoot(
        string directoryPath,
        IReadOnlySet<string> normalizedRoots,
        Action<string, string> observer)
    {
        string currentPath = Lr2FolderPath.NormalizeDirectoryPath(directoryPath);
        while (!string.IsNullOrWhiteSpace(currentPath))
        {
            observer?.Invoke(directoryPath, currentPath);
            if (normalizedRoots.Contains(currentPath))
            {
                return true;
            }

            string parentPath = Lr2FolderPath.SafeGetParentNormalizedDirectory(currentPath);
            if (string.IsNullOrWhiteSpace(parentPath)
                || string.Equals(parentPath, currentPath, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }
            currentPath = parentPath;
        }
        return false;
    }

    private static int GetPathDepth(string path)
    {
        int depth = 0;
        foreach (char character in path ?? string.Empty)
        {
            if (character == Path.DirectorySeparatorChar || character == Path.AltDirectorySeparatorChar)
            {
                depth++;
            }
        }
        return depth;
    }

    private static IEnumerable<uint> EnumerateLookupHashes(IEnumerable<uint> hashes)
    {
        return hashes?
            .Where(hash => hash != 0u)
            .Distinct() ?? [];
    }

    private void EnsureRelativeDirectoriesByHashes(
        ReverseLookupCategory category,
        Func<Entry, IEnumerable<uint>> hashSelector,
        IEnumerable<uint> hashes)
    {
        uint[] requestedHashes = hashes?
            .Where(hash => hash != 0u)
            .Distinct()
            .ToArray() ?? [];
        if (requestedHashes.Length == 0)
        {
            return;
        }

        var missingHashes = new HashSet<uint>(requestedHashes);
        lock (lockLazyDirectoriesByHash)
        {
            ResourceReverseLookupMap targetDirectoriesByHash = GetReverseLookupRootUnsafe(category);
            missingHashes.RemoveWhere(hash => targetDirectoriesByHash.ContainsKey(hash));
            if (isFullReverseLookupBuilt)
            {
                return;
            }
        }
        if (missingHashes.Count == 0)
        {
            return;
        }

        KeyValuePair<string, Entry>[] entrySnapshot = SnapshotEntries();
        lazyReverseLookupEntrySnapshotCapturedObserver?.Invoke();
        Dictionary<uint, List<string>> builtDirectories = [];
        foreach (KeyValuePair<string, Entry> entryPair in entrySnapshot)
        {
            IEnumerable<uint> relativeHashes = hashSelector?.Invoke(entryPair.Value);
            if (relativeHashes == null)
            {
                continue;
            }
            foreach (uint hash in relativeHashes)
            {
                if (!missingHashes.Contains(hash))
                {
                    continue;
                }
                if (!builtDirectories.TryGetValue(hash, out List<string> directories))
                {
                    directories = [];
                    builtDirectories[hash] = directories;
                }
                directories.Add(entryPair.Key);
            }
        }

        lock (lockLazyDirectoriesByHash)
        {
            ResourceReverseLookupMap root = GetReverseLookupRootUnsafe(category);
            foreach (uint hash in missingHashes)
            {
                if (root.ContainsKey(hash))
                {
                    continue;
                }
                string[] candidates = builtDirectories.TryGetValue(hash, out List<string> directories)
                    ? [.. directories.Distinct(StringComparer.OrdinalIgnoreCase)]
                    : [];
                SetReverseBucketUnsafe(category, hash, candidates);
            }
        }
    }

    private KeyValuePair<string, Entry>[] SnapshotEntries()
    {
        lock (lockEntries)
        {
            return [.. entries.EnumerateEntries()];
        }
    }

    private static Entry CreateEntry(ChartScanResult scanResult, string directoryPath)
    {
        IEnumerable<uint> audioHashes = TryGetHashes(scanResult?.AudioRelativePathHashesByChartDirectory, directoryPath);
        IEnumerable<uint> imageHashes = TryGetHashes(scanResult?.ImageRelativePathHashesByChartDirectory, directoryPath);
        IEnumerable<uint> movieHashes = TryGetHashes(scanResult?.MovieRelativePathHashesByChartDirectory, directoryPath);
        IEnumerable<uint> selfOwnedAudioHashes = TryGetHashesOrNull(scanResult?.SelfOwnedAudioRelativePathHashesByChartDirectory, directoryPath);
        IEnumerable<uint> selfOwnedImageHashes = TryGetHashesOrNull(scanResult?.SelfOwnedImageRelativePathHashesByChartDirectory, directoryPath);
        IEnumerable<uint> selfOwnedMovieHashes = TryGetHashesOrNull(scanResult?.SelfOwnedMovieRelativePathHashesByChartDirectory, directoryPath);
        return scanResult?.ResourceHashArraysAreSortedDistinct == true
            ? Entry.FromSortedDistinctArrays(
                audioHashes,
                imageHashes,
                movieHashes,
                selfOwnedAudioHashes,
                selfOwnedImageHashes,
                selfOwnedMovieHashes)
            : new Entry(
                audioHashes,
                imageHashes,
                movieHashes,
                selfOwnedAudioHashes,
                selfOwnedImageHashes,
                selfOwnedMovieHashes);
    }

    private static IEnumerable<uint> TryGetHashesOrNull(IDictionary<string, uint[]> hashesByDirectory, string directoryPath)
    {
        if (hashesByDirectory != null && hashesByDirectory.TryGetValue(directoryPath, out uint[] hashes))
        {
            return hashes ?? [];
        }
        return null;
    }

    private enum ReverseLookupCategory
    {
        Audio,
        Image,
        Movie
    }
}
