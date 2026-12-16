# LR2プレイ履歴スキーマ

## 目的と適用範囲

LR2のプレイヤー別スコアDBに追加する表・索引・トリガーと、明示的な導入・修復・削除を定めます。楽曲一覧の `song.db` ではなく、連携プロファイルが指すスコアDBが対象です。

## 用語

[共通用語集](../glossary.md)に従います。

## 仕様

### 互換性と所有範囲

導入する表・索引・トリガーと導入・修復のSQLは、[SQLiteの互換範囲](../core/data-and-indexes.md#sqliteの互換範囲)に従います。既存の `score` と `player` の必要列・型を検査し、本アプリが管理する名前のオブジェクトだけを操作します。

起動・スコア読込み・履歴表示では検査と読取りだけを行い、DDLや自動修復は行いません。設定画面で対象DBを確認して明示的に導入・修復します。

### 表と索引

| オブジェクト | 役割 |
| --- | --- |
| `bms_lr2_play_history` | プレイごとにハッシュ、日時（Unix秒）、確定状態、書込み種別、旧新のスコアとプレイヤー集計値を記録する。 |
| `bms_lr2_last_play` | ハッシュ別の最終プレイ時刻。最終プレイ順の参照元。 |
| `bms_lr2_play_pending` | 履歴ID・ハッシュ・作成時刻を持つ一行で、スコア書込みと直後のプレイヤー集計を結ぶ。 |
| `idx_bms_lr2_play_history_hash_time` | `(hash, played_at DESC, history_id DESC)`。 |
| `idx_bms_lr2_play_history_time` | `(played_at DESC, history_id DESC)`。 |

スコアは譜面ごとの旧新値（EXスコアは `perfect*2+great`）、プレイヤー集計はプレイ回数・演奏時間・判定総数と各判定数・最大コンボの旧新値と対応する差分を保存します。列ごとの型・制約は[永続契約](#アプリ所有表の永続契約)に従います。

### アプリ所有表の永続契約

次の列構成を永続データの契約とします。制約欄はDDL上の制約を示し、`PRIMARY KEY` とだけ記す列には明示的な `NOT NULL` を追加しません。

| 表 | 列 | SQLite型 | 制約・既定値 |
| --- | --- | --- | --- |
| `bms_lr2_last_play` | `hash` | `TEXT` | `PRIMARY KEY` |
|  | `last_play_at` | `INTEGER` | `NOT NULL` |
| `bms_lr2_play_pending` | `id` | `INTEGER` | `PRIMARY KEY CHECK (id = 1)` |
|  | `history_id` | `INTEGER` | `NOT NULL` |
|  | `hash` | `TEXT` | `NOT NULL` |
|  | `created_at` | `INTEGER` | `NOT NULL` |
| `bms_lr2_play_history` | `history_id` | `INTEGER` | `PRIMARY KEY AUTOINCREMENT` |
|  | `hash` | `TEXT` | `NOT NULL` |
|  | `played_at` | `INTEGER` | `NOT NULL` |
|  | `finalized` | `INTEGER` | `NOT NULL DEFAULT 0` |
|  | `score_write_type` | `TEXT` | `NOT NULL` |
|  | `old_playcount` | `INTEGER` | NULL可 |
|  | `new_playcount`, `playcount_delta` | `INTEGER` | `NOT NULL` |
|  | `old_clearcount`, `new_clearcount`, `clearcount_delta`, `old_failcount`, `new_failcount`, `failcount_delta` | `INTEGER` | NULL可 |
|  | `old_clear`, `new_clear`, `old_clear_db`, `new_clear_db`, `old_clear_sd`, `new_clear_sd`, `old_clear_ex`, `new_clear_ex` | `INTEGER` | NULL可 |
|  | `old_minbp`, `new_minbp`, `old_exscore`, `new_exscore`, `old_maxcombo`, `new_maxcombo`, `old_totalnotes`, `new_totalnotes` | `INTEGER` | NULL可 |
|  | `old_complete`, `new_complete`, `old_op_best`, `new_op_best`, `old_op_history`, `new_op_history`, `old_rseed`, `new_rseed` | `INTEGER` | NULL可 |
|  | `old_scorehash`, `new_scorehash` | `TEXT` | NULL可 |
|  | `old_player_playcount`, `new_player_playcount`, `player_playcount_delta`, `old_playtime_total`, `new_playtime_total`, `playtime_delta` | `INTEGER` | NULL可 |
|  | `old_judge_total`, `new_judge_total`, `judge_delta`, `old_player_perfect`, `new_player_perfect`, `perfect_delta` | `INTEGER` | NULL可 |
|  | `old_player_great`, `new_player_great`, `great_delta`, `old_player_good`, `new_player_good`, `good_delta` | `INTEGER` | NULL可 |
|  | `old_player_bad`, `new_player_bad`, `bad_delta`, `old_player_poor`, `new_player_poor`, `poor_delta`, `old_player_maxcombo`, `new_player_maxcombo` | `INTEGER` | NULL可 |

`score_write_type` は `score` 行の追加を `insert`、既存行の更新を `update` として記録します。`old_judge_total` / `new_judge_total` は `perfect + great + good + bad + poor` の累計で、`judge_delta` はその差分です。

初回は上記3表を空で作り、既存の `score` から日時・履歴を補いません。`score` 行を削除しても観測済みの履歴と最終プレイ時刻は保持します。履歴を消すのは利用者が表を含む明示削除を選んだ場合だけです。

`op_best` は最高EXスコア更新時のオプション、`rseed` も最高スコア更新時の値です。`op_history` は一定以上のクリアで達成したオプションビットの累積値です。履歴表示では旧新の差を使い、変化のない値をそのプレイの実績として扱いません。

### スコア書込み時の記録

| トリガー | 履歴を追加する条件 |
| --- | --- |
| `bms_lr2_score_history_after_insert` | `score` 追加時に `NEW.playcount>0`。旧スコア値はNULL。 |
| `bms_lr2_score_history_after_update_playcount` | `UPDATE OF playcount` で回数が増えたときだけ旧新値と差分を記録。ベスト値の編集だけでは記録しない。 |

時刻は `CAST(strftime('%s','now') AS INTEGER)` です。追加した履歴を未確定のまま保留一行へ接続し、同じ時刻でハッシュ別最終プレイを `INSERT OR REPLACE` します。次のスコア記録は保留一行を置き換えますが、既存の未確定履歴は消しません。

### プレイヤー集計による確定

`bms_lr2_player_history_after_update` は集計列更新でプレイ回数が増え、保留行の作成時刻が現在から10秒以内の条件を満たすと、その履歴へ旧新集計と差分を記録して `finalized=1` にします。その後、保留行を消します。

`bms_lr2_player_history_cleanup_stale_pending` は同じ回数増加で保留が10秒より古い場合に保留だけを消し、古い履歴を確定しません。トリガー間の順序と時間窓に基づく関連付けであり、任意の外部書込み順から全プレイの詳細を復元する保証ではありません。

### 検査結果と変更操作

設定の導入・修復・撤去は、確定したLR2ルートと詳細XMLのプレイヤーから対象DBを解決します。未確定のXMLのプレイヤーは使いません。対象を変える環境候補の破棄案内を既存の導入確認・撤去範囲選択へ統合し、取消・検証不成立・受付拒否では、元の候補と両環境のDBを保持します。既存のLとPの受付と最終の対象検査を通った後に関係する候補だけを戻し、キャッシュの失効と必要なスコアの再読込みまで同じ処理で待ちます。[設定の補助操作](../runtime/settings.md#補助操作の対象受付閉鎖)に従います。

| 状態 | 条件と操作 |
| --- | --- |
| `Installed` | 必要表・列・索引・トリガーが揃う。導入処理は変更しない。 |
| `NotInstalled` | 管理対象がまだない。明示導入できる。 |
| `Repairable` | 表と列が互換で、索引・トリガーに不足または不一致がある。明示修復できる。 |
| `ManualRepairRequired` | 基本表・列の不備、互換でない列、一部だけ残る管理表、予約名の型衝突等。自動修復しない。 |
| `Unreadable` | DBの場所・読込み・検査・変更の失敗。原因を示す。 |
| `SkippedProfile` | LR2連携でない。検査・変更対象にしない。 |

`InstallOrRepair` は未導入・修復可能の場合だけ書きます。削除はトリガーだけを外して記録停止・履歴保持とする方式、表と索引も外す方式を選べます。名前だけで異なる型のオブジェクトを消しません。必要な変更はトランザクションで行い、操作後に再検査します。

設定画面は得られた状態を表示し、開くたびに再検査しません。明示操作前後と通常のスコア・履歴読込みで状態を更新します。成功後、稼働中のプロファイルでは通常成績と全履歴を一組として再取得し、その終端まで同じ処理で待ちます。稼働中のプロファイルがなければ再取得しません。再取得の失敗も今回の取得組として保持し、期間操作では読み直さず、次の許可取得で更新します。成績の取得状態と表示は[保存成績の再読込み](../library/chart-model.md#保存成績の再読込みと旧結果)に従います。

### 検査結果の表示言語

状態・対象DB・理由・診断を保持し、未表示の詳細も含め現在の言語で整形します。言語変更は表示通知のみで、DBの再読込み・導入・修復・撤去は行いません。同じ対象の再表示では結果・対象パス・操作可否を保ちます。

## 実装とテストの対応

| 仕様項目・主な条件 | 実装箇所 | テスト箇所・確認内容 |
| --- | --- | --- |
| 検査理由から現在語表示への接続 | `Lr2PlayHistorySchemaService`、`Lr2PlayHistorySchemaStatusSnapshot`、`Lr2PlayHistorySchemaStatusPresentation`、設定の言語購読 | `Lr2PlayHistorySchemaServiceTests` が実DB由来の理由、Core/Windows `Lr2PlayHistorySchemaUiTests` が受渡しと可否、`SettingsWindowPresentationTests.Lr2SchemaBanners_ActualPagesRevertSeverityAndAutomationStatusAfterRepairBecomesUnavailable` が現在語の実Binding・詳細・同対象再表示を確認する。 |
| 列・索引・トリガー・衝突・明示操作 | [`Lr2PlayHistorySchemaService`](../../../BeMusicSeeker/Models/BmsLibraryInternal/PlayHistory/Lr2PlayHistorySchemaService.cs) | [`Lr2PlayHistorySchemaServiceTests`](../../../tests/BeMusicSeeker.Core.Tests/PlayHistory/Lr2PlayHistorySchemaServiceTests.cs) |
| SQLiteの互換範囲 | [`Lr2PlayHistorySchemaService`](../../../BeMusicSeeker/Models/BmsLibraryInternal/PlayHistory/Lr2PlayHistorySchemaService.cs) | `Lr2PlayHistorySchemaServiceTests.InstallOrRepair_LeavesOnlySqlite367CompatibleDefinitions` が、導入後に読取り専用で開いた `score.db` の全定義を [`Sqlite367SchemaCompatibility`](../../../tests/BeMusicSeeker.TestSupport/Components/Sqlite367SchemaCompatibility.cs) で検査し、互換範囲に収まることを確認する。 |
| 設定からの対象選択・確認・受付 | 設定の補助操作 | `Lr2PlayHistorySchemaUiTests.SettingDialogViewModel_InstallUsesConfirmedPlayerAndPreservesCandidatesUntilAccepted` と既存の導入拒否・撤去の系列が、別XMLのプレイヤーDBを変更しないこと、候補の保持、キャッシュ失効、再読込みを確認する。導入・撤去の実ボタンの接続と閉じる操作の抑止は、`SettingsWindowPresentationTests` の導入・撤去の代表が分担する。 |
| 状態表示・導入と削除の受付 | [`Lr2PlayHistorySchemaService`](../../../BeMusicSeeker/Models/BmsLibraryInternal/PlayHistory/Lr2PlayHistorySchemaService.cs) | [`Lr2PlayHistorySchemaUiTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/PlayHistory/Lr2PlayHistorySchemaUiTests.cs)、[`Lr2PlayHistorySchemaUiTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/PlayHistory/Lr2PlayHistorySchemaUiTests.cs) |
| 記録された値と読取り条件 | [`Lr2PlayHistoryReader`](../../../BeMusicSeeker/Models/BmsLibraryInternal/PlayHistory/Lr2PlayHistoryReader.cs) | [`PlayHistoryReadModelTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/PlayHistory/PlayHistoryReadModelTests.cs)、[`PlayHistoryReadModelTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/PlayHistory/PlayHistoryReadModelTests.cs) |

## 関連資料

[履歴表示](play-history.md)、[LR2カスタムフォルダ](lr2-custom-folders.md)を参照します。
