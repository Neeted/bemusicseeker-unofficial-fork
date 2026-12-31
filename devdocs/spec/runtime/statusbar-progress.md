# ステータスバーに表示する処理

## 目的と適用範囲

実際に表示する日本語の処理名を起点に、所属、ゲージの単位、終了と行固有の操作を示します。行の計算・要求の対応づけは[進捗仕様](progress.md)、処理の依存と受付は[起動仕様](startup.md)と各機能仕様を正本とします。

## 用語

[共通用語集](../glossary.md)を参照します。親行は操作全体、子行はその親に対応する実行中の処理、独立行は表示中の親が待つ要求に属さない処理です。以下の件数と対象名は例です。

## 仕様

### 表示例

必須処理の親は、操作可能になるまで「初期化」と表示します。必須処理・受付の解放・必須UIが完了すれば、追加処理を待たずに操作できます。

```text
[完了/予定] 初期化
  スコアの読込み・反映              （不定ゲージ）
  [120/300] 譜面情報の読込み
```

初期化の完了表示と追加処理の親行は併記できます。完了表示が消えても、追加親はその起動が受理した仕事の終端まで残ります。追加処理は最大3件を並行して実行します（[依存と並列数](startup.md#追加処理の並列実行と依存)）。譜面情報の補完は、同じ起動・全再初期化で受理された場合に限り追加親の下に `[120/300] 譜面情報の補完 C:\bms\song\chart.bms` のように件数とパスを示します。

```text
[終端済み/受理済み] 起動に伴う追加処理
  難易度表リストの取得              （不定ゲージ）
  プレイリスト索引の準備            （不定ゲージ）
  譜面一覧の索引・ソートキャッシュの準備 （不定ゲージ）
```

再読込みの子行になるのは、その操作が実際に待つ要求だけです。たとえば順位の更新はスコアの読込みと同時に表示しても、どの親にも属さず、追加親の分母にも入りません。

```text
[完了/予定] スコアの再読込み
  スコアの読込み・反映              （不定ゲージ）
順位の更新                          （不定ゲージ）
```

独立した導入、推定、URL取得、編集などは同時に表示できます。行の取消・再試行はその行が所有する処理へ届きます。

```text
推定先に配置中 1/3件 00:00:12  package → Song   [取消]
保留パッケージの導入先推定 2/4件 00:00:03  package.zip
プレイリストURLからの取得 1/2件                     表名         [取消]
選択プレイリストの再同期 1/3件処理済み             直近の処理終了：表名
```

### 行の更新と取消ボタン

通常の進捗行は差分を反映します。同じ実行の件数・対象・文言が更新されたときや、他の行が更新されたときも、同じ行のボタンと入力状態を保ちます。実行の交代や取消不可への変化では、以前のボタンの入力を打ち切ります。スクロールできる自動収集の子一覧は、取得元から受け取った一覧を反映します。

「取消」は共通の省スペース版ボタンと同じテンプレート・テーマ色・操作状態を使います。ステータスバーでは従来のボタンの最小幅と余白を使い、共通の最小高さを解除して従来の取消付き一行の高さを保ちます。

マウスで押しただけでは取消を要求しません。同じボタンの上で離すと一度だけ要求し、外で離したとき、処理が終わったとき、取消ができなくなったとき、別の実行に交代したときは、押下時の操作で取消を要求しません。画面への進捗反映が遅れた場合の対象照合は[取消の対象](progress.md#取消の対象)に従います。

### 親行

| 実表示名 | 条件 | ゲージ | 終了・状態 | 行の操作 |
| --- | --- | --- | --- | --- |
| 譜面を自動収集中 | プレイリスト詳細からの譜面収集 | 処理済み譜面数・対象譜面数 | 収集終端 | 収集全体を取消・[取得](../playlist/downloads.md) |
| 初期化 | 起動時の必須初期化 | 予定した必須段階の完了数 | 「初期化 完了」の余韻後に消す。失敗は「初期化 失敗」と明示理由を残す | なし |
| ファイル差分の再読込み | 差分再読込み | 予定した必須段階の完了数 | 操作名に「完了」「失敗」を添える | なし |
| スコアの再読込み | スコアだけの再読込み | 予定した必須段階の完了数 | 操作名に「完了」「失敗」を添える | なし |
| プレイリストの再読込み | 項目・参照と外部同期の再読込み | 予定した必須段階の完了数 | 操作名に「完了」「失敗」を添える | なし |
| 全再初期化 | DBとファイルから再構築 | 予定した必須段階の完了数 | 操作名に「完了」「失敗」を添える | なし |
| 起動に伴う追加処理 | 起動・全再初期化の後続登録から対象操作の実終端まで | 受理した論理仕事数と終端済み数の確定ゲージ。分母は追加受付で増え得る | 登録閉鎖・開始と対象仕事・事前準備の実終端で消す。開放中0件や一時100%では消さず、独立仕事で延命しない | なし |

初期化・再読込みの親は操作別の[予定](progress.md#操作ごとの予定)で段階を数え、ファイル数や所要時間の割合を示しません。追加親の所属・集約・失敗と破棄の計上は[追加処理の段階と終端](progress.md#追加処理の段階と終端)に従います。

### 実行中の処理行

「対応親」は[表示識別](progress.md#表示識別の捕捉)が予定・追跡要求と一致する親です。「起動の対応後続」は、起動・全再初期化が受理し、追加親の操作トークン・世代と一致する後続を指します。同じ要求の汎用通知と専用件数通知は同じ一行にまとめます。

| 実表示名 | 所属・独立条件 | ゲージと対象 | 終了 | 操作・正本 |
| --- | --- | --- | --- | --- |
| カタログDB読込み | 初期化・全再初期化の子 | 総数未確定で不定 | DB読込み完了 | なし・[起動](startup.md#目録とファイルの読込み) |
| 譜面・リソースの探索 | 初期化・ファイル差分・全再初期化の子。探索種別を併記 | 総数未確定で不定。結果件数から総数を推測しない | 探索完了 | なし・[起動](startup.md#目録とファイルの読込み) |
| 譜面ファイルの差分確認・解析 | 初期化・ファイル差分・全再初期化の子 | 今回の解析対象譜面数と処理済み数、対象パス | 差分反映成功 | なし・[譜面読込み](../library/chart-file-reading.md) |
| LR2カスタムフォルダの変更確認 | 差分処理の子 | 管理外の確認対象ファイル数と対象パス。DB変更行数とは別 | 差分反映成功。準備件数100%では消さない | なし・[LR2同期](../integration/lr2-song-db.md) |
| LR2のバックアップ | LR2連携の起動で実際に保存を始めたとき、初期化の子。省略・無効では表示しない | コピー・公開・旧世代の整理の間、不定 | 同じ行を最適化へ引き継ぐ。最適化しない場合と失敗はバックアップ処理の終端 | なし・[バックアップ](../integration/lr2-backup.md#段階の通知) |
| LR2データベースの最適化（領域の整理）／（索引の再構築） | 保存成功後の最適化の間、上と同じ行 | 不定。対象DBのファイル名 | バックアップ処理の終端。成功・失敗を問わず消し、失敗は起動後の警告で示す | なし・[バックアップ](../integration/lr2-backup.md#公開後のdb最適化と任意診断) |
| 画面準備 | 起動データ準備完了から操作可能まで、初期化の子 | 不定 | 操作可能に到達 | なし・[起動](startup.md) |
| スコアの読込み・反映 | 対応親の子。それ以外は独立 | 不定 | 捕捉した要求の終端 | なし・[起動](startup.md) |
| 順位の更新 | 常に独立。どの親の子にも、追加親の分母にもしない | 不定 | 捕捉した要求の終端。追加親の寿命に含めない | なし・[順位](../integration/lr2-ranking.md) |
| 譜面情報の読込み | 対応親の子。それ以外は独立 | 既知の読込み総数と適用件数。未確定で不定 | 対応要求の読込み完了 | なし・[譜面情報](../library/chart-info.md) |
| 譜面情報の補完 | 起動・全再初期化由来で追加親の操作トークン・世代と一致する要求は追加親の子。それ以外（差分再読込み、操作トークン0、追加親の非表示）は独立 | 対象譜面数と処理済み数、処理中の対象パス。総数が未確定の間は不定 | 同じ要求の補完の終端。件数が全件に達しても終端まで消さない | なし・[譜面情報](../library/chart-info.md) |
| プレイリスト項目の読込み | 対応親の子。それ以外は独立 | 不定 | 対応する読込み実行の終端 | なし・[起動](startup.md) |
| プレイリスト参照の反映 | 対応親の子。起動の対応後続は追加親 | 不定 | 対応要求の終端 | なし・[保存と出力](../playlist/storage-and-export.md) |
| 外部プレイリストの同期 | 対応親の子。起動の対応後続は追加親。それ以外は独立 | 対象表数と試行終了数を「件処理済み」で表示。直近の処理終了名、空名ならURI。0件では補足なし。専用通知前は不定 | 同じ要求の複合終端 | なし・[保存と出力](../playlist/storage-and-export.md) |
| 難易度表リストの取得 | 起動の対応後続は追加親 | 不定 | 要求終端 | なし・[起動](startup.md) |
| プレイリストURLの補完 | 起動の対応後続は追加親 | 不定 | 要求終端 | なし・[起動](startup.md) |
| フォルダ一覧の更新 | 起動の対応後続は追加親 | 不定 | 要求終端 | なし・[起動](startup.md) |
| メンテナンス情報の読込み | 起動・全再初期化の対応後続は追加親の子。それ以外は独立 | 不定 | 対応要求の終端 | なし・[保守](../library/warnings.md) |
| 導入可能譜面のメンテナンス情報更新 | 起動・全再初期化の対応後続は追加親の子。それ以外は独立 | 不定 | 対応要求の終端 | なし・[起動](startup.md) |
| LR2カスタムフォルダ出力の修復 | 必須の出力は初期化・再読込みの子。同じ受理操作が実終端を待つ | 修復の準備・出力作業と同期段階の合計、現在の表名。探索ファイル数とは別 | 専用件数行は自身の終端。汎用実行行は要求終端 | なし・[カスタムフォルダ](../playlist/lr2-custom-folders.md) |
| beatoraja BMTの出力 | 必須の出力は初期化・再読込みまたは変更操作の子。同じ受理操作が実終端を待つ | 投影段階は対象表数。出力段階は投影・出力作業の合計と現在の表名 | 同じ要求の専用・汎用終端 | なし・[BMT](../playlist/bmt-export.md) |
| プレイリスト索引の準備 | 起動の対応後続は追加親 | 不定 | 要求終端 | なし・[起動](startup.md) |
| 譜面一覧の索引・ソートキャッシュの準備 | 起動の対応後続は追加親 | 不定 | 要求終端 | なし・[起動](startup.md) |
| LR2楽曲DB同期の準備 | 起動の対応後続は追加親 | 不定 | 登録終端 | なし・[LR2同期](../integration/lr2-song-db.md) |
| LR2楽曲DBの同期 | 必須起動の対応する実行中は初期化親。終端後の警告・未完・失敗は独立 | 翻訳した実段階と段階内件数。楽曲の短いチャンク保存は同じ有限段階に含める。量不定の準備・再帰整理・一括保存・最終確認は不定。既知0件の件数段階は省略。全体保存位置は詳細の診断 | 正常終端で消す。未完・失敗は残す | 設定画面の手動同期・[LR2同期](../integration/lr2-song-db.md#同期状態と起動)、[段階と件数](progress.md#lr2楽曲db全体同期の段階) |

ハッシュは統合された譜面情報パイプラインで補完します。ハッシュ専用の子行と、親の予定にあたる[段階](progress.md#段階の意味)はありません。

譜面情報の補完は、実行開始前・終了後の件数通知だけでは行を作りません。表示世代の更新をまたぐ場合も、同じ要求の実行中は自分の件数を独立行で表示します。要求の照合と終端は[同じワーカーが複数の要求を処理する場合](progress.md#同じワーカーが複数の要求を処理する場合)に従います。

### 譜面を自動収集中の子行

親の直下に、現在の入手先の探索・転送・導入先推定・導入を、取得元と対象名とともに表示します。一つの転送を複数譜面が待つ場合も一行です。転送は受信量を MiB で示し、総量が既知なら総 MiB とバイト数に基づく確定ゲージ、不明なら不定ゲージを使います。進捗通知は収集側で間引き、終了した作業を一覧から外します。多数の作業は子行領域で縦にスクロールでき、親の取消と独立した処理の行はその外側に残ります。

### 独立した操作行

| 実表示名 | ゲージと対象 | 終了 | 行の操作・正本 |
| --- | --- | --- | --- |
| パッケージ・フォルダの導入、新規インストール中、推定先に配置中など | ドロップした一要求の工程に応じて、投入元、パッケージ、譜面の件数または不定のゲージに切り替える。対象、配置先と操作の経過時間を表示 | 反映と後片付けまで。正常終了時はゲージを消し、導入数と保留数を短時間表示 | 実行中の取消・[導入の進捗](../library/drop-install.md#導入の進捗) |
| 保留パッケージの導入先推定 | 手動推定の対象数と適用済み数、実評価の対象名、経過時間 | 開始済み全評価Taskと後片付けの終端 | なし・[導入先推定](../library/install-estimation.md#自動推定と並列処理) |
| インストールを準備中、推定先に配置中など | 保留からの手動一括導入。ドロップと同じ工程ごとの単位、対象、配置先と経過時間 | 反映と後片付けの終端 | なし・[導入の進捗](../library/drop-install.md#導入の進捗) |
| プレイリストURLからの取得 | 完了URL数・総URL数と対象 | 取得終端 | 取消・[取得](../playlist/downloads.md) |
| 選択プレイリストの再同期 | 対象表数と試行終了数を「件処理済み」で表示。直近の処理終了名、空名ならURI。0件では補足なし | 複合終端 | なし・[保存と出力](../playlist/storage-and-export.md) |
| 表URLの取込み | 入力URL数と参照・登録などの後続段階を含む複合進捗 | 複合終端 | なし・[保存と出力](../playlist/storage-and-export.md) |
| beatorajaの表URLの取込み | 入力URL数と参照・順序反映などを含む複合進捗 | 複合終端 | なし・[表URL](../playlist/table-url-import.md) |
| プレイリストのプロパティ更新 | 対象表数と現在の表名。出力段階ではその処理名 | 複合終端 | なし・[保存と出力](../playlist/storage-and-export.md) |
| プレイリストの外部プロパティ初期化 | 対象表数と現在の表名。出力段階ではその処理名。別要求元の同期と併存 | 複合終端 | なし・[保存と出力](../playlist/storage-and-export.md) |
| メンテナンス情報の再検査（全譜面の再スキャンと、右クリックの選択譜面の再スキャン。同じ行・同じ表示名の書式）と、選択譜面の文字コード操作（指定・修正済みマーク・文字コード再判定。同じ行で、表示名だけ文字コード操作用の書式） | 今回の対象譜面数（選択譜面では保留項目を含む）と対象パス | 処理終端 | 取消・[保守](../library/warnings.md) |
| フォルダ名の自動変更 | 「変更対象を確認中」（総数が決まるまでは不定、以後は確認した件数／確認対象のフォルダ数）、変更対象フォルダ数と対象パス、「ライブラリへ反映中」の不定進捗の順。段階ごとの条件は[自動改名の確認と進捗](../library/mutations.md#自動改名の確認と進捗) | 処理終端 | なし・[ライブラリ変更](../library/mutations.md) |
| 譜面ビューア登録用のコピー、譜面ビューアの登録状況を照会、譜面ビューアへ送信 | 右クリック・表示譜面の一括登録とも一操作一行で段階と処理済み件数／対象件数を表示 | 後片付けを含む処理の終端 | 中断・[譜面ビューア登録の進捗](progress.md#譜面ビューア登録の進捗と中断) |
| 譜面の削除 | 右クリックの「ファイル削除」の処理済み譜面数／対象譜面数と、処理中の譜面またはフォルダのパス。反映中は「ライブラリへ反映中」の不定進捗 | 物理処理と反映の終端。結果の報告より前 | 物理処理の間だけ取消・[削除の進捗と取消](../library/mutations.md#削除の進捗と取消) |
| 重複ファイルの整理 | 件数のない不定進捗。統合では統合元フォルダ、同一フォルダ内の重複削除では対象フォルダ | 背景の変更処理の終端。結果の報告より前 | なし・[重複譜面の確認と整理](../library/duplicate-files.md#実行中の進捗行) |

外部同期と選択プレイリストの再同期は、成功・失敗とも表単位の再取得・反映試行が終了したときに加算します。開始対象で補足名を更新せず、既存の対象選択による分母を使います。全表が処理済みでもLR2カスタムフォルダ・BMT等の複合処理の実終端まで行を維持し、親の予定した必須段階は変えません。逆順通知の採用は[件数と通知](progress.md#件数と通知)に従います。

プロパティ更新とサマリー一括編集は、出力段階では同じ操作行を「LR2カスタムフォルダの出力」、同期段階では「LR2カスタムフォルダ情報の同期」として更新します。件数は表の準備・出力作業と同期段階の合計であり、別の操作や探索ファイル数へ読み替えません。専用名を指定しない既存のプレイリスト同期通知は「プレイリストの同期」で表示します。

LR2の終端状態は「LR2楽曲DBの同期が必要です」「LR2楽曲DBの同期に失敗しました」「LR2楽曲DBの同期が未完了です」を独立した行に残します。正常完了した同期は状態行を消します。

表示対象の追加・削除・統合時は本表と生産・検証の対応を更新します。過去の完了を保存する台帳は持ちません。モーダル進捗、局所的な読込み表示、再生位置は対象外です。

## 実装とテストの対応

| 表示対象・リソースキー | 生産・表示 | 検証境界 |
| --- | --- | --- |
| 操作親 `Statusbar_progress_startup` / `reload_files` / `reload_scores` / `reload_tables` / `full_reinitialize`、状態書式 `operation_completed_format` / `operation_failed_format` | [`StartupProgressWorkflowOwner`](../../../BeMusicSeeker/ViewModels/Startup/StartupProgressWorkflowOwner.cs) | [`MainWindowViewModelStartupProgressTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/MainWindow/MainWindowViewModelStartupProgressTests.cs) / [`MainWindowViewModelStartupProgressTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/MainWindowViewModelStartupProgressTests.cs): 5操作名、固定分母、空・明示失敗理由、画面準備、件数と対象 |
| DB・探索・差分・画面 `Statusbar_progress_phase_library_db_load` / `file_enumeration` / `file_diff` / `lr2_folder_file_check` / `ui_prepare` | [`BMSLibrary`](../../../BeMusicSeeker/Models/Library/BMSLibrary.cs)からOwner | 同上と[`OperationProgressHubViewModelTests`](../../../tests/BeMusicSeeker.Core.Tests/MainWindow/OperationProgressHubViewModelTests.cs): 並行詳細、旧操作拒否。差分の保存境界は[進捗仕様](progress.md#lr2フォルダの確認と反映) |
| LR2バックアップ `Statusbar_progress_phase_lr2_backup_save` / `lr2_backup_vacuum` / `lr2_backup_reindex` | [`StartupLibraryConstructionOwner.PrepareBackupAsync`](../../../BeMusicSeeker/ViewModels/Startup/StartupLibraryConstructionOwner.cs) から [`StartupProgressWorkflowOwner`](../../../BeMusicSeeker/ViewModels/Startup/StartupProgressWorkflowOwner.cs) | [`MainWindowViewModelStartupProgressTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/MainWindow/MainWindowViewModelStartupProgressTests.cs) が段階と文言の対応、[`MainWindowViewModelStartupProgressTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/MainWindowViewModelStartupProgressTests.cs) が実起動の表示と消去を確認する。 |
| 読込み・補完・参照・保守・順位 `Statusbar_progress_phase_score_hydration` / `ranking_refresh` / `chart_info_load` / `chart_info` / `playlist_loading` / `playlist_ref` / `maintenance` / `installable_maintenance` | 既存機能所有者から[`StartupBackgroundTaskSchedulerOwner`](../../../BeMusicSeeker/ViewModels/Startup/StartupBackgroundTaskSchedulerOwner.cs)とHub。補完の件数は[`MainWindowViewModel`](../../../BeMusicSeeker/ViewModels/MainWindow/MainWindowViewModel.cs)が購読してHubへ渡し、Hubが最新値へ集約して一行へ統合する | [`ChartInfoInlineHydrationTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/ChartInfo/ChartInfoInlineHydrationTests.cs) / [`ChartInfoInlineHydrationTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/ChartInfo/ChartInfoInlineHydrationTests.cs)、[`BmsLibraryIrStartupTests`](../../../tests/BeMusicSeeker.Windows.Tests/Startup/BmsLibraryIrStartupTests.cs)、[`PlaylistWorkspaceDetailRefreshTests`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistWorkspaceDetailRefreshTests.cs)、[`StartupBackgroundTaskSchedulerOwnerTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Startup/StartupBackgroundTaskSchedulerOwnerTests.cs): 受付・実行・要求捕捉と終端。[`StartupBackgroundTaskSchedulerOwnerTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Startup/StartupBackgroundTaskSchedulerOwnerTests.cs): プレイリストURL補完の受付時の世代捕捉。Owner/Hubで親一致と数値衝突を分担。[`OperationProgressHubViewModelTests`](../../../tests/BeMusicSeeker.Core.Tests/MainWindow/OperationProgressHubViewModelTests.cs) の `ChartInfoBackfillRows_*` / `ChartInfoBackfillProgress_*` は補完行の件数と対象、追加親の子と独立行の所属、汎用・件数通知の一行統合と終端、別要求・別世代の区別、世代更新後の存続、最新値の集約を確認する。[`MainWindowViewModelStartupProgressTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/MainWindowViewModelStartupProgressTests.cs) の `StartupChartInfoBackfill_*` は実起動の購読接続で、全再解析中の件数・対象が追加親の子の一行に届くことと、スキップした補完で行が残らないことを確認する |
| 起動の追加親 `Statusbar_progress_startup_additional` と後続子 `Statusbar_progress_task_*`、LR2 `Statusbar_progress_phase_lr2_song_db_sync` | [`StartupBackgroundTaskSchedulerOwner`](../../../BeMusicSeeker/ViewModels/Startup/StartupBackgroundTaskSchedulerOwner.cs)・[`StartupPostInitializationWarmupOwner`](../../../BeMusicSeeker/ViewModels/Startup/StartupPostInitializationWarmupOwner.cs)から[`OperationProgressHubViewModel`](../../../BeMusicSeeker/ViewModels/MainWindow/OperationProgressHubViewModel.cs)へ段階を投影 | [`MainWindowViewModelStartupProgressTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/MainWindow/MainWindowViewModelStartupProgressTests.cs) / [`MainWindowViewModelStartupProgressTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/MainWindowViewModelStartupProgressTests.cs)とHubで実起動の所属・必須完了後の存続・段階数・独立仕事による非延命・専用通知統合を分担。[`MainWindowProgressStatusBarWpfTests.StartupPostInitialization_ActualWorkReflectsThroughCompiledStatusBarBinding`](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/MainWindowProgressStatusBarWpfTests.cs)で実ProgressBarの値・最大値・確定表示、ラベル、20pxインデント、実終端後の親消去を確認 |
| 外部同期・取込み・編集・出力 `Statusbar_progress_task_external_playlist_sync` / `playlist_manual_reload` / `custom_folder_repair` / `bmt_output` / `playlist_property_update` / `playlist_external_property_initialization`、`Playlist_*progress*` / `Beatoraja_*progress*` / `Custom_folder_output_progress*` / `Custom_folder_db_sync_progress_single_label` | [`PlaylistWorkspaceViewModel.SyncProgress`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.SyncProgress.cs)、[`BMSPlaylist`](../../../BeMusicSeeker/Models/Playlist/BMSPlaylist.cs)、[`PlaylistBmtOutputOwner`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Playlist/PlaylistBmtOutputOwner.cs) | プレイリストの既存の実操作テストとHub: 生産、終端、同じ要求だけの統合、別要求非抑止・旧終端隔離。[`MainWindowPlaylistWorkspaceWpfTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/MainWindowPlaylistWorkspaceWpfTests.cs)はHTTP経由の外部同期と実接続 |
| 自動・選択再同期の `Playlist_reload_processed_label_format` / `Playlist_reload_last_processed_label_format` | [`PlaylistExternalSyncOwner.ReloadPlaylistTargetsAsync`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Playlist/PlaylistExternalSyncOwner.cs)からWorkspace・Hub | [`BmsPlaylistExternalReloadTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Playlist/BmsPlaylistExternalReloadTests.cs) / [`BmsPlaylistExternalReloadTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/BmsPlaylistExternalReloadTests.cs)で初期空名、実HTTP保持中の成功・失敗2/3と解放後3/3、実BMT中のN/N・Taskと行の存続を確認。Hubの `PlaylistReloadPresentation_KeepsProcessedSnapshotAcrossReversedNotifications` は自動・手動の即時／予約配送で件数と終了対象の一体採用、同数更新・URI代替・次要求0件・対象外の従来表示を担当。実WPFの `ReloadTables_ActualMainWindowPublishesCompletedSummariesWhileAnotherHttpBodyIsPending` は2/3のTextBlock・ProgressBarのBindingを担当 |
| 導入・推定・URL・再検査・自動変更 `Drop_install_queue_label_format` / `Install_estimation_label_format` / `Playlist_url_download_progress_label_format` / `Playlist_external_package_lookup_progress_label_format` / `Maintenance_rescan_progress_label_format` / `Statusbar_progress_task_folder_rename` / `Statusbar_progress_folder_rename_checking` / `Statusbar_progress_folder_rename_checking_format` / `Statusbar_progress_folder_rename_applying` | 各管理主体からHub | Hubの既存件数・取消・並行ケース（自動変更の段階別の文言とゲージは `OperationProgressHubViewModelTests.FolderAutoRenamePresentation_NormalizesProgressAndClearsOnCompletion`）と[`MainWindowProgressStatusBarWpfTests`](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/MainWindowProgressStatusBarWpfTests.cs): 実Binding、伸縮、複数行、行固有操作 |
| 通常行の差分反映、取消ボタンの実体・テーマ・高さ | [`ProgressRowsItemsControl`](../../../BeMusicSeeker/Views/MainWindow/ProgressRowsItemsControl.cs)、[`MainWindow.xaml`](../../../BeMusicSeeker/Views/MainWindow/MainWindow.xaml) | `MainWindowProgressStatusBarWpfTests` の `ProgressCancelButton_FollowsCanonicalThemeAndKeepsLegacyOneRowHeight` と `ProgressCancelButton_KeepsSameExecutionAndRetiresUnavailableOrReplacedRows` で、実効色と取消付き一行の高さ、更新時の実体の維持、終了・不可・直接交代で退役したボタンの操作、現在の実行への配線を確認する。マウスの押下から解放までのWPFの入力は実機確認で扱う。 |
| 譜面ビューア登録 `Statusbar_progress_score_viewer_registration_{copy,query,upload}_format` | [`ScoreViewerRegistrationWorkflowOwner`](../../../BeMusicSeeker/ViewModels/ChartOperations/ScoreViewerRegistrationWorkflowOwner.cs) から [`OperationProgressHubViewModel`](../../../BeMusicSeeker/ViewModels/MainWindow/OperationProgressHubViewModel.cs)、[`MainWindowProgressStatusBarTerminals`](../../../BeMusicSeeker/Views/MainWindow/MainWindowProgressStatusBarTerminals.cs) | [`MainWindowProgressStatusBarWpfTests.ScoreViewerRegistrationFromContextMenu_RendersStagesAndCancelsAfterNavigation`](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/MainWindowProgressStatusBarWpfTests.cs) が実右クリックから段階と件数が表示されること、画面移動後に同じ行から中断して開始済み送信だけが終端することを確認する。 |
| 譜面の削除 `Statusbar_progress_chart_deletion_{format,applying}` | [`ChartDeletionProgressOwner`](../../../BeMusicSeeker/ViewModels/ChartOperations/ChartDeletionProgressOwner.cs) から [`OperationProgressHubViewModel`](../../../BeMusicSeeker/ViewModels/MainWindow/OperationProgressHubViewModel.cs)、[`MainWindowProgressStatusBarTerminals`](../../../BeMusicSeeker/Views/MainWindow/MainWindowProgressStatusBarTerminals.cs) | [`OperationProgressHubViewModelTests.ChartDeletionProgress_KeepsOnePendingPostAndFollowsCancellationAndApplying`](../../../tests/BeMusicSeeker.Core.Tests/MainWindow/OperationProgressHubViewModelTests.cs) が通知の集約、取消受付後と反映中に取消がないこと、終端後に復活しないことを確認する。[`MainWindowProgressStatusBarWpfTests.ChartDeletionFromContextMenu_RendersCountAndCancelsRemaining`](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/MainWindowProgressStatusBarWpfTests.cs) が、実右クリックからの件数の表示、行の取消、残りの譜面の保持、行の消去を確認する。 |
| 重複ファイルの整理 `Statusbar_progress_task_duplicate_maintenance` | [`DuplicateMaintenanceWorkflowOwner`](../../../BeMusicSeeker/ViewModels/Maintenance/DuplicateMaintenanceWorkflowOwner.cs) の `ProgressChanged` からHub | 開始・終了の時機と通知しない経路は[重複譜面の対応表](../library/duplicate-files.md#実装とテストの対応)。[`OperationProgressHubViewModelTests.DuplicateMaintenancePresentation_ShowsSingleIndeterminateRowWithTargetUntilEnd`](../../../tests/BeMusicSeeker.Core.Tests/MainWindow/OperationProgressHubViewModelTests.cs): 一行、現在語の行名、対象フォルダ、不定進捗、行の操作と親なし、終端での消去と変更通知、二重接続の拒否 |
| 表示言語の変更 | [`OperationProgressHubViewModel`](../../../BeMusicSeeker/ViewModels/MainWindow/OperationProgressHubViewModel.cs)、[進捗の言語追従](progress.md#言語変更への追従) | 上記の全リソースキーは、保持した事実から読取りのたびに現在語で作る。[`OperationProgressHubLanguageTests`](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/OperationProgressHubLanguageTests.cs) が全行の追従を、[`MainWindowProgressStatusBarWpfTests`](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/MainWindowProgressStatusBarWpfTests.cs) が実status barの追従を確認する。 |
| 全キーと六言語の整合 | `Resources.resx` / `Resources.cs` / `lang/` | [`LocalizationResourceParityTests`](../../../tests/BeMusicSeeker.Core.Tests/Localization/LocalizationResourceParityTests.cs)の共通検査。個別文言固定テストは増やさない |

リソース名を省略した同じ行の後続項目は、先頭の `Statusbar_progress_phase_` / `Statusbar_progress_task_` / `Statusbar_progress_` 接頭辞を共用します。

## 関連資料

[進捗](progress.md)、[起動](startup.md)、[ログ](../core/logging.md)、[画面の表示境界](../ui/dialogs.md)。
