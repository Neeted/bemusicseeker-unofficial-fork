# ダイアログの表示境界

## 目的と適用範囲

通知、確認、ファイル選択、進捗、子ウィンドウ、重ね合わせ表示を、共通の表示窓口へ接続する境界を定めます。各要求について、親ウィンドウ、UIスレッド、完了と失敗の表し方を明示し、機能側が直接表示や隠れた代替経路を持たないようにします。

選択画面の対象・既定名・拡張子は[ファイルとフォルダの選択](file-dialogs.md)、表示部品の外観は[外観](appearance.md)に従います。

## 用語

共通語は[用語集](../glossary.md)を参照します。

| 用語 | 意味 |
| --- | --- |
| 親ウィンドウ | WPFの `Owner`。モーダル表示の所有元。 |
| 表示窓口 | `IUiDialogService` と、その実装 `UiDialogCoordinator`。 |
| 緊急表示 | 通常の表示基盤を使えない場合に `App` だけが使う `EmergencyDialog`。 |
| 所有する入口 | 確認や通知を伴う操作を受け付け、その結果と失敗の案内に責任を持つ画面側の入口。 |

## 仕様

### 共通の表示経路

機能側は、通知・確認・選択・進捗・子ウィンドウの意図を型付きの要求として表示窓口へ渡します。文字列のメッセージキーから処理内容を選ぶ経路は設けません。

| 呼出元 | 経路 |
| --- | --- |
| `MainWindowViewModel` の通常の通知・確認 | 表示窓口。画面固有の非通知操作は、型付きのイベントで `MainWindow` へ渡す。 |
| `MainWindow` の進捗 | `RunWithProgressAsync` |
| `MainWindow` のファイル・フォルダ選択 | 表示窓口の選択要求 |
| モーダルの子ウィンドウ | `ShowWindowAsync` |
| 重ね合わせ表示 | `ShowOverlayDialog` / `HideOverlayDialog`。初期言語の画面から設定画面への遷移も、この経路で明示的に扱う。 |

#### 表示窓口の振分け

本番では `App` が共通の窓口を一つ用意します。`ApplicationComposition` の `dialogService` は必須で、nullなら `ArgumentNullException` です。専用の指定があればその経路だけを差し替え、省略時は共通の窓口を使います。

| 窓口 | 対象 |
| --- | --- |
| 共通（`DialogService`） | 再生、音声変換、導入先、保守、選択譜面などの担当。更新案内と内部通知、更新失敗、[GitHubのスター依頼](github-star-prompt.md)とブラウザ起動失敗、`CustomTableView` の通知、昇格・ドロップの警告、外部操作の失敗、列初期化の確認、プレイ履歴の取得失敗 |
| プレイリスト（`PlaylistWorkspaceDialogService`） | プロパティ・外部同期の確認、一括編集、取込み、ランプビューア、beatorajaの確認・通知・要約、プレイリストの操作通知。ライブラリ・導入・保守・右クリックなどメイン画面の操作失敗（`NotifyMainWindowOperationFailureAsync`）もここへ届ける |
| 設定（`SettingsDialogService`） | 設定画面とリリースノート。初期化中の適用拒否、プレイ履歴の表示プリセット編集の検証エラーにも同じ窓口を渡す |
| ファイル・DB変更（`FileDbMutationDialogs`） | 保留パッケージの変更の終端、フォルダ自動リネーム |
| 再起動失敗・ライブラリ | 各専用の指定を優先。ライブラリ操作は[確認と通知](#ライブラリ操作の確認と通知)に従う |

`MainWindow` は `MainWindowViewModel` から窓口を取得します。他の画面やViewModelも独自の既定窓口を作りません。生成元は `App` と `ApplicationScenarioDialogs` に限ります（`UiDialogCoordinator` 自身のコンストラクターの連鎖を除く）。窓口を省略できる担当は省略時に通知しません。XAMLから作る `CustomTableView` は生成後に共通窓口を受け取り、未設定での通知は失敗として診断に残します。

| 操作 | 表示の完了と失敗 |
| --- | --- |
| ドロップの警告・外部操作の失敗 | 窓口の完了を非同期に待つ。表示の失敗は診断だけに残し、操作結果を変えずイベント処理から例外を出さない。プレイ履歴の検証エラーも同じ失敗扱い |
| 列の初期化 | 確認を非同期に待ち、明示的なOKだけで実行する。表示失敗は承認にも取消にもせず、所有する入口が一度だけ案内する |
| 昇格の警告 | ハンドラーは直ちに戻り、表示完了または失敗を要求元へ一度だけ返す |
| 設定の適用拒否 | 表示できなければ例外として呼出元に伝える |

シナリオ実行の共通窓口は[`ApplicationScenarioDialogs`](../../../BeMusicSeeker/Runtime/ApplicationScenarioDialogs.cs)です。宣言した入力だけを照合して応答し、未宣言の通知は内部の窓口に委ねます。ただし手動導入の失敗報告の入力を宣言中は、それ以外の通知を失敗にします。UIスレッド以外からの通知も照合せず失敗にします。

#### ライブラリ操作の確認と通知

モデルは `IBmsLibraryDialogService` を使い、表示の実装や既定窓口を持ちません。構成が渡す [`BmsLibraryDialogService`](../../../BeMusicSeeker/Views/Dialogs/BmsLibraryDialogService.cs) が表示を委譲します。モデルの排他権を保持したまま画面の応答を待ちません。[変更結果の表示](../library/mutations.md)も参照します。

| 契機 | 確認・通知 |
| --- | --- |
| 閏年の確認 | 受付前に限り同期の `Confirm` を使う |
| ライブラリ変更の確認 | 所有する入口で確認して判断を渡す。判断がなければモデルで確認せず要求を失敗にする |
| 背景の走査警告・起動後の保守の読込み失敗、自ら受付を持つ入口の受付外の警告・スコア取得失敗 | OKだけの通知を `Post` で依頼する。UIスレッドからでも同期表示せず、表示開始を予約して戻る |
| 起動・再初期化の受付を借りたスコア取得失敗 | 結果に含め、受付解放後にViewModelが表示する |

`Post` は見出しと重要度でまとめ、最初に現れた組から一つずつ、前の表示が終わってから次を表示します。予約拒否・予約中の例外・表示失敗は呼出元へ返さず診断に残し、代替表示はしません。依頼直前と表示開始時のどちらでも終了要求後なら表示せず、診断に残します。

自動・保留導入、導入先の修正・編集、一括の削除・改名・上書き、選択譜面の変更、重複整理、フォルダ自動リネーム、通常一覧のフォルダ名変更の通知は、操作ごとに `LibraryOperationNotices` へ集めます。

- スレッドを問わず同じ列に集め、重複を除きます。借用した外側や対象別の受付も含めて解放した後、所有する入口の窓口にまとめて依頼します。
- 終了要求と世代の失効を調べ、最初の依頼までをUIの文脈の外で操作の完了前に済ませます。表示完了は待たず、表示失敗は診断だけに残し操作結果を変えません。
- フォルダ自動リネームは受付中に完了・失敗を通知し、解放後に案内を依頼してから終端を通知します。通常一覧でのフォルダ名変更は案内も終端報告（`FileDbMutationReport.ShowAsync`）も解放後に依頼します。

### プレイリスト側の操作通知

プレイリスト側（P）の操作通知、未実行理由、出力先やプロパティの不備、外部同期・取込み要約の更新失敗、取込みの集計は、`PlaylistOperationNoticePresenter` がプレイリストの窓口へ依頼します。`MainWindow` のイベントは介しません。

- 通知は操作ごとに集め、入れ子では外側へ引き継ぎます。最も外側の収集先は受付前に作ります。そこからだけ、受付（Pと取得したL）を解放した後に依頼します。例外・取消も原則同じです。
- 見出しと重要度が同じ通知をまとめ、出現順に前の表示の完了を待って表示します。1件は本文のまま、複数は件数と最大5件の標本です（`FileDbMutationReport.ShowOperationMessagesAsync` と共通）。出力を止めた表の警告は最後に単独で全文表示します。
- 出力失敗の標本では表名と対象パスを空白も含め全文表示し、自由記述の原因だけを1行200文字以内に収めます。
- 親は発生元に固定せず、表示時のモーダル、アクティブな窓、`MainWindow`、親なしの順です。発生元の窓を閉じた後に表示することもあります。
- 終了の判定と最初の依頼はUIの文脈の外で操作完了前に済ませ、表示完了は待ちません。UIを同期で止めず、受付を持たない同期の入口（`Busy` など）は呼出元へ戻ってから依頼します。
- 終了の要求の後は依頼の直前に判定して表示せず、診断へ残します。表示の失敗（失敗の結果・失敗した Task・同期の例外）は診断へ残すだけで、操作の結果・受付の解放・後続の操作の受付を変えず、別の表示手段へ切り替えません。後続の組と、取込みの集計は表示を続けます。
- 本文と見出しは[依頼時の言語](#操作中に確定した通知の言語)で整形します。
- 操作を実行しなかった理由（Busy・対象消失・外部同期表）の案内も、同じ収集先へ積み、解放後に一件として依頼します。拒否の結果（DB・ファイル・表を変えず、後で実行しない）は変えません。
- BMT出力失敗もPの解放後に依頼します。順序変更など操作の収集先があれば同じ操作にまとめ、サマリーの `IsBmtOutput` セルなど収集先がなければ受付が空いた後にUIの文脈の外から依頼します。
- 収集先を閉じるときに、受け取られないまま残った通知は、失われたことを診断へ残します。外側の収集先がすでに閉じられている場合は、内側の通知を外側へ移さず、内側に残します。
- ドロップと復元で主な失敗があり、BMT由来の通知を除いて警告もエラーもなければ、操作の失敗通知（`Msg_error_unexpected` / `Msg_failed_playlist_restore`）を補います。BMT出力失敗と出力を止めた表の警告は別に扱い、補う判定に数えず両方を表示します。ドロップの取消時は通知を破棄します。
- 終了と受付の完了待ちは、P の実際の終端を待ち、未完了の表示は待ちません。P の実際の終端までは、競合する P の操作を Busy で拒否します。

したがって `MainWindow` には、プレイリストの窓口の Task を `GetAwaiter().GetResult()` などで同期的に待つ経路がなく、窓口は未完了の Task を返してかまいません。

### 窓口の Task を待つ表示経路

確認や画面の終了は非同期に待ちます。任意の通知については、操作の完了と表示の完了を区別します。

| 経路 | 契約 |
| --- | --- |
| beatorajaの表URLの取込み | プレイリストの窓口へ親を指定せず依頼し、Pの取得前に確認を待つ。承認時だけ開始し、確認の表示失敗はログに残しErrorを一度通知する。開始時は要約を返し、取消・開始前の拒否・受付直後の早期終了はnullを返す。 |
| 更新失敗 | `MainWindow` が最初の非同期待機前に共通窓口へ依頼する。表示成功後だけ失敗記録を既読にする。同期例外・非同期失敗・取消ならログに残し未読を保つ。終端の公開とアプリ終了要求は表示完了を待たない。 |
| プロパティの外部同期の切替え | 親を指定せずプレイリストの窓口へ確認する。確認中は旧値を表示し、再操作でも確認を増やさない。承認され、編集準備も有効な場合だけ確定・通知する。取消・表示失敗では値を保ち、失敗時はログに残してErrorを一度通知し、確認中の状態を解除する。Errorの通知失敗はログだけ。保存・初期化は受付を取らず確認の終端まで待ち、確定値を使う。 |
| 設定画面 | `ShowWindowAsync` の終端後に参照を解除し、埋込み外部プレイヤーの退避状態を復元してから表示要求を完了する。失敗・取消は同期例外にせず、Dispatcherの未処理例外へ一度だけ届ける。終了開始後で届けられなければログに残す。 |

beatorajaの受付後に決まる通知（最終ルートの検証失敗・URLなし・有効なURLなし）と取込み中の操作通知は、受付解放後に[プレイリスト側の操作通知](#プレイリスト側の操作通知)の規則でまとめ、続いて要約を依頼します。操作の完了には終了判定と最初の依頼までを含め、表示完了は待ちません。通知や要約の表示失敗は診断だけに残し、結果や後続の表示を変えません。終了要求後は表示しません。

### 直接表示を許可する実装

次の表は直接表示を許可する範囲です。一般の機能コードは、`ShowDialog`、標準のメッセージボックス、選択画面、進捗画面を直接呼びません。構造検証では、この表のファイル欄だけを本番の直接呼出し元と比較します。

<!-- direct-dialog-source-files -->

| ファイル | 責務 |
| --- | --- |
| `BeMusicSeeker/Views/ThemedMessageBox.cs` | テーマに従うメッセージ画面の表示部品。 |
| `BeMusicSeeker/Views/Dialogs/EmergencyDialog.cs` | 通常の表示基盤を使えない場合の標準メッセージボックス。 |
| `BeMusicSeeker/Views/Dialogs/UiDialogCoordinator.cs` | 進捗、選択、子ウィンドウなどの実際の表示。 |

<!-- /direct-dialog-source-files -->

### 要求と失敗の扱い

表示要求ごとに、意図、親ウィンドウ、スレッド境界、結果と失敗の表し方を定めます。表示の失敗を成功や取消に読み替えず、別の表示手段へ暗黙に切り替えません。`UiDialogRoute` は窓口が返した表示結果を検査する補助で、`ThrowIfNotShown` だけを持ちます。表示できなかった結果（失敗、親なし、結果なし）を例外にし、表示の失敗を隠しません。表示そのものは、必ず構成かシナリオの窓口へ依頼します。

#### 確認の結果

| 条件 | 扱い |
| --- | --- |
| 確認の表示に失敗した | 承認にも利用者の取消にも置き換えず、その操作を開始しない。 |
| 列の初期化 | 明示的なOKだけで実行する。 |
| フォルダー全体の確認 | Yesは全体、Noは譜面のみ、Cancel・閉じる・Escは全操作の取消。 |

#### 失敗の案内

確認または本体の失敗は、所有する入口で一度だけ案内します。この案内は任意通知であり、案内自体が失敗しても、元の結果、確定済みの変更、編集値の意味を変えません。

所有する入口は、確認や表示の呼出しより前から、開始した実際のTaskの終端までを保護します。通知の監視で開始済みのTaskの終端を代用しません。この規則は次の入口にも適用します。

- 検索ルートの選択
- 子の編集画面
- ランプビューアの初回表示
- サマリーの一括編集で行う外部同期の確認。確認、実際の適用（`applyTask`）、必要な回収、再有効化までを画面の閉鎖抑止の範囲に含める。

一時試聴のコピーが残った場合の通知と局所診断は、[音声の一時導入試聴のコピーと回収](../runtime/audio.md#コピーと回収)に従います。

#### 緊急表示

`App` の緊急表示は `EmergencyDialog` に限ります。通常画面から緊急経路を流用しません。

### 独立した非モーダルウィンドウ

ランプビューアと[譜面プロパティ](chart-properties.md)は、画面側の専用の管理主体（`PlaylistLampViewerWindowManager`、`ChartPropertiesWindowManager`）が、`Show` の呼出し、窓の寿命、開始済みの処理の寿命を所有します。共通のモーダル表示APIに非モーダルの意味を混ぜません。

| 画面 | 管理主体が所有するもの |
| --- | --- |
| ランプビューア | 集計と、その取得処理の回収。 |
| [WAV・OGG検査詳細](../library/duplicate-audio-details.md) | メインウィンドウごとに一窓。選択対象・試聴・合成の取消と実終端を所有する。 |
| 譜面プロパティ | 要求ごとの新しい窓と一回の読取り。初期配置のときだけ一時的な親ウィンドウを使い、表示後は親を外してタスクバーに個別表示する。 |

譜面プロパティの表示に失敗した場合は、作成済みのWindowを閉じて回収し、終了の受付前に限り、画面の枠組みへ一度だけ通知します。終了後の遅れた通知を抑止しても、元の原因のログと開始済みの処理の回収は省きません。取得・解析の失敗は、プロパティ画面の中で扱います。

### 確認ボタンの言語と応答

通常の確認画面（`ThemedMessageBox`）のOK・Yes・No・Cancelは、表示時点の言語リソースを実際のボタンの文言に使います。

本文と追加警告は一つの文書として部分選択・全選択・コピーできます。本文にフォーカスを移しても、確認・取消・同意チェックは同じ条件で操作できます。文書の折返しとスクロールは[ダイアログの表示面](appearance.md#ダイアログの表示面)に従います。

- OK・Yes・Noは確認ボタン専用のリソース、Cancelは共通の取消のリソースを使います。
- 言語を変更すると、次に表示する確認画面から新しい文言になります。表示中の確認画面は言語変更を購読せず、翻訳のキャッシュも持ちません。
- 翻訳は、既定の応答、明示的な応答、Enter・Esc・閉じる操作の意味を変えません。

表プロパティと進捗ダイアログの取消ボタンは `Resources.Cancel` を参照し、新しく開いた画面で現在の言語を表示します。取消の動作、`AutomationId`、Esc、通常の閉鎖は言語に依存しません。

### 保留復元の失敗時の選択画面

保留の復元で未確定の失敗が起きた場合は、専用の `PendingPackageRestoreWindow` を `ShowWindowAsync` で表示し、「再試行」「保留一覧を初期化して続行」「終了」を明示的な値として区別します。

- 本文で、すべての保留登録を消去することと、元のファイルおよび導入済みの楽曲をこの操作では削除しないことを示します。
- 一覧の初期化は、`IsAccepted` と明示的なResetの両方を要求します。×とEscには承認の値を与えません。
- 復元と一覧初期化の元の原因は、画面と既存のログへ渡します。画面の原因欄は読取専用で、長文を折り返して縦にスクロールし、必要な箇所を選択してコピーできます。DB確定後の障害や表示不能を、この選択へ再分類しません。
- 選択の範囲と終了の引渡しは、[起動の保留復元](../runtime/startup.md#保留復元の失敗時選択)に従います。

### 操作中に確定した通知の言語

プレイリスト操作の途中で確定し、操作の終端で初めて表示する通知は、確定時点ではなく表示直前の言語で本文と見出しを整形します。対象は、リコメンドの実力値の更新、カスタムフォルダ出力の警告、JSON出力・バックアップ・復元・BMT出力・ドロップ・Level入力の結果などです。

通知は次の値を変更不能な事実として保持し、表示窓口が一件ごとに表示直前に整形します。

- 重要度
- 見出しと本文のリソース名
- 翻訳の対象でない書式引数（パス、表名、Invariant書式の数値）
- 例外の本文などの詳細

例外の本文などの診断は翻訳せず、作成時点の文字列のまま保持します。そのため、失敗から表示までの間に言語を変えると、外側の文は表示時の言語、例外の本文は作成時の言語になることがあります。表示中のモーダルは言語の変更に追従せず、通知のために元の処理を再実行しません。

### 設定画面と子ウィンドウ

設定画面は、親を必須とする `ShowWindowAsync` のモーダル表示です。設定画面内の選択・通知・子ウィンドウは、表示中の `SettingsWindow` を親とし、`MainWindow` を親に戻しません。

| 表示 | 契約 |
| --- | --- |
| 入力検証の同期通知 | 確認や非同期の通知と同じ、注入済みの表示窓口を使い、通知のたびに調停処理を作り直さない。表示に失敗した場合は、拒否した入力を採用せず、失敗を呼出元へ伝える。 |
| LR2の `song.db` と設定XMLの個別参照 | 一般ページで行う。標準の配置を使うよう促す確認を同じ注入済みの表示窓口から表示し、同意された場合だけファイル選択を開く。確認の取消と閉じる操作では選択へ進まず、編集値を変えない。 |
| バージョン情報からの `ReleaseNotesWindow` | 注入された `IUiDialogService.ShowWindowAsync` だけで開き、親は `SettingsWindow`。親なし・非モーダルの代替はない。閉じても、設定の編集値の適用・初期化や設定画面の閉鎖を行わない。 |

LR2の個別参照で確認や選択の表示に失敗した場合は、元の例外と内部の経路・状態をログへ残し、同じ表示窓口と設定ウィンドウから、翻訳済みの一般向けの通知を一度だけ行います。内部の診断文字列を利用者向けの文言に付加しません。この通知も失敗した場合はログだけに留め、再帰的な通知や代替経路は使いません。一般ページのクリック処理は非同期で待機し、イベントハンドラー以外へ `async void` を広げません。

初回設定と修復の流れは、[設定の初回と修復](../runtime/settings.md#初回と修復)と[起動の完了境界](../runtime/startup.md#起動の流れと完了境界)に従います。

## 実装とテストの対応

| 仕様項目 | 実装箇所 | テスト箇所・確認内容 |
| --- | --- | --- |
| 直接表示を行うファイルの限定 | [UiDialogCoordinator](../../../BeMusicSeeker/Views/Dialogs/UiDialogCoordinator.cs)、上記の表示部品 | [DialogRouteConsolidationTests](../../../tests/BeMusicSeeker.Windows.Tests/Dialogs/DialogRouteConsolidationTests.cs) の `DirectDialogRouteFiles_MatchDocumentedBoundaries`: 直接呼出しを含むファイルの集合が表と一致すること。検出規則は実装側を参照する。 |
| ライブラリ操作の窓口の実装と注入、モデルの Views 非依存 | [BmsLibraryDialogService](../../../BeMusicSeeker/Views/Dialogs/BmsLibraryDialogService.cs)、`BMSLibrary` のコンストラクター、`ApplicationComposition.CreateBmsLibrary` | [BmsLibraryDialogServiceTests](../../../tests/BeMusicSeeker.Core.Tests/Dialogs/BmsLibraryDialogServiceTests.cs): 注入した表示窓口への通知・確認の振分けと要求の内容、結果の変換、窓口なしのライブラリの拒否に加えて、投函が予約だけで戻ること、見出し・重要度ごとのまとめと表示の順、表示の失敗・予約の拒否・予約中の例外を投函元へ出さず後続を続けること、表示の開始の時点の抑止。[BmsLibraryDialogServiceLogTests](../../../tests/BeMusicSeeker.Windows.Tests/Dialogs/BmsLibraryDialogServiceLogTests.cs): 表示できなかった通知が、元の例外の型と本文または拒否の事実として診断に残ること。[ModelLayerArchitectureTests](../../../tests/BeMusicSeeker.Core.Tests/Dialogs/ModelLayerArchitectureTests.cs): `Models` 配下のソースが `Views` 名前空間を参照しないこと。 |
| 構成の共通の窓口と専用引数の優先 | `App`、[ApplicationComposition](../../../BeMusicSeeker/ViewModels/MainWindow/ApplicationComposition.cs) の `dialogService` と専用引数、`MainWindowChildComposition` が構成の `dialogService` を使う経路 | [ApplicationCompositionDialogRoutingTests](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/ApplicationCompositionDialogRoutingTests.cs): 共通の窓口だけを渡したライブラリの背景の警告（投函）が共通の窓口へ届くこと、終了の要求の後と、投函の後・表示の前に始まった終了の後は表示しないこと、専用引数が共通より優先されること、子構成の保守の再検査の確認が共通の窓口へ届き専用引数の窓口へ届かないこと。同クラスの `MainWindow_UpdateFailureNotification_UsesCommonDialogService`: 共通の窓口とプレイリストの窓口を別に構成した `MainWindow` で、更新失敗の通知が共通の窓口へちょうど1件（表示時の文化圏の見出し・本文、OK、Error、Owner なし）届き、プレイリストの窓口へ届かないこと。表示の要求は、終端の通知より前に積んだ UI の操作の中で、最初の `await` より前に窓口へ渡すことを待ち合わせの根拠にする。子構成の経路（導入先、重複保守、選択譜面の変更・資源の健全性、譜面情報の解析失敗の削除、音声変換、保守の再検査）と再生・起動失敗の通知が構成の共通の窓口を使い、`MainWindowViewModel` と `ApplicationComposition` に窓口の個別生成が残らないことは、静的確認へ分担する（恒久テストにしない）。 |
| 本番の窓口の生成元の限定 | `App`、[ApplicationScenarioDialogs](../../../BeMusicSeeker/Runtime/ApplicationScenarioDialogs.cs) | [DialogRouteConsolidationTests](../../../tests/BeMusicSeeker.Windows.Tests/Dialogs/DialogRouteConsolidationTests.cs) の `UiDialogCoordinator_IsConstructedOnlyByAllowedProductionOwners`: コンパイル後の呼出し関係で、`UiDialogCoordinator` のコンストラクターの呼出し元が `App`・`ApplicationScenarioDialogs`・`UiDialogCoordinator` 自身の3つに限られ、`App` からの呼出しがあること。固定生成があると注入した窓口（シナリオの宣言の照合、テストの未宣言要求 `D`）が黙って無効になるため、生成元を限る。 |
| 通知・列初期化の宛先・親ウィンドウ・表示失敗の扱い | `MainWindow`、[MainWindowColumnResetTerminal](../../../BeMusicSeeker/Views/MainWindow/MainWindowFeatureTerminals.cs)、[SettingsWindow](../../../BeMusicSeeker/Views/Settings/SettingsWindow.cs)、[PlayHistoryFolderDisplayPresetEditDialog](../../../BeMusicSeeker/Views/PlayHistory/PlayHistoryFolderDisplayPresetEditDialog.cs) | [MainWindowChartPresentationWpfTests](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/MainWindowChartPresentationWpfTests.cs) の `MainColumnResetClickConfirmsThroughInjectedDialogAndResetsOnlyOnExplicitOk`: 列の初期化の確認が構成の共通の窓口へ1件届き、明示的な OK のときだけ初期化し、表示の失敗では初期化せずプレイリストの窓口へ失敗を一度だけ案内すること。[ApplicationCompositionDialogRoutingTests](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/ApplicationCompositionDialogRoutingTests.cs) の `MainWindow_DropWarning_UsesCommonDialogServiceAndKeepsDropOutcome`: ドロップの警告の宛先・内容・Owner、通知の前に確定した `Effects` と `Handled`、表示失敗でも例外を出さないこと。[SettingsWindowPresentationTests](../../../tests/BeMusicSeeker.Windows.Tests/Settings/SettingsWindowPresentationTests.cs) の `SettingsWindow_ApplyBlockedNotification_UsesWindowDialogsAndPropagatesPresentationFailure`: 適用拒否の通知が設定の窓口へ届き、表示失敗が呼出し元の Task の失敗になり、確認と再同期が始まらないこと。同クラスの `PlayHistoryPresetDialog_ValidationError_UsesSettingsDialogsAndKeepsStateOnPresentationFailure`: 検証エラーが設定の窓口へ届き、表示失敗でも閉じず、プリセットと保存値が変わらないこと。外部操作の失敗（`IsLoaded` の条件がある）と昇格の警告（実際の昇格の判定がある）は恒久テストにせず、静的確認へ分担する。昇格の警告の受け手は `ElevatedProcessWarningWorkflowOwnerTests` が確認する。 |
| beatoraja の確認・受付の解放後の表示・順序・実終端・失敗・終了中・要約の形 | [PlaylistWorkspaceViewModel.BeatorajaTableUrlImport](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.BeatorajaTableUrlImport.cs)、[BeatorajaTableUrlImportOutcome](../../../BeMusicSeeker/ViewModels/Playlist/BeatorajaTableUrlImportOutcome.cs) | [BeatorajaTableUrlImportPresentationTests](../../../tests/BeMusicSeeker.Core.Tests/Playlist/BeatorajaTableUrlImportPresentationTests.cs): 確認が受付の前に一件届き未完了の間は受付が空いていること、取消・表示の失敗（失敗結果・失敗した Task・同期の例外）では開始せず Error の通知を出すこと、受付の後に決まった通知と操作通知・要約が受付の解放後に届き、返す Task が表示の完了を待たずに最初の依頼で完了すること、通知から要約の順、表示の失敗がログだけで取込みの結果と残りの表示を変えないこと、終了中は表示しないこと。[BeatorajaTableUrlImportSummaryFormatTests](../../../tests/BeMusicSeeker.Core.Tests/Playlist/BeatorajaTableUrlImportSummaryFormatTests.cs): 要約の本文（件数の段落、警告・失敗の節の順、標本5件と「- ...」、名前の代替）。[SettingDialogEditCompletionTests](../../../tests/BeMusicSeeker.Windows.Tests/Settings/SettingDialogEditCompletionTests.cs) の `BeatorajaTableUrlButton_DeliversConfirmedRootToWorkspace`: 設定画面からの取込みで、確認・通知・要約が設定の窓口とは別のプレイリストの窓口へ届き、要約の表示を保持したまま、実終端が完了すること（表示の完了を待たない）。 |
| 更新失敗の既読化 | [StartupUpdateWorkflowOwner](../../../BeMusicSeeker/ViewModels/Startup/StartupUpdateWorkflowOwner.cs) | [StartupUpdateWorkflowOwnerTests](../../../tests/BeMusicSeeker.Core.Tests/Startup/StartupUpdateWorkflowOwnerTests.cs) の `FailurePresentation_*`: 既読化が表示の Task の成功後にだけ一度行われること、表示の失敗（同期の例外・失敗した Task・取消）では既読にせず警告の診断へ残すこと、未完了の表示が終端の公開とアプリ終了の要求を待たせないこと。 |
| プロパティ画面の外部同期の確認 | [PlaylistPropertyDialogViewModel](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistPropertyDialogViewModel.cs) | [PlaylistWorkspaceActionWorkflowTests](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistWorkspaceActionWorkflowTests.cs) の `PlaylistPropertyDialog_PendingExternalSyncConfirmation_*`: 確認中は値を確定せず再切替えで確認を重ねないこと、保存と初期化が確認の終端を待ち受付を保持しないこと、承認なら確定値・取消なら変更前の値を保存すること。同クラスの `PlaylistPropertyDialog_ExternalSyncConfirmationDisplayFailure_*`: 確認の表示の失敗で setter が例外を出さず、値を変えず、Error の通知が一件で、次の切替えが新しい確認を出すこと。 |
| 受付の解放後に表示するOKだけの通知の見出し・重要度ごとのまとめ | [FileDbMutationReport](../../../BeMusicSeeker/ViewModels/ChartOperations/FileDbMutationReport.cs)、[OperationNoticeGrouping](../../../BeMusicSeeker/Models/BmsLibraryInternal/Dialogs/OperationNoticeGrouping.cs) | [FileDbMutationReportTests](../../../tests/BeMusicSeeker.Core.Tests/ChartOperations/FileDbMutationReportTests.cs) の `OperationMessages_*` と `MaintenanceReadFailures_*`: 同じ見出し・重要度を最初に現れた順に一件へまとめ、1・2・5・6・7件の件数と標本、標本の一行化、表示失敗後の後続の組の表示、読込み失敗の事実を表示時の言語で整形することを確認する。 |
| ライブラリ変更の操作ごとの通知の収集先（重複除去・別スレッドの追加・取得後の写し・受付の解放後の依頼） | [LibraryOperationNotices](../../../BeMusicSeeker/Models/BmsLibraryInternal/Dialogs/LibraryOperationNotices.cs)、[PendingPackageWorkflowOwner](../../../BeMusicSeeker/ViewModels/Install/PendingPackageWorkflowOwner.cs) | [LibraryOperationNoticesTests](../../../tests/BeMusicSeeker.Core.Tests/Dialogs/LibraryOperationNoticesTests.cs): 一致する通知を最初の一件へまとめ、別のスレッドの追加を残し、取得後の追加で取得済みの写しが変わらないこと。Core の `PendingPackageWorkflowOwnerTests` の `InstallPackagesAsync_*`: 外側の受付の解放後に一度だけ、UI スレッドの同期のモーダルを避けて依頼すること。譜面変更系の所有者（選択譜面の変更・重複の整理・フォルダ自動リネーム・フォルダ名の変更・導入先の編集）の同じ依頼は、[ライブラリ変更](../library/mutations.md)の対応表の試験が、論理Lの解放後・UIの外・操作の完了前・表示の完了を待たないこと・終了中と失効した世代で依頼しないことを確認する。 |
| 保守の再検査の読込み失敗の受付の解放後の表示 | [ChartMaintenanceWorkflowOwner](../../../BeMusicSeeker/ViewModels/Maintenance/ChartMaintenanceWorkflowOwner.cs) | [MaintenanceRescanWorkflowOwnerTests（Core）](../../../tests/BeMusicSeeker.Core.Tests/Maintenance/MaintenanceRescanWorkflowOwnerTests.cs) の `RealSelectedRescan_ShowsGroupedReadFailuresBeforeResultOnlyWhenCurrent`（選択譜面。処理中の表示0件・表示の時点の受付の取得・結果は表示の終端まで返らない・表示中の別の実保守の完了・確定失敗でも表示・終了後と差替え後の非表示）と `SelectedRescan_WhenNoticeCannotBeShown_KeepsSucceededResult`（表示失敗）、[MaintenanceRescanWorkflowOwnerTests（Core）](../../../tests/BeMusicSeeker.Core.Tests/Maintenance/MaintenanceRescanWorkflowOwnerTests.cs) の `RealRescan_ShowsGroupedReadFailuresAfterAdmissionOnlyWhenCurrent`（全譜面。完了・取消・失敗・世代の失効・終了）、[SelectedChartResourceHealthWorkflowOwnerTests（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/ChartOperations/SelectedChartResourceHealthWorkflowOwnerTests.cs) の `RescanAsync_LogsEveryReadFailureInOneEventEvenWhenNoticeIsSkippedForShutdown`（表示しない場合の全件のログ）。 |
| 設定画面の表示の非同期化 | [MainWindow](../../../BeMusicSeeker/Views/MainWindow/MainWindow.cs) | [SettingsWindowPresentationTests](../../../tests/BeMusicSeeker.Windows.Tests/Settings/SettingsWindowPresentationTests.cs) の `MainWindow_SettingsPresentationAwaitsPendingWindowTaskAndCleansUpAfterIt`: 未完了の表示の Task を同期で待たずに戻り、表示中は埋め込み外部プレイヤーの退避を保つこと、後片付けが表示の終端の後で次の要求が新しく表示を始めること。同クラスの `MainWindow_SettingsPresentationFailureRestoresPlaybackOverlayVisibility`: 失敗が OpenCommand から同期で出ず、元の例外を内部に持つ失敗として Dispatcher の未処理例外へ一度だけ出ること。 |
| 緊急表示と通常表示の分離 | [EmergencyDialog](../../../BeMusicSeeker/Views/Dialogs/EmergencyDialog.cs) | 同クラスの `StandardMessageBox_IsLimitedToEmergencyDialog`: コンパイル後の呼出し関係で、標準メッセージボックスの呼出しが `EmergencyDialog` だけにあり、その呼出元が `App` だけであること。 |
| 確認ボタンの翻訳と応答の意味 | [ThemedMessageBox](../../../BeMusicSeeker/Views/ThemedMessageBox.cs) | [DialogPresentationTests](../../../tests/BeMusicSeeker.Windows.Tests/Dialogs/DialogPresentationTests.cs): 6言語の実際のボタン文言、言語変更後の次の表示、4構成の明示応答・Enter・Esc。[ThemedMessageBoxTests](../../../tests/BeMusicSeeker.Core.Tests/Dialogs/ThemedMessageBoxTests.cs): 既定値と結果の変換。[UiDialogCoordinatorWpfTests](../../../tests/BeMusicSeeker.Windows.Tests/Dialogs/UiDialogCoordinatorWpfTests.cs) の `WholeFolderConfirmation_RealMessageProducesDistinctNoCancelAndClose`: フォルダー全体の確認でNo・Cancel・閉じる・Escを区別すること。[LocalizationResourceParityTests](../../../tests/BeMusicSeeker.Core.Tests/Localization/LocalizationResourceParityTests.cs): 辞書・getter・6言語の整合。 |
| 設定画面内の選択・子画面と親子関係 | [SettingsWindow](../../../BeMusicSeeker/Views/Settings/SettingsWindow.xaml)、[UiDialogCoordinator](../../../BeMusicSeeker/Views/Dialogs/UiDialogCoordinator.cs) | [SettingDialogEditCompletionTests](../../../tests/BeMusicSeeker.Windows.Tests/Settings/SettingDialogEditCompletionTests.cs)、[SettingDialogCategoryPersistenceTests](../../../tests/BeMusicSeeker.Windows.Tests/Settings/SettingDialogCategoryPersistenceTests.cs)、[SettingsWindowPresentationTests](../../../tests/BeMusicSeeker.Windows.Tests/Settings/SettingsWindowPresentationTests.cs)、[SettingsControlPresentationTests](../../../tests/BeMusicSeeker.Windows.Tests/Settings/SettingsControlPresentationTests.cs): 取消、確認、親ウィンドウ、公開Automationによる選択。実際のフォーカスは[利用者に推奨する実機確認](../development/testing.md#利用者に推奨する実機確認)へ分ける。 |
| 設定の入力検証通知、表示失敗と入力保持 | [SettingsDialogViewModel](../../../BeMusicSeeker/ViewModels/Settings/SettingsDialogViewModel.cs) の `ShowUiMessage` | [SettingDialogEditCompletionTests](../../../tests/BeMusicSeeker.Windows.Tests/Settings/SettingDialogEditCompletionTests.cs) の `CustomFolderOutputValidation_UsesInjectedDialogAndPreservesRejectedValue`: 注入済み窓口への一度の通知、表示成功・失敗・親なしの結果、拒否値と保存済みXMLの不変。 |
| 一括編集の確認の寿命、任意通知の失敗、更新リンクの失敗 | [`PlaylistSummaryBulkEditDialog`](../../../BeMusicSeeker/Views/Playlist/PlaylistSummaryBulkEditDialog.cs)、[`UpdateAvailableDialog`](../../../BeMusicSeeker/Views/Dialogs/UpdateAvailableDialog.xaml.cs) | [`MainWindowPlaylistWorkspaceWpfTests`](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/MainWindowPlaylistWorkspaceWpfTests.cs) の `MainWindowPlaylistDialogs_UseOwnedNativeModalLifetimeAndCleanup`: 確認中の `applyTask` と閉鎖抑止、確認失敗時の未適用と編集値保持、出力確定後の通知失敗と後片付け。[`DialogPresentationTests`](../../../tests/BeMusicSeeker.Windows.Tests/Dialogs/DialogPresentationTests.cs) の `UpdateLinkLaunchFailureKeepsWindowAndDrainsCompiledEvent`: 起動失敗の通知Taskが終わっても成功として閉じないこと。 |
| 進捗ダイアログと表プロパティの取消ボタンの翻訳 | `ProgressDialog.xaml`、`PlaylistPropertyDialog.xaml` | [DialogPresentationTests](../../../tests/BeMusicSeeker.Windows.Tests/Dialogs/DialogPresentationTests.cs) の `CancelButtons_NewDialogsUseCurrentLanguageAndKeepCancellation`: 6言語で新しく開いた画面の文言が `Resources.Cancel` と一致し、進捗の取消が処理側へ届いて `CancelledByUser` で閉じること。 |
| プレイリスト側の操作通知の依頼（受付の解放後・まとめ・順序・待たない・UIの外・失敗・終了） | [PlaylistOperationNoticePresenter](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistOperationNoticePresenter.cs)、[PlaylistOperationNotificationOwner](../../../BeMusicSeeker/Models/BmsLibraryInternal/Playlist/PlaylistOperationNotificationOwner.cs) | [PlaylistOperationNoticePresenterTests](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistOperationNoticePresenterTests.cs): 同じ見出し・重要度を最初に現れた順に一件へまとめること、前の組の表示の完了後に次の組を依頼すること、表示の失敗（失敗結果・失敗した Task・同期の例外）で後続を続けて診断を一件だけ残し未観測の例外を出さないこと、依頼時の言語で整形すること、終了の要求の後は依頼せずスキップを診断へ残すこと、UI の文脈から呼ばれても窓口を UI の文脈の外から呼び表示の完了を待たないこと、収集先の閉鎖で受け取られない通知を診断へ残し、閉じた外側へ移さないこと。各経路の依頼の時点（受付の解放後・UIの外）と順序は、[プレイリストの保存と出力](../playlist/storage-and-export.md)の対応表の試験が確認する。[ShellShutdownWorkflowOwnerTests](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/ShellShutdownWorkflowOwnerTests.cs): 表示が未完了でも終了が受付の実終端だけを待つこと、終了の要求の後の操作は表示を依頼せずログへ残すこと。 収集先がない呼出しの BMT 出力の失敗が、受付の解放後に（依頼の時点で受付を取得できる状態で）UI の外から依頼されること: [PlaylistWorkspacePersistenceCommandTests（Core）](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistWorkspacePersistenceCommandTests.cs) の `BmtOutputFailure_WithoutOperationCollector_IsRequestedAfterThePlaylistIsIdle`。順序変更の BMT 出力失敗が、受付の保持中は依頼されず、解放後に一件だけ依頼されること（`BmtOrderOutputFailure_WaitsForSavedHeaderDelivery`）。BMT 出力の失敗を補う判定に数えず、復元の失敗の通知と BMT の警告の両方が出ること（`PlaylistRestore_BmtOutputFailureDoesNotSuppressTheRestoreFailureNotice`）、ドロップで Information・BMT の警告・補充の Error が組ごとに出ること（`PlaylistDropAdmission_AwaitsRequiredOutputsAndPreservesCommittedFactsAcrossFailures`）。表示役が未接続のときに破棄を診断へ残すこと（`PlaylistOperationNoticePresenterTests` の `Notify_WithoutPresenter_LogsTheDiscard`） |
| 操作中に確定した通知の依頼時の言語 | [PlaylistOperationNotificationOwner](../../../BeMusicSeeker/Models/BmsLibraryInternal/Playlist/PlaylistOperationNotificationOwner.cs)、[PlaylistOperationNoticePresenter](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistOperationNoticePresenter.cs) | [PlaylistOperationNotificationLanguageTests](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/PlaylistOperationNotificationLanguageTests.cs): 各経路の通知を言語Aで操作を始め、通知の依頼の直前に言語Bへ切り替えて、窓口へ届いた本文・見出し・アイコンが言語Bの内容で言語Aの文字列でないことを確認する（出力保守の警告は、収集した通知を直接整形して同じ規則を確認する）。[MainWindowPlaylistWorkspaceWpfTests](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/MainWindowPlaylistWorkspaceWpfTests.cs) の `RecommendationReload_LanguageChangeBeforeFirstDisplayUsesDisplayLanguage`: 再読込みの途中で言語を変えると、終端で表示するリコメンドの通知が表示時の言語になり、読取りを再実行しないこと。同クラスの `PlaylistBackupFailure_ActualMainWindowShowsErrorWithHandIcon`: 重要度とアイコンの対応。[PlaylistRecommendedTableOwnerTests](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/PlaylistRecommendedTableOwnerTests.cs) の `AppliedSkillNotification_UsesOrgNameNumbersAndSettingWithoutDate`: 数値のInvariant書式。 |

## 関連資料

[ファイル選択](file-dialogs.md)、[外観](appearance.md)、[設定](../runtime/settings.md)、[ライブラリ変更](../library/mutations.md)。
