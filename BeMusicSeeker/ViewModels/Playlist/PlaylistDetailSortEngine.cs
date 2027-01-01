using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using BeMusicSeeker.Models.Utils;
using Ribbit.Util;

namespace BeMusicSeeker.ViewModels;

/// <summary>
/// プレイリスト詳細の元行の並び順を決めます。全体の整列と局所の挿入は、列ごとに一つの定義（値の取得と比較器）を共有します。
/// どの列も、主キー、題名、表の基準順、渡された順の順に比べます。題名は昇順・降順のどちらでも昇順です。
/// </summary>
internal static class PlaylistDetailSortEngine
{
    private static readonly ConcurrentDictionary<string, SortColumn> columns = new(StringComparer.Ordinal);

    /// <summary>元行を指定した列と方向で整列します。渡された一覧は変更しません。</summary>
    internal static List<PlaylistDetailSourceRow> Sort(IEnumerable<PlaylistDetailSourceRow> source, ChartListSortParameters sortParameters, out string sortProfile)
    {
        SortColumn column = GetColumn(sortParameters?.ColumnsName);
        sortProfile = column.Profile;
        PlaylistDetailSourceRow[] rows = OrderByEntry([.. source ?? []]);
        int[] order = column.Order(rows, sortParameters?.Direction ?? ListSortDirection.Ascending);
        var sorted = new List<PlaylistDetailSourceRow>(order.Length);
        foreach (int index in order) { sorted.Add(rows[index]); }
        return sorted;
    }

    /// <summary>局所挿入も全体 sort と同じ比較規則を使い、同値では表の基準順を保ちます。</summary>
    internal static int Compare(PlaylistDetailSourceRow left, PlaylistDetailSourceRow right, PlaylistRequestIdentity identity)
    {
        int compared = GetColumn(identity.SortColumnName).Compare(left, right, identity.SortDirection);
        return compared == 0 ? left.EntryOrder.CompareTo(right.EntryOrder) : compared;
    }

    /// <summary>列の比較器と題名 tie-break が同値で、明示順も同じときだけ再配置を省略します。</summary>
    internal static bool HaveSameSortInput(PlaylistDetailSourceRow left, PlaylistDetailSourceRow right, PlaylistRequestIdentity identity)
        => left.EntryOrder == right.EntryOrder && GetColumn(identity.SortColumnName).Compare(left, right, identity.SortDirection) == 0;

    /// <summary>整列は同値を渡された順で決めるため、表の基準順でない入力だけを先に基準順へ並べます。</summary>
    private static PlaylistDetailSourceRow[] OrderByEntry(PlaylistDetailSourceRow[] rows)
    {
        for (int index = 1; index < rows.Length; index++)
        {
            if (rows[index - 1].EntryOrder > rows[index].EntryOrder) { return [.. rows.OrderBy(row => row.EntryOrder)]; }
        }
        return rows;
    }

    private static SortColumn GetColumn(string name) => columns.GetOrAdd(string.IsNullOrWhiteSpace(name) ? nameof(PlaylistDetailSourceRow.Title) : name, CreateColumn);

    private static SortColumn CreateColumn(string name)
    {
        switch (name)
        {
            case nameof(PlaylistDetailSourceRow.Title): return new TextColumn("string_fast_ordinal_ignore_case", GetTitle, isTitle: true);
            case nameof(PlaylistDetailSourceRow.Folder): return new NaturalFolderColumn();
            case nameof(PlaylistDetailRow.Level) or "level": return new ValueColumn<double?>("level_mixed_double", GetLevel);
            case "rank": name = nameof(PlaylistDetailSourceRow.rateDouble); break;
        }
        PropertyInfo property = typeof(PlaylistDetailSourceRow).GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        if (property == null) { return new TextColumn("string_fast_fallback", _ => string.Empty); }
        Type type = property.PropertyType;
        if (type == typeof(string)) { return new TextColumn("string_fast_ordinal_ignore_case", CompileSelector<string>(property)); }
        if (type.IsEnum) { return new ValueColumn<int>("enum", CompileSelector<int>(property)); }
        if (type == typeof(DateTime)) { return new ValueColumn<DateTime>("date", CompileSelector<DateTime>(property)); }
        if (type == typeof(DateTime?)) { return new ValueColumn<DateTime?>("date", CompileSelector<DateTime?>(property)); }
        if (type == typeof(bool)) { return new ValueColumn<bool>("numeric_bool", CompileSelector<bool>(property)); }
        if (type == typeof(bool?)) { return new ValueColumn<bool?>("numeric_bool", CompileSelector<bool?>(property)); }
        if (type == typeof(int)) { return new ValueColumn<int>("numeric_int32", CompileSelector<int>(property)); }
        if (type == typeof(int?)) { return new ValueColumn<int?>("numeric_int32", CompileSelector<int?>(property)); }
        if (type == typeof(double)) { return new ValueColumn<double>("numeric_double", CompileSelector<double>(property)); }
        if (type == typeof(double?)) { return new ValueColumn<double?>("numeric_double", CompileSelector<double?>(property)); }
        Func<PlaylistDetailSourceRow, object> read = CompileSelector<object>(property);
        return new TextColumn("string_fast_fallback", row => read(row)?.ToString());
    }

    private static Func<PlaylistDetailSourceRow, TKey> CompileSelector<TKey>(PropertyInfo property)
    {
        ParameterExpression row = Expression.Parameter(typeof(PlaylistDetailSourceRow), "row");
        Expression member = Expression.Property(row, property);
        return Expression.Lambda<Func<PlaylistDetailSourceRow, TKey>>(member.Type == typeof(TKey) ? member : Expression.Convert(member, typeof(TKey)), row).Compile();
    }

    private static string GetTitle(PlaylistDetailSourceRow row) => row.Title ?? string.Empty;

    private static double? GetLevel(PlaylistDetailSourceRow row)
        => row.EntryLevelSortKey ?? (double.TryParse(row.Level, NumberStyles.Float, CultureInfo.InvariantCulture, out double level) ? level : null);

    /// <summary>一つの列の並び順です。</summary>
    private abstract class SortColumn(string profile)
    {
        internal string Profile { get; } = profile;

        /// <summary>基準順に並んだ行を整列し、行の番号を返します。</summary>
        internal abstract int[] Order(PlaylistDetailSourceRow[] rows, ListSortDirection direction);

        /// <summary>主キーと題名を比べます。</summary>
        internal abstract int Compare(PlaylistDetailSourceRow left, PlaylistDetailSourceRow right, ListSortDirection direction);

        /// <summary>行の順に、比較に使う値を一度だけ読みます。</summary>
        protected static TKey[] Capture<TKey>(PlaylistDetailSourceRow[] rows, Func<PlaylistDetailSourceRow, TKey> select)
        {
            var keys = new TKey[rows.Length];
            IndexedWork.For(keys.Length, index => keys[index] = select(rows[index]), default);
            return keys;
        }
    }

    /// <summary>主キーの比較器と、大文字・小文字を区別しない題名で比べる列です。</summary>
    private class KeyColumn<TKey>(string profile, Func<PlaylistDetailSourceRow, TKey> select, IComparer<TKey> comparer, bool isTitle) : SortColumn(profile)
    {
        internal override int[] Order(PlaylistDetailSourceRow[] rows, ListSortDirection direction)
            // 題名の列では副キーが主キーと同じ値・同じ比較規則になり、常に同値なので使いません。
            => IndexedWork.SortIndexes(Capture(rows, select), comparer, isTitle ? null : Capture(rows, GetTitle), StringComparer.OrdinalIgnoreCase, direction);

        internal override int Compare(PlaylistDetailSourceRow left, PlaylistDetailSourceRow right, ListSortDirection direction)
        {
            int compared = comparer.Compare(select(left), select(right));
            return compared == 0 ? StringComparer.OrdinalIgnoreCase.Compare(GetTitle(left), GetTitle(right))
                : direction == ListSortDirection.Descending ? -Math.Sign(compared) : compared;
        }
    }

    private sealed class TextColumn(string profile, Func<PlaylistDetailSourceRow, string> select, bool isTitle = false)
        : KeyColumn<string>(profile, row => select(row) ?? string.Empty, StringComparer.OrdinalIgnoreCase, isTitle);

    private sealed class ValueColumn<TKey>(string profile, Func<PlaylistDetailSourceRow, TKey> select)
        : KeyColumn<TKey>(profile, select, Comparer<TKey>.Default, isTitle: false);

    /// <summary>
    /// フォルダと題名を自然順で比べる列です。空のフォルダは、どちらの方向でも最後に置きます。
    /// 整列では、少ない種類が多数の行に現れるフォルダを値ごとの順位へ、題名を行ごとに一度だけ作る比較キーへ置き換え、比較のたびの分割を避けます。
    /// </summary>
    private sealed class NaturalFolderColumn() : SortColumn("folder_natural")
    {
        private static readonly Comparer<NaturalSortKey> titleComparer =
            Comparer<NaturalSortKey>.Create(static (left, right) => NaturalSortKey.Compare(left, right, isWhiteSpacePrior: false));

        internal override int[] Order(PlaylistDetailSourceRow[] rows, ListSortDirection direction)
        {
            Dictionary<string, int> ranks = RankFolders(rows, direction);
            return IndexedWork.SortIndexes(Capture(rows, row => ranks[row.Folder ?? string.Empty]), Comparer<int>.Default,
                Capture(rows, row => NaturalSortKey.Create(GetTitle(row))), titleComparer, direction);
        }

        internal override int Compare(PlaylistDetailSourceRow left, PlaylistDetailSourceRow right, ListSortDirection direction)
        {
            bool descending = direction == ListSortDirection.Descending;
            int compared = CompareNatural(left.Folder, right.Folder, isWhiteSpacePrior: descending);
            return compared == 0 ? CompareNatural(GetTitle(left), GetTitle(right), isWhiteSpacePrior: false)
                : descending ? -Math.Sign(compared) : compared;
        }

        private static int CompareNatural(string left, string right, bool isWhiteSpacePrior)
            => string.Equals(left, right, StringComparison.Ordinal) ? 0
                : NaturalSortKey.Compare(NaturalSortKey.Create(left), NaturalSortKey.Create(right), isWhiteSpacePrior);

        /// <summary>自然順で同じ扱いのフォルダ名へ同じ順位を付けます。</summary>
        private static Dictionary<string, int> RankFolders(PlaylistDetailSourceRow[] rows, ListSortDirection direction)
        {
            var comparer = new NaturalComparer(isWhiteSpacePrior: direction == ListSortDirection.Descending);
            string[] folders = [.. rows.Select(row => row.Folder ?? string.Empty).Distinct(StringComparer.Ordinal)];
            Array.Sort(folders, comparer);
            var ranks = new Dictionary<string, int>(folders.Length, StringComparer.Ordinal);
            int rank = 0;
            for (int index = 0; index < folders.Length; index++)
            {
                if (index > 0 && comparer.Compare(folders[index - 1], folders[index]) != 0) { rank++; }
                ranks.Add(folders[index], rank);
            }
            return ranks;
        }
    }
}
