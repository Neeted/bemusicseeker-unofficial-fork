using System.Collections.Generic;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

/// <summary>
/// 通常成績とプレイログの取得元です。
/// </summary>
internal enum ActiveScoreSource
{
    /// <summary>読込み時に利用可能な取得元がない状態です。</summary>
    None,
    /// <summary>LR2の成績と履歴を使います。</summary>
    Lr2,
    /// <summary>beatorajaの成績と履歴を使います。</summary>
    Beatoraja
}

/// <summary>
/// Score table のロード結果を、空のテーブルとロード失敗を区別して表します。
/// </summary>
internal enum ScoreTableLoadStatus
{
    /// <summary>
    /// 利用可能な score source が設定されていません。
    /// </summary>
    NotConfigured,

    /// <summary>
    /// 選択された score source のロードが完了しました。
    /// </summary>
    Loaded,

    /// <summary>
    /// 選択された score source のロードに失敗しました。
    /// </summary>
    Failed
}

/// <summary>通常成績と取得済み全履歴を一組として渡します。双方の成否を独立に保持し、履歴だけの失敗を通常成績の失敗へ置き換えません。</summary>
internal sealed class ScoreTableLoadResult
{
    /// <summary>
    /// ロードできた LR2 score 行です。空であっても <see cref="Status"/> が <see cref="ScoreTableLoadStatus.Loaded"/> ならロード成功を表します。
    /// </summary>
    public List<BMSScore> Scores { get; } = [];

    /// <summary>通常成績と同じ取得操作で固定した全履歴。通常成績の成否から独立します。</summary>
    internal ScorePlayHistorySnapshot PlayHistorySnapshot { get; set; }

    /// <summary>
    /// ロードできた beatoraja score 行を SHA256 で引いた辞書です。
    /// </summary>
    public Dictionary<string, BMSScore> BeatorajaScoresBySha256 { get; } = new Dictionary<string, BMSScore>(System.StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// ロード処理が選択した score source です。失敗時も選択された source を保持します。
    /// </summary>
    public ActiveScoreSource ActiveScoreSource { get; set; }

    /// <summary>今回選択した読取りDBパスです。取得結果には失敗時も今回の対象パスを記録します。</summary>
    public string ScoreDbPath { get; set; } = string.Empty;

    /// <summary>
    /// score table のロード状態です。
    /// </summary>
    public ScoreTableLoadStatus Status { get; set; } = ScoreTableLoadStatus.NotConfigured;

    /// <summary>
    /// ロード失敗時の診断メッセージです。成功時と未設定時は空文字列です。
    /// </summary>
    public string FailureMessage { get; set; } = string.Empty;

    public int LR2Id { get; set; }

    public bool ReadOnly { get; set; }

    public long DbLockWaitMs { get; set; }

    public Lr2PlayHistorySchemaCheckResult Lr2PlayHistorySchemaCheckResult { get; set; }
}
