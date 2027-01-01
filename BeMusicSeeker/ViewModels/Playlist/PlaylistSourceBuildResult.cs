using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.Serialization;

namespace BeMusicSeeker.ViewModels;

/// <summary>
/// 元集合の構築の区間別の時間（ミリ秒）です。性能ログだけに使います。
/// </summary>
internal sealed class PlaylistSourceBuildTimings
{
    /// <summary>項目の読込みと捕捉、範囲の選択です。</summary>
    internal long EntriesMs;
    /// <summary>所持譜面の解決です。</summary>
    internal long CandidateMs;
    /// <summary>参照入力の捕捉です。</summary>
    internal long ReferenceMs;
    /// <summary>成績の捕捉です。</summary>
    internal long ScoreMs;
    /// <summary>行の投影です。</summary>
    internal long ProjectionMs;
    /// <summary>行の投影の間に、GCがプロセス全体を停止した時間です。</summary>
    internal long ProjectionGcPauseMs;
    /// <summary>行の投影の間に始まったGCの回数です。</summary>
    internal int ProjectionGcCount;
    /// <summary>依存索引の作成です。</summary>
    internal long DependencyMs;
}

/// <summary>
/// playlist source build stage の結果です。
/// </summary>
internal sealed class PlaylistSourceBuildResult
{
    internal PlaylistSourceBuildResult(
        List<PlaylistDetailSourceRow> sourceRows,
        PlaylistSourceBuildTimings timings)
    {
        SourceRows = sourceRows ?? [];
        SourceCount = SourceRows.Count;
        FolderCount = SourceCount;
        Timings = timings;
    }

    internal List<PlaylistDetailSourceRow> SourceRows { get; }
    internal ChartListReferenceInput ReferenceInput { get; init; }
    /// <summary>構築の開始時に読んだ配送済みの索引です。全行の本体候補の判定に使い、元集合の反映済みの索引になります。未構築は null です。</summary>
    internal BeMusicSeeker.Models.BmsLibraryInternal.CatalogBaseCandidateIndex BaseCandidateIndex { get; init; }
    internal int CatalogRevision { get; init; }
    internal int PlaylistRevision { get; init; }
    /// <summary>filter前の選択表/実folderの全entryを、最初のscore投影前に捕捉したlookupで構築して覆った基準位置です。</summary>
    internal int ScoreSnapshotVersion { get; init; }
    internal int ChartInfoIndexVersion { get; init; }

    internal int SourceCount { get; }

    internal int FolderCount { get; }

    internal PlaylistSourceBuildTimings Timings { get; }
}

/// <summary>
/// playlist source から view rows を作る stage の結果です。
/// </summary>
internal sealed class PlaylistViewApplyResult
{
    internal PlaylistViewApplyResult(
        IList finalRows,
        int sourceCount,
        string sortProfile,
        int keywordCount,
        int modeCount,
        long keywordStageMs,
        long modeStageMs,
        long sortStageMs,
        long viewMaterializeMs)
    {
        FinalRows = finalRows ?? throw new System.ArgumentNullException(nameof(finalRows));
        SourceCount = sourceCount;
        ViewCount = FinalRows.Count;
        SortProfile = sortProfile;
        KeywordCount = keywordCount;
        ModeCount = modeCount;
        KeywordStageMs = keywordStageMs;
        ModeStageMs = modeStageMs;
        SortStageMs = sortStageMs;
        ViewMaterializeMs = viewMaterializeMs;
    }

    internal IList FinalRows { get; }

    internal int SourceCount { get; }

    internal int ViewCount { get; }

    internal string SortProfile { get; }

    internal int KeywordCount { get; }

    internal int ModeCount { get; }

    internal long KeywordStageMs { get; }

    internal long ModeStageMs { get; }

    internal long SortStageMs { get; }

    internal long ViewMaterializeMs { get; }
}

/// <summary>
/// playlist detail view rows を main view へ反映した結果です。
/// </summary>
internal sealed class PlaylistMainViewApplyResult
{
    internal PlaylistMainViewApplyResult(long columnStageMs, long callbackStageMs)
    {
        ColumnStageMs = columnStageMs;
        CallbackStageMs = callbackStageMs;
    }

    internal long ColumnStageMs { get; }

    internal long CallbackStageMs { get; }
}

internal sealed class PlaylistDetailTerminalApplyResult
{
    internal PlaylistDetailTerminalApplyResult(
        bool applied,
        PlaylistViewApplyResult viewApply,
        PlaylistMainViewApplyResult mainViewApply,
        int previousSourceCount)
    {
        Applied = applied;
        ViewApply = viewApply;
        MainViewApply = mainViewApply;
        PreviousSourceCount = previousSourceCount;
    }

    internal bool Applied { get; }

    internal PlaylistViewApplyResult ViewApply { get; }

    internal PlaylistMainViewApplyResult MainViewApply { get; }

    internal int PreviousSourceCount { get; }
}

[Serializable]
internal sealed class PlaylistDetailTerminalPublishException : Exception
{
    internal PlaylistDetailTerminalPublishException()
    {
    }

    internal PlaylistDetailTerminalPublishException(string message)
        : base(message)
    {
    }

    internal PlaylistDetailTerminalPublishException(Exception innerException)
        : this(innerException, ownershipTransferred: true)
    {
    }

    internal PlaylistDetailTerminalPublishException(Exception innerException, bool ownershipTransferred)
        : base("Playlist detail terminal state was committed but disposal or publishing failed.", innerException)
    {
        OwnershipTransferred = ownershipTransferred;
    }

    internal PlaylistDetailTerminalPublishException(
        Exception innerException,
        bool ownershipTransferred,
        PlaylistDetailTerminalCommitResult terminalCommitResult)
        : this(innerException, ownershipTransferred)
    {
        TerminalCommitResult = terminalCommitResult;
    }

    internal PlaylistDetailTerminalPublishException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    [System.Obsolete(DiagnosticId = "SYSLIB0051")]
    private PlaylistDetailTerminalPublishException(SerializationInfo info, StreamingContext context)
        : base(info, context)
    {
        OwnershipTransferred = info.GetBoolean(nameof(OwnershipTransferred));
    }

    internal bool OwnershipTransferred { get; }

    internal PlaylistDetailTerminalCommitResult TerminalCommitResult { get; }

    [System.Obsolete(DiagnosticId = "SYSLIB0051")]
    public override void GetObjectData(SerializationInfo info, StreamingContext context)
    {
        base.GetObjectData(info, context);
        info.AddValue(nameof(OwnershipTransferred), OwnershipTransferred);
    }
}
