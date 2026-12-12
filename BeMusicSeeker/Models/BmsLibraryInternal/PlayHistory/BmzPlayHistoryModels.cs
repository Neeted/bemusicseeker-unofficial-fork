#nullable enable

using System.Collections.Generic;
using BeMusicSeeker.Models.LR2;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

/// <summary>BMZの単曲プレイの実結果と、そのプレイで確認できたベスト更新を保持します。</summary>
/// <param name="HistoryId">同じ秒のプレイを区別する履歴ID。</param>
/// <param name="PlayedAt">プレイ日時のUnix秒。</param>
/// <param name="Sha256">未所持でも照合・検索に使える譜面SHA-256。</param>
/// <param name="PlayClear">このプレイのクリアランプ。</param>
/// <param name="PlayExscore">このプレイのEXスコア。</param>
/// <param name="PlayBp">このプレイの保存済みBP。</param>
/// <param name="PlayCombo">このプレイの最大コンボ。</param>
/// <param name="Perfect">PGREATのFASTとSLOWの合計。</param>
/// <param name="Great">GREATのFASTとSLOWの合計。</param>
/// <param name="Good">GOODのFASTとSLOWの合計。</param>
/// <param name="Bad">BADのFASTとSLOWの合計。</param>
/// <param name="Poor">空POORを除くPOORのFASTとSLOWの合計。</param>
/// <param name="EmptyPoor">空POORのFASTとSLOWの合計。</param>
/// <param name="PlaytimeSeconds">推定演奏秒数。根拠を得られなければnull。</param>
/// <param name="Option">このプレイで保存されたプレイ条件の表示。</param>
/// <param name="ScoredNotes">このプレイのEX率計算に使う採点ノーツ数。取得できなければnull。</param>
/// <param name="OldClear">直前のベストランプ。記録がなければnull。</param>
/// <param name="NewClear">更新後のベストランプ。更新がなければnull。</param>
/// <param name="OldExscore">直前のベストEXスコア。記録がなければnull。</param>
/// <param name="NewExscore">更新後のベストEXスコア。更新がなければnull。</param>
/// <param name="OldBp">直前の最小BP。記録がなければnull。</param>
/// <param name="NewBp">更新後の最小BP。更新がなければnull。</param>
/// <param name="OldCombo">直前のベストコンボ。記録がなければnull。</param>
/// <param name="NewCombo">更新後のベストコンボ。更新がなければnull。</param>
internal sealed record BmzPlayHistoryRecord(
    long HistoryId,
    long PlayedAt,
    string Sha256,
    ClearType PlayClear,
    int PlayExscore,
    int PlayBp,
    int PlayCombo,
    int Perfect,
    int Great,
    int Good,
    int Bad,
    int Poor,
    int EmptyPoor,
    int? PlaytimeSeconds,
    string Option,
    int? ScoredNotes,
    ClearType? OldClear,
    ClearType? NewClear,
    int? OldExscore,
    int? NewExscore,
    int? OldBp,
    int? NewBp,
    int? OldCombo,
    int? NewCombo);

/// <summary>一回の読取りで捕捉した履歴一覧と、独立して取得できる統計・過去日観測を公開します。</summary>
/// <param name="SourceProfile">スコアDBを識別する履歴取得元。</param>
/// <param name="Rows">単曲の履歴一覧。正常な空と読取り失敗はスキーマ状態で区別します。</param>
/// <param name="Diagnostics">必須と補助の読取りで発生した診断。</param>
/// <param name="SchemaStatus">単曲履歴が読み取れた場合はInstalled、読み取れない場合はUnreadable。</param>
/// <param name="Statistics">プロファイル全体の集計材料。取得できなければnull。</param>
/// <param name="LampObservations">過去日ランプとEXの観測。正常な0件は空、取得できなければnull。</param>
internal sealed record BmzPlayHistoryReadResult(
    PlayHistorySourceProfile SourceProfile,
    IReadOnlyList<BmzPlayHistoryRecord> Rows,
    IReadOnlyList<PlayHistoryDiagnostic> Diagnostics,
    Lr2PlayHistorySchemaStatus SchemaStatus,
    BmzPlayHistoryStatistics? Statistics,
    IReadOnlyList<BmzLampObservation>? LampObservations);
