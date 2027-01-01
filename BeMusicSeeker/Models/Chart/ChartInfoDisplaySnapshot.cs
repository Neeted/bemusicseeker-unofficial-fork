using BeMusicSeeker.Models.BmsLibraryInternal;

namespace BeMusicSeeker.Models;

/// <summary>
/// 変更不能な譜面詳細を、一覧の表示値と並べ替えキーとして読む窓口です。値は読まれたときに計算します。
/// 一覧は全行分を作り、実際に表示するのは画面内の行だけなので、表示文字列を先に作りません。既定値は詳細がない譜面を表します。
/// </summary>
internal readonly struct ChartInfoDisplaySnapshot(ChartDetails chartInfo)
{
    internal string ChartLevelText => ChartInfoDisplayFormatter.FormatOptionalInt(chartInfo?.level);

    internal double? ChartLevelSortKey => chartInfo?.level ?? 0;

    internal bool ChartLevelUndefined => chartInfo == null || !chartInfo.level.HasValue;

    internal string ChartDifficultyText => ChartInfoDisplayFormatter.FormatDifficulty(chartInfo?.difficulty);

    internal int? ChartDifficultySortKey => chartInfo?.difficulty;

    internal string ChartDifficultyColorKey => ChartInfoDisplayFormatter.GetDifficultyColorKey(chartInfo?.difficulty);

    internal bool ChartDifficultyUndefined => chartInfo == null || !chartInfo.difficulty_defined;

    internal string ChartMainBpmText => ChartInfoDisplayFormatter.FormatOptionalDouble(chartInfo?.mainbpm);

    internal double? ChartMainBpmSortKey => chartInfo?.mainbpm;

    internal string ChartMaxBpmText => ChartInfoDisplayFormatter.FormatOptionalDouble(chartInfo?.maxbpm);

    internal double? ChartMaxBpmSortKey => chartInfo?.maxbpm;

    internal string ChartMinBpmText => ChartInfoDisplayFormatter.FormatOptionalDouble(chartInfo?.minbpm);

    internal double? ChartMinBpmSortKey => chartInfo?.minbpm;

    internal string ChartDurationText => ChartInfoDisplayFormatter.FormatDuration(chartInfo?.length);

    internal int? ChartDurationSortKey => chartInfo?.length;

    internal string ChartJudgeText => ChartInfoDisplayFormatter.FormatJudge(chartInfo?.judge);

    internal int? ChartJudgeSortKey => chartInfo?.judge;

    internal string ChartJudgeColorKey => ChartInfoDisplayFormatter.GetJudgeColorKey(chartInfo?.judge);

    internal string ChartJudgePercentText => ChartInfoDisplayFormatter.FormatOptionalInt(chartInfo?.judge);

    internal string ChartFeatureText => chartInfo == null ? string.Empty : ChartInfoDisplayFormatter.FormatFeature(chartInfo.feature);

    internal int? ChartFeatureSortKey => chartInfo?.feature;

    internal int? ChartNotes => chartInfo?.notes;

    internal int? ChartLongNotes => chartInfo?.ln;

    internal int? ChartScratchNotes => ChartInfoDisplayFormatter.GetScratchNotes(chartInfo);

    internal string ChartTotalText => ChartInfoDisplayFormatter.FormatOptionalDouble(chartInfo?.total);

    internal double? ChartTotalSortKey => chartInfo?.total;

    internal bool ChartTotalUndefined => chartInfo == null || !chartInfo.total_defined;

    internal string ChartTotalPerNoteText => ChartInfoDisplayFormatter.FormatFixedTwo(ChartInfoDisplayFormatter.GetTotalPerNote(chartInfo));

    internal double? ChartTotalPerNoteSortKey => ChartInfoDisplayFormatter.GetTotalPerNote(chartInfo);

    internal string ChartDensityText => ChartInfoDisplayFormatter.FormatOptionalDouble(chartInfo?.density);

    internal double? ChartDensitySortKey => chartInfo?.density;

    internal string ChartPeakDensityText => ChartInfoDisplayFormatter.FormatOptionalDouble(chartInfo?.peakdensity);

    internal double? ChartPeakDensitySortKey => chartInfo?.peakdensity;

    internal string ChartEndDensityText => ChartInfoDisplayFormatter.FormatOptionalDouble(chartInfo?.enddensity);

    internal double? ChartEndDensitySortKey => chartInfo?.enddensity;

    internal int? ChartSoflanCount => chartInfo?.speedchange_count;
}
