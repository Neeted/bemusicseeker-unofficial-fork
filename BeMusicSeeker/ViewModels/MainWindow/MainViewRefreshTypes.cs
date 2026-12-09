using System;

namespace BeMusicSeeker.ViewModels;

/// <summary>
/// 一覧を再評価させる入力の種類です。並べ替えのキーが複数の入力を使う場合は組み合わせます。
/// </summary>
[Flags]
internal enum MainViewDataDependency
{
    Unknown = 0,
    SourceMembership = 1 << 0,
    IdentitySortKey = 1 << 1,
    InstallDestination = 1 << 2,
    ChartInfo = 1 << 3,
    Score = 1 << 4,
    Maintenance = 1 << 5,
    Warning = 1 << 6,
    ReferenceTables = 1 << 7
}

/// <summary>
/// Describes how the main view should react to a data dependency change.
/// </summary>
internal enum MainViewRefreshAction
{
    Refresh,
    RefreshDisplay,
    SkipMainViewRefresh
}

/// <summary>
/// Captures the refresh action chosen for a main-view data change and the reason logged for diagnostics.
/// </summary>
internal readonly struct MainViewRefreshDecision
{
    internal MainViewRefreshDecision(
        MainViewRefreshAction action,
        MainViewDataDependency dependency,
        MainViewDataDependency sortDependency,
        string reason,
        string detail)
    {
        Action = action;
        Dependency = dependency;
        SortDependency = sortDependency;
        Reason = reason ?? string.Empty;
        Detail = detail ?? string.Empty;
    }

    internal MainViewRefreshAction Action { get; }

    internal MainViewDataDependency Dependency { get; }

    internal MainViewDataDependency SortDependency { get; }

    internal string Reason { get; }

    internal string Detail { get; }

    internal bool ShouldRefresh => Action == MainViewRefreshAction.Refresh;

    internal bool ShouldRefreshDisplay => Action == MainViewRefreshAction.RefreshDisplay;
}
