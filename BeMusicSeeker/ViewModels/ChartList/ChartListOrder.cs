using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using BeMusicSeeker.Models.LR2;

namespace BeMusicSeeker.ViewModels;

internal sealed class ChartListOrder
{
    private static readonly ChartListOrderColumnDefinition[] columnDefinitions =
    [
        ChartListOrderColumnDefinition.String(
            nameof(LibraryChartRow.Title),
            row => row?.Title ?? string.Empty,
            "virtual_title_order",
            MainViewDataDependency.IdentitySortKey),
        ChartListOrderColumnDefinition.String(
            nameof(LibraryChartRow.path),
            row => row?.Path ?? string.Empty,
            "virtual_path_order",
            MainViewDataDependency.IdentitySortKey),
        ChartListOrderColumnDefinition.String(
            nameof(LibraryChartRow.Folder),
            row => row?.Folder ?? string.Empty,
            "virtual_folder_order",
            MainViewDataDependency.IdentitySortKey),
        ChartListOrderColumnDefinition.String(
            nameof(LibraryChartRow.Artist),
            row => row?.Artist ?? string.Empty,
            "virtual_artist_order",
            MainViewDataDependency.IdentitySortKey),
        ChartListOrderColumnDefinition.String(
            nameof(LibraryChartRow.genre),
            row => row?.Genre ?? string.Empty,
            "virtual_genre_order",
            MainViewDataDependency.IdentitySortKey),
        ChartListOrderColumnDefinition.Comparable(
            nameof(LibraryChartRow.mode),
            row => row?.Mode,
            "virtual_mode_order",
            typeof(int?).Name,
            MainViewDataDependency.IdentitySortKey),
        ChartListOrderColumnDefinition.String(
            nameof(LibraryChartRow.WarningDigestText),
            row => row?.WarningDigestText ?? string.Empty,
            "virtual_warning_digest_order",
            MainViewDataDependency.Warning),
        ChartListOrderColumnDefinition.String(
            nameof(LibraryChartRow.tag),
            row => row?.Tag ?? string.Empty,
            "virtual_tag_order",
            MainViewDataDependency.IdentitySortKey),
        ChartListOrderColumnDefinition.String(
            nameof(LibraryChartRow.hash),
            row => row?.Hash ?? string.Empty,
            "virtual_hash_order",
            MainViewDataDependency.IdentitySortKey),
        ChartListOrderColumnDefinition.String(
            nameof(LibraryChartRow.sha256),
            row => row?.Sha256 ?? string.Empty,
            "virtual_sha256_order",
            MainViewDataDependency.IdentitySortKey),
        ChartListOrderColumnDefinition.String(
            nameof(LibraryChartRow.instl_dst),
            row => row?.InstallDestination ?? string.Empty,
            "virtual_instl_dst_order",
            MainViewDataDependency.InstallDestination,
            null,
            "instl_dst"),
        ChartListOrderColumnDefinition.String(
            nameof(LibraryChartRow.InstallDestinationTitle),
            row => row?.InstallDestinationTitle ?? string.Empty,
            "virtual_install_destination_title_order",
            MainViewDataDependency.InstallDestination),
        ChartListOrderColumnDefinition.String(
            nameof(LibraryChartRow.InstallDestinationArtist),
            row => row?.InstallDestinationArtist ?? string.Empty,
            "virtual_install_destination_artist_order",
            MainViewDataDependency.InstallDestination),
        ChartListOrderColumnDefinition.String(
            nameof(LibraryChartRow.RefTablesSymbols),
            row => row?.RefTablesSymbols ?? string.Empty,
            "virtual_ref_tables_symbols_order",
            MainViewDataDependency.ReferenceTables),
        ChartListOrderColumnDefinition.Comparable(
            nameof(LibraryChartRow.WAVHealth),
            row => row?.WAVHealth,
            "virtual_wav_health_order",
            typeof(int?).Name,
            MainViewDataDependency.Maintenance),
        ChartListOrderColumnDefinition.Comparable(
            nameof(LibraryChartRow.BGAHealth),
            row => row?.BGAHealth,
            "virtual_bga_health_order",
            typeof(int?).Name,
            MainViewDataDependency.Maintenance),
        ChartListOrderColumnDefinition.Comparable(
            nameof(LibraryChartRow.MovieHealth),
            row => row?.MovieHealth,
            "virtual_movie_health_order",
            typeof(int?).Name,
            MainViewDataDependency.Maintenance),
        ChartListOrderColumnDefinition.String(
            nameof(LibraryChartRow.encoding),
            row => row?.EncodingName ?? string.Empty,
            "virtual_encoding_order",
            MainViewDataDependency.Maintenance),
        ChartListOrderColumnDefinition.Comparable(
            nameof(LibraryChartRow.level),
            row => row?.LevelValue ?? TryParseLevel(row?.Level),
            "virtual_level_order",
            typeof(double?).Name,
            MainViewDataDependency.IdentitySortKey,
            nameof(LibraryChartRow.Level)),
        ChartListOrderColumnDefinition.Comparable(
            nameof(LibraryChartRow.clear),
            row => row?.Clear,
            "virtual_clear_order",
            typeof(ClearType).Name,
            MainViewDataDependency.Score),
        ChartListOrderColumnDefinition.Comparable(
            nameof(LibraryChartRow.rateDouble),
            row => row?.RateDouble,
            "virtual_rate_order",
            typeof(double?).Name,
            MainViewDataDependency.Score,
            nameof(LibraryChartRow.rank)),
        ChartListOrderColumnDefinition.Comparable(
            nameof(LibraryChartRow.score),
            row => row?.Score,
            "virtual_score_order",
            typeof(int?).Name,
            MainViewDataDependency.Score),
        ChartListOrderColumnDefinition.Comparable(
            nameof(LibraryChartRow.maxcombo),
            row => row?.MaxCombo,
            "virtual_maxcombo_order",
            typeof(int?).Name,
            MainViewDataDependency.Score),
        ChartListOrderColumnDefinition.Comparable(
            nameof(LibraryChartRow.minbp),
            row => row?.MinBp,
            "virtual_minbp_order",
            typeof(int?).Name,
            MainViewDataDependency.Score),
        ChartListOrderColumnDefinition.Comparable(
            nameof(LibraryChartRow.BpRatio),
            row => row?.BpRatio,
            "virtual_bp_ratio_order",
            typeof(double?).Name,
            MainViewDataDependency.Score | MainViewDataDependency.ChartInfo),
        ChartListOrderColumnDefinition.String(
            nameof(LibraryChartRow.rankingString),
            row => row?.RankingString ?? string.Empty,
            "virtual_ranking_string_order",
            MainViewDataDependency.Score),
        ChartListOrderColumnDefinition.Comparable(
            nameof(LibraryChartRow.rankingLastupdate),
            row => row?.RankingLastUpdate,
            "virtual_ranking_lastupdate_order",
            typeof(DateTime?).Name,
            MainViewDataDependency.Score),
        ChartListOrderColumnDefinition.Comparable(
            nameof(LibraryChartRow.ChartLevelSortKey),
            row => row?.ChartLevelSortKey,
            "virtual_chart_level_order",
            typeof(double?).Name,
            MainViewDataDependency.ChartInfo),
        ChartListOrderColumnDefinition.Comparable(
            nameof(LibraryChartRow.ChartDifficultySortKey),
            row => row?.ChartDifficultySortKey,
            "virtual_chart_difficulty_order",
            typeof(int?).Name,
            MainViewDataDependency.ChartInfo),
        ChartListOrderColumnDefinition.Comparable(
            nameof(LibraryChartRow.ChartMainBpmSortKey),
            row => row?.ChartMainBpmSortKey,
            "virtual_chart_main_bpm_order",
            typeof(double?).Name,
            MainViewDataDependency.ChartInfo),
        ChartListOrderColumnDefinition.Comparable(
            nameof(LibraryChartRow.ChartMaxBpmSortKey),
            row => row?.ChartMaxBpmSortKey,
            "virtual_chart_max_bpm_order",
            typeof(double?).Name,
            MainViewDataDependency.ChartInfo),
        ChartListOrderColumnDefinition.Comparable(
            nameof(LibraryChartRow.ChartMinBpmSortKey),
            row => row?.ChartMinBpmSortKey,
            "virtual_chart_min_bpm_order",
            typeof(double?).Name,
            MainViewDataDependency.ChartInfo),
        ChartListOrderColumnDefinition.Comparable(
            nameof(LibraryChartRow.ChartDurationSortKey),
            row => row?.ChartDurationSortKey,
            "virtual_chart_duration_order",
            typeof(int?).Name,
            MainViewDataDependency.ChartInfo),
        ChartListOrderColumnDefinition.Comparable(
            nameof(LibraryChartRow.ChartJudgeSortKey),
            row => row?.ChartJudgeSortKey,
            "virtual_chart_judge_order",
            typeof(int?).Name,
            MainViewDataDependency.ChartInfo),
        ChartListOrderColumnDefinition.Comparable(
            nameof(LibraryChartRow.ChartFeatureSortKey),
            row => row?.ChartFeatureSortKey,
            "virtual_chart_feature_order",
            typeof(int?).Name,
            MainViewDataDependency.ChartInfo),
        ChartListOrderColumnDefinition.Comparable(
            nameof(LibraryChartRow.ChartNotes),
            row => row?.ChartNotes,
            "virtual_chart_notes_order",
            typeof(int?).Name,
            MainViewDataDependency.ChartInfo),
        ChartListOrderColumnDefinition.Comparable(
            nameof(LibraryChartRow.ChartLongNotes),
            row => row?.ChartLongNotes,
            "virtual_chart_long_notes_order",
            typeof(int?).Name,
            MainViewDataDependency.ChartInfo),
        ChartListOrderColumnDefinition.Comparable(
            nameof(LibraryChartRow.ChartScratchNotes),
            row => row?.ChartScratchNotes,
            "virtual_chart_scratch_notes_order",
            typeof(int?).Name,
            MainViewDataDependency.ChartInfo),
        ChartListOrderColumnDefinition.Comparable(
            nameof(LibraryChartRow.ChartTotalSortKey),
            row => row?.ChartTotalSortKey,
            "virtual_chart_total_order",
            typeof(double?).Name,
            MainViewDataDependency.ChartInfo),
        ChartListOrderColumnDefinition.Comparable(
            nameof(LibraryChartRow.ChartTotalPerNoteSortKey),
            row => row?.ChartTotalPerNoteSortKey,
            "virtual_chart_total_per_note_order",
            typeof(double?).Name,
            MainViewDataDependency.ChartInfo),
        ChartListOrderColumnDefinition.Comparable(
            nameof(LibraryChartRow.ChartDensitySortKey),
            row => row?.ChartDensitySortKey,
            "virtual_chart_density_order",
            typeof(double?).Name,
            MainViewDataDependency.ChartInfo),
        ChartListOrderColumnDefinition.Comparable(
            nameof(LibraryChartRow.ChartPeakDensitySortKey),
            row => row?.ChartPeakDensitySortKey,
            "virtual_chart_peak_density_order",
            typeof(double?).Name,
            MainViewDataDependency.ChartInfo),
        ChartListOrderColumnDefinition.Comparable(
            nameof(LibraryChartRow.ChartEndDensitySortKey),
            row => row?.ChartEndDensitySortKey,
            "virtual_chart_end_density_order",
            typeof(double?).Name,
            MainViewDataDependency.ChartInfo),
        ChartListOrderColumnDefinition.Comparable(
            nameof(LibraryChartRow.ChartSoflanCount),
            row => row?.ChartSoflanCount,
            "virtual_chart_soflan_count_order",
            typeof(int?).Name,
            MainViewDataDependency.ChartInfo)
    ];

    /// <summary>並列整列を始める件数です。実測では8,000件で逐次と同程度、32,000件で約2倍速くなります。</summary>
    internal const int ParallelSortThreshold = 16384;

    private ChartListOrder(
        int[] indexes,
        string columnName,
        ListSortDirection direction,
        string sortProfile,
        string propertyTypeName,
        string stringSortKind)
    {
        int[] ownedIndexes = indexes?.ToArray() ?? [];
        Indexes = Array.AsReadOnly(ownedIndexes);
        ColumnName = columnName ?? string.Empty;
        Direction = direction;
        SortProfile = sortProfile ?? string.Empty;
        PropertyTypeName = propertyTypeName ?? string.Empty;
        StringSortKind = stringSortKind ?? string.Empty;
    }

    internal IReadOnlyList<int> Indexes { get; }

    internal string ColumnName { get; }

    internal ListSortDirection Direction { get; }

    internal string SortProfile { get; }

    internal string PropertyTypeName { get; }

    internal string StringSortKind { get; }

    internal int Count => Indexes.Count;

    /// <summary>捕捉済みの全入力で既存添字順が正しいかを線形検査します。列・副キーTitle・同値時の元順序が保たれる場合だけ再利用でき、入力や表示行を複製しません。</summary>
    internal bool IsSortedFor(IReadOnlyList<ChartListSourceRow> rows)
    {
        if (Count != (rows?.Count ?? 0)) { return false; }
        if (Count == 0) { return true; }
        int previousIndex = Indexes[0];
        if (previousIndex < 0 || previousIndex >= Count) { return false; }
        Func<ChartListSourceRow, ChartListCapturedSortKey> captureKey = CreateKeyCapture(ColumnName);
        ChartListCapturedSortKey previous = captureKey(rows[previousIndex]);
        for (int i = 1; i < Count; i++)
        {
            int index = Indexes[i];
            if (index < 0 || index >= Count) { return false; }
            ChartListCapturedSortKey current = captureKey(rows[index]);
            int comparison = CompareKeys(previous, current, Direction);
            if (comparison > 0 || comparison == 0 && previousIndex >= index) { return false; }
            previousIndex = index;
            previous = current;
        }
        return true;
    }

    /// <summary>全体整列と局所挿入で同じ列・同じ比較規則を使うため、不変の派生キーを捕捉します。</summary>
    internal static ChartListCapturedSortKey CaptureKey(ChartListSourceRow row, string columnName) => CreateKeyCapture(columnName)(row);

    /// <summary>列定義を一度だけ検索し、多数の行から続けてキーを捕捉する関数を返します。</summary>
    internal static Func<ChartListSourceRow, ChartListCapturedSortKey> CreateKeyCapture(string columnName)
    {
        if (!TryGetVirtualSortColumnDefinition(columnName, out ChartListOrderColumnDefinition definition))
        {
            throw new ArgumentException("Unknown chart sort column.", nameof(columnName));
        }
        if (definition.KeyKind == ChartListOrderKeyKind.String)
        {
            Func<ChartListSourceRow, string> selectText = definition.StringKeySelector;
            return row => new(selectText(row), row.Title ?? string.Empty, ChartListOrderKeyKind.String);
        }
        Func<ChartListSourceRow, IComparable> selectValue = definition.ComparableKeySelector;
        return row => new(selectValue(row), row.Title ?? string.Empty, ChartListOrderKeyKind.Comparable);
    }

    /// <summary>基準順序の同値判定を除く、列と副キーTitleの共通比較です。</summary>
    internal static int CompareKeys(ChartListCapturedSortKey left, ChartListCapturedSortKey right, ListSortDirection direction)
    {
        int compared = left.Kind == ChartListOrderKeyKind.String
            ? StringComparer.OrdinalIgnoreCase.Compare(left.Primary as string, right.Primary as string)
            : CompareComparable(left.Primary, right.Primary);
        if (compared != 0) { return direction == ListSortDirection.Descending ? -Math.Sign(compared) : compared; }
        return StringComparer.OrdinalIgnoreCase.Compare(left.Title, right.Title);
    }

    internal static ChartListOrder CreateTitleAscending(IReadOnlyList<ChartListSourceRow> rows)
    {
        TryCreate(rows, nameof(LibraryChartRow.Title), ListSortDirection.Ascending, out ChartListOrder order);
        return order;
    }

    internal ChartListOrder WithIndexes(int[] indexes)
    {
        return new ChartListOrder(
            indexes ?? [],
            ColumnName,
            Direction,
            SortProfile,
            PropertyTypeName,
            StringSortKind);
    }

    /// <summary>
    /// 主キーと題名を基準順に一度だけ捕捉し、列・題名・基準位置の順で整列します。通常一覧の元集合では、題名の代わりに共有の題名順の位置を使います。
    /// 呼出し側が既に列ごとの並列処理なら <paramref name="allowParallel"/> を偽にし、並列を重ねません。並列でも結果は逐次と同じです。
    /// </summary>
    internal static bool TryCreate(
        IReadOnlyList<ChartListSourceRow> rows,
        string columnName,
        ListSortDirection direction,
        out ChartListOrder order,
        bool allowParallel = true)
    {
        order = null;
        if (!TryGetVirtualSortColumnDefinition(columnName, out ChartListOrderColumnDefinition definition))
        {
            return false;
        }

        var source = rows as NormalLibrarySourceRows;
        IReadOnlyList<ChartListSourceRow> safeRows = source?.GetOrderedRows() ?? rows ?? [];
        order = Sort(definition, direction, safeRows.Count, index => definition.StringKeySelector(safeRows[index]),
            index => definition.ComparableKeySelector(safeRows[index]), index => safeRows[index]?.Title, source, allowParallel);
        return true;
    }

    /// <summary>捕捉済みの組だけから、行の値を読み直さずに <see cref="TryCreate"/> と同じ順序を作ります。</summary>
    internal static ChartListOrder Create(NormalLibraryOrderEntries captured, ListSortDirection direction)
    {
        if (!TryGetVirtualSortColumnDefinition(captured.ColumnName, out ChartListOrderColumnDefinition definition))
        {
            throw new ArgumentException("Unknown chart sort column.", nameof(captured));
        }
        return Sort(definition, direction, captured.Count, index => captured[index].Key.Primary as string,
            index => captured[index].Key.Primary, index => captured[index].Key.Title, captured.Source, allowParallel: true);
    }

    /// <summary>行を題名と基準位置の順に並べた、基準位置の配列を返します。題名の列の昇順と同じ順序です。</summary>
    internal static int[] SortTitles(ChartListSourceRow[] rows, bool allowParallel)
    {
        string[] titles = new string[rows.Length];
        for (int index = 0; index < titles.Length; index++) { titles[index] = rows[index].Title ?? string.Empty; }
        return SortIndexes(titles, null, null, StringComparer.OrdinalIgnoreCase, ListSortDirection.Ascending, UseParallel(titles.Length, allowParallel));
    }

    private static bool UseParallel(int count, bool allowParallel)
        => allowParallel && count >= ParallelSortThreshold && Environment.ProcessorCount > 1;

    private static ChartListOrder Sort(ChartListOrderColumnDefinition definition, ListSortDirection direction, int count,
        Func<int, string> readText, Func<int, IComparable> readValue, Func<int, string> readTitle, NormalLibrarySourceRows source, bool allowParallel)
    {
        bool byTitle = definition.NormalizedColumnName == nameof(LibraryChartRow.Title);
        NormalLibraryTitleOrder titleOrder = source?.GetTitleOrder(allowParallel);
        // 題名の列では副キーが主キーと同じ値・同じ比較規則になり、常に同値なので使いません。
        string[] titles = byTitle || titleOrder != null ? null : new string[count];
        bool parallel = UseParallel(count, allowParallel);
        int[] indexes = byTitle && titleOrder != null && direction == ListSortDirection.Ascending ? titleOrder.Indexes
            : definition.KeyKind == ChartListOrderKeyKind.Comparable
            ? SortIndexes(ReadKeys(readValue), titles, titleOrder?.Positions, Comparer<IComparable>.Create(CompareComparable), direction, parallel)
            : SortIndexes(ReadKeys(readText), titles, titleOrder?.Positions, StringComparer.OrdinalIgnoreCase, direction, parallel);
        return new ChartListOrder(indexes, definition.NormalizedColumnName, direction, definition.SortProfile,
            definition.PropertyTypeName, definition.StringSortKind);

        TKey[] ReadKeys<TKey>(Func<int, TKey> read)
        {
            var keys = new TKey[count];
            for (int index = 0; index < keys.Length; index++)
            {
                keys[index] = read(index);
                if (titles != null) { titles[index] = readTitle(index) ?? string.Empty; }
            }
            return keys;
        }
    }

    /// <summary>
    /// 捕捉済みのキーで基準位置を整列します。並列の整列は安定でないため、基準位置までを比較して逐次と同じ順序に確定します。
    /// <paramref name="titlePositions"/> は題名と基準位置の順を表すので、あれば題名と基準位置の代わりに比較します。
    /// </summary>
    private static int[] SortIndexes<TKey>(TKey[] keys, string[] titles, int[] titlePositions, IComparer<TKey> comparer, ListSortDirection direction, bool parallel)
    {
        bool descending = direction == ListSortDirection.Descending;
        if (parallel)
        {
            ParallelQuery<int> source = ParallelEnumerable.Range(0, keys.Length);
            OrderedParallelQuery<int> ordered = descending
                ? source.OrderByDescending(index => keys[index], comparer)
                : source.OrderBy(index => keys[index], comparer);
            if (titlePositions != null) { return [.. ordered.ThenBy(index => titlePositions[index])]; }
            if (titles != null) { ordered = ordered.ThenBy(index => titles[index], StringComparer.OrdinalIgnoreCase); }
            return [.. ordered.ThenBy(index => index)];
        }
        IEnumerable<int> sequential = Enumerable.Range(0, keys.Length);
        IOrderedEnumerable<int> stable = descending
            ? sequential.OrderByDescending(index => keys[index], comparer)
            : sequential.OrderBy(index => keys[index], comparer);
        if (titlePositions != null) { return [.. stable.ThenBy(index => titlePositions[index])]; }
        if (titles != null) { stable = stable.ThenBy(index => titles[index], StringComparer.OrdinalIgnoreCase); }
        return [.. stable];
    }

    internal static bool TryGetVirtualSortColumnMetadata(string columnName, out ChartListOrderColumnMetadata metadata)
    {
        if (TryGetVirtualSortColumnDefinition(columnName, out ChartListOrderColumnDefinition definition))
        {
            metadata = new ChartListOrderColumnMetadata(
                definition.NormalizedColumnName,
                definition.KeyKind,
                definition.PropertyTypeName,
                definition.SortProfile,
                definition.StringSortKind,
                definition.Dependency,
                definition.PrewarmPriority);
            return true;
        }

        metadata = default;
        return false;
    }

    internal static IReadOnlyList<ChartListOrderColumnMetadata> GetVirtualSortColumnMetadata()
    {
        return [.. columnDefinitions
            .Select(definition => new ChartListOrderColumnMetadata(
                definition.NormalizedColumnName,
                definition.KeyKind,
                definition.PropertyTypeName,
                definition.SortProfile,
                definition.StringSortKind,
                definition.Dependency,
                definition.PrewarmPriority))];
    }

    internal static bool TryNormalizeVirtualSortColumn(string columnName, out string normalizedColumnName)
    {
        if (TryGetVirtualSortColumnDefinition(columnName, out ChartListOrderColumnDefinition definition))
        {
            normalizedColumnName = definition.NormalizedColumnName;
            return true;
        }

        normalizedColumnName = string.Empty;
        return false;
    }

    private static bool TryGetVirtualSortColumnDefinition(string columnName, out ChartListOrderColumnDefinition definition)
    {
        string lookup = string.IsNullOrWhiteSpace(columnName) ? nameof(LibraryChartRow.Title) : columnName;
        foreach (ChartListOrderColumnDefinition candidate in columnDefinitions)
        {
            if (candidate.Matches(lookup))
            {
                definition = candidate;
                return true;
            }
        }

        definition = default;
        return false;
    }

    private static int CompareComparable(IComparable left, IComparable right)
    {
        if (ReferenceEquals(left, right))
        {
            return 0;
        }
        if (left == null)
        {
            return -1;
        }
        if (right == null)
        {
            return 1;
        }
        return left.CompareTo(right);
    }

    private static double? TryParseLevel(string levelText)
    {
        if (string.IsNullOrWhiteSpace(levelText))
        {
            return null;
        }
        if (double.TryParse(levelText, NumberStyles.Float, CultureInfo.InvariantCulture, out double invariantCultureValue))
        {
            return invariantCultureValue;
        }
        return null;
    }
}

/// <summary>順序の実依存だけを保持する短命の派生キーです。表示列の第二正本には使いません。</summary>
internal readonly record struct ChartListCapturedSortKey(IComparable Primary, string Title, ChartListOrderKeyKind Kind);

internal enum ChartListOrderKeyKind
{
    String,
    Comparable
}

internal readonly struct ChartListOrderColumnMetadata
{
    internal ChartListOrderColumnMetadata(
        string normalizedColumnName,
        ChartListOrderKeyKind keyKind,
        string propertyTypeName,
        string sortProfile,
        string stringSortKind,
        MainViewDataDependency dependency,
        int prewarmPriority)
    {
        NormalizedColumnName = normalizedColumnName ?? string.Empty;
        KeyKind = keyKind;
        PropertyTypeName = propertyTypeName ?? string.Empty;
        SortProfile = sortProfile ?? string.Empty;
        StringSortKind = stringSortKind ?? string.Empty;
        Dependency = dependency;
        PrewarmPriority = prewarmPriority;
    }

    internal string NormalizedColumnName { get; }

    internal ChartListOrderKeyKind KeyKind { get; }

    internal string PropertyTypeName { get; }

    internal string SortProfile { get; }

    internal string StringSortKind { get; }

    internal MainViewDataDependency Dependency { get; }

    internal int PrewarmPriority { get; }
}

internal readonly struct ChartListOrderColumnDefinition
{
    private readonly string[] aliases;

    private ChartListOrderColumnDefinition(
        string normalizedColumnName,
        ChartListOrderKeyKind keyKind,
        Func<ChartListSourceRow, string> stringKeySelector,
        Func<ChartListSourceRow, IComparable> comparableKeySelector,
        string sortProfile,
        string propertyTypeName,
        string stringSortKind,
        MainViewDataDependency dependency,
        string[] aliases)
    {
        NormalizedColumnName = normalizedColumnName ?? string.Empty;
        KeyKind = keyKind;
        StringKeySelector = stringKeySelector ?? (_ => string.Empty);
        ComparableKeySelector = comparableKeySelector ?? (_ => null);
        SortProfile = sortProfile ?? string.Empty;
        PropertyTypeName = propertyTypeName ?? string.Empty;
        StringSortKind = stringSortKind ?? string.Empty;
        Dependency = dependency;
        PrewarmPriority = ResolvePrewarmPriority(NormalizedColumnName);
        this.aliases = aliases ?? [];
    }

    internal string NormalizedColumnName { get; }

    internal ChartListOrderKeyKind KeyKind { get; }

    internal Func<ChartListSourceRow, string> StringKeySelector { get; }

    internal Func<ChartListSourceRow, IComparable> ComparableKeySelector { get; }

    internal string SortProfile { get; }

    internal string PropertyTypeName { get; }

    internal string StringSortKind { get; }

    internal MainViewDataDependency Dependency { get; }

    internal int PrewarmPriority { get; }

    /// <summary>文字列の比較規則・依存・別名を登録し、起動時の準備優先度は列名の共通定義から決定します。</summary>
    internal static ChartListOrderColumnDefinition String(
        string normalizedColumnName,
        Func<ChartListSourceRow, string> keySelector,
        string sortProfile,
        MainViewDataDependency dependency,
        string propertyTypeName = null,
        params string[] aliases)
    {
        return new ChartListOrderColumnDefinition(
            normalizedColumnName,
            ChartListOrderKeyKind.String,
            keySelector,
            null,
            sortProfile,
            propertyTypeName ?? nameof(String),
            "ordinal_ignore_case",
            dependency,
            aliases);
    }

    /// <summary>比較可能な値の規則・依存・別名を登録し、起動時の準備優先度は列名の共通定義から決定します。</summary>
    internal static ChartListOrderColumnDefinition Comparable(
        string normalizedColumnName,
        Func<ChartListSourceRow, IComparable> keySelector,
        string sortProfile,
        string propertyTypeName,
        MainViewDataDependency dependency,
        params string[] aliases)
    {
        return new ChartListOrderColumnDefinition(
            normalizedColumnName,
            ChartListOrderKeyKind.Comparable,
            null,
            keySelector,
            sortProfile,
            propertyTypeName,
            "typed",
            dependency,
            aliases);
    }

    internal bool Matches(string columnName)
    {
        if (string.Equals(columnName, NormalizedColumnName, StringComparison.Ordinal))
        {
            return true;
        }
        return aliases.Any(alias => string.Equals(columnName, alias, StringComparison.Ordinal));
    }

    private static int ResolvePrewarmPriority(string normalizedColumnName)
    {
        return normalizedColumnName switch
        {
            nameof(LibraryChartRow.Title) or nameof(LibraryChartRow.Folder) or nameof(LibraryChartRow.path) or nameof(LibraryChartRow.Artist) => 1,
            nameof(LibraryChartRow.clear) or nameof(LibraryChartRow.rateDouble) or nameof(LibraryChartRow.minbp) or nameof(LibraryChartRow.ChartJudgeSortKey) or nameof(LibraryChartRow.ChartNotes) or nameof(LibraryChartRow.ChartLongNotes) or nameof(LibraryChartRow.ChartScratchNotes) or nameof(LibraryChartRow.ChartMainBpmSortKey) or nameof(LibraryChartRow.ChartMinBpmSortKey) or nameof(LibraryChartRow.ChartMaxBpmSortKey) or nameof(LibraryChartRow.ChartSoflanCount) or nameof(LibraryChartRow.ChartTotalSortKey) or nameof(LibraryChartRow.ChartTotalPerNoteSortKey) or nameof(LibraryChartRow.ChartDurationSortKey) or nameof(LibraryChartRow.ChartDensitySortKey) or nameof(LibraryChartRow.ChartPeakDensitySortKey) or nameof(LibraryChartRow.ChartEndDensitySortKey) => 2,
            nameof(LibraryChartRow.WAVHealth) or nameof(LibraryChartRow.BGAHealth) or nameof(LibraryChartRow.MovieHealth) or nameof(LibraryChartRow.encoding) or nameof(LibraryChartRow.WarningDigestText) or nameof(LibraryChartRow.level) => 0,
            _ => 3,
        };
    }
}
