# プレイリストのインポート

## 目的と適用範囲

外部難易度表、内蔵の難度推定表・リコメンド、直接指定したURIやHTML・ヘッダーJSONファイルを一つの選択一覧へ集め、一回の要求として読み込みます。候補の表示と選択はインポート画面が所有し、取得・登録・必要な出力・完了通知はプレイリストの既存処理が所有します。

beatorajaの設定に保存されたURLを取り込む操作は、[beatorajaのTable URL取込み](table-url-import.md)を参照します。

## 用語

共通語義は[用語集](../glossary.md)に従います。

- **候補**: URI、表示名、記号、分類、入力元からなる画面用の値です。可変の登録済み表を直接保持しません。
- **選択一覧**: 今回の画面で利用者が選んだ候補を、初めて選んだ順で保持する一時的な集合です。
- **同URL**: 絶対URIの `AbsoluteUri` 文字列が `Ordinal` で一致することです。パスやクエリの大文字小文字を独自に同一視しません。
- **同名候補**: 候補の表示名が既存表の名前と `Ordinal` で一致するものです。登録時の同名判定は取得後の実際の表名を使います。
- **P**: プレイリスト正本と必要な管理出力の変更受付です。[操作の競合ポリシー](../core/operation-concurrency-policy.md)に従います。

## 仕様

### 画面と入力元

プレイリストルートの右クリック「プレイリストをインポート」で、メインウィンドウを所有者とするサイズ変更可能なモーダルを開きます（初期920×680、最小760×500）。左に入力元のタブと候補、右に常時表示する選択一覧を上端から並べ、独立してスクロールします。件数・全解除は選択一覧の下、取消・実行は画面下部です。

| 入力元 | 候補と操作 |
| --- | --- |
| 難易度表リスト | 起動時の任意取得で公開された外部カタログを利用します。第一分類、第二分類、表の順に表示し、第二分類がない表は第一分類の直下へ置きます。分類の展開と選択は別の操作です。 |
| 内蔵表 | EASY / NORMAL / HARD / FC の難度推定と、標準・未プレイをFAILED扱い・FAILEDを未プレイ扱いの三種類のリコメンドを選びます。生成規則は[内蔵表の仕様](local-recommendations.md)に従います。 |
| URL・ファイル | URIを複数行で入力します。HTML・ヘッダーJSONファイルの選択結果も入力欄へ追記し、利用者が「選択に追加」を押して確定します。 |

[起動時の追加処理](../runtime/startup.md#追加処理の登録と開始)で、起動時点の設定URLに対応する保存版を先に公開します。画面を開く操作が先行したときは、保存版の公開または利用できないことの確定まで非同期で待ちます。通信やURL補完の完了は待ちません。保存版があれば更新中も通信失敗時も利用できます。

画面を開いた時点の候補と取得状態を固定します。未開始・取得中・取得成功・取得失敗を区別し、未取得なら画面を開き直すよう案内します。空のカタログは取得失敗に読み替えません。他の入力元はカタログ取得の成否によらず使えます。画面を開く操作による再取得や、閉じる操作によるカタログ取得取消は行いません。

左右の項目は名前と短い注意ラベルを一行で表示し、注意は名前領域の右端に揃えます。選択一覧には入力元ラベルを表示しません。長い名前は省略表示にし、全文をツールチップで示します。候補ツリーは入力欄や選択一覧と同じ背景・枠・角丸を使い、チェック済みの行は右端まで選択一覧と同じ選択色で表示します。文字、矢印、チェックの中間状態、背景、枠、ホバー、選択、フォーカスは既存テーマ資源に従い、表示中のLight/Dark切替も反映します。

[共通のタブ](../ui/appearance.md#タブ)を切り替えても候補ツリーの開閉・スクロール位置、検索語、URI入力、選択一覧を保ちます。検索欄とその右の「すべて」は難易度表リストだけに置きます。非表示フィルターは外部・内蔵で同じ値を示し、横並びにします。空のカタログ状態表示や操作メッセージに余分な高さを取らず、残りを候補表示に使います。

候補ツリーはピクセル単位でスクロールします。ホイールとスクロールバーは、展開された分類全体の高さに吸着せず、行の途中まで移動できます。内容・開閉状態・表示寸法が同じなら、スクロール位置によってスクロール範囲とつまみの比率は変わりません。分類の開閉や表示条件で内容が変わる場合は、その高さに応じて範囲を更新します。

### 検索・表示フィルター・選択

外部難易度表だけを対象に、前後の空白を除いた検索語を表名・記号・第一分類・第二分類・URLの `AbsoluteUri` の各項目に大小文字を区別せず部分一致させます。検索構文・単語分割・項目の連結は使いません。通常一覧と同じWPFの `Delay=500` で入力停止から500ミリ秒後に反映します。

初期表示はフィルター適用前の分類で決めます。外部は子分類があれば直下の表の有無に関係なく展開し、表だけの分類は折りたたみます。内蔵はすべて展開します。

分類名・行の余白・矢印は単一クリックで開閉し、チェック操作では開閉しません。通常時の開閉状態は画面セッション内で保持し、フィルターによる一時的な非表示や言語更新を経ても同じ分類へ戻します。内蔵分類は翻訳後の表示名で識別しません。検索中は検索と非表示条件の両方に一致する表と祖先分類を表示して展開し、検索解除後は検索前の通常開閉状態に戻します。外部検索は内蔵の表示・開閉へ影響しません。

「同URLの登録済みを非表示」は初期ON、「同名候補を非表示」は初期OFFです。外部・内蔵の共通位置に置き、両方の見え方に作用させます。URL・ファイル入力や選択一覧には作用しません。

外部と内蔵の候補階層は画面セッション作成時に構築します。検索・非表示条件・登録済み表・言語の変更では階層を作り直さず、既存行の表示だけを更新します。条件外の葉と、条件一致する子孫を持たない分類は行全体を非表示にします。条件一致と展開状態は別に扱い、折りたたまれた子孫も選択集約の対象にします。

分類左のチェックは表示条件に一致する全子孫のURIを重複なく集計し、条件外の選択を保ちます。「すべて」は外部全体に同じ規則を適用し、無関係の内蔵表には作用しません。内蔵の一括操作には分類チェックを使います。

| 状態 | 表示 | 押した結果 |
| --- | --- | --- |
| 未選択・一部選択 | それぞれ空欄・横線 | 対象を全選択 |
| 全選択 | チェック | 対象を解除 |
| 対象なし | 未選択 | 操作不可 |

同じURIが複数の分類や入力元に現れても、選択は一つです。選択解除はすべての出現箇所へ反映します。解除した後の再選択は末尾へ追加します。タブ切替、検索、表示フィルターの変更で選択を消しません。

選択一覧は一件解除と全解除を提供します。直接URIの表名は取得前に推測しません。既存表のページURL・絶対ヘッダーURLとの一致は「同URL」、候補名の一致は「同名候補」と表示し、両方に該当する場合は「同URL」を優先します。正常な候補と名前未取得の直接URIには状態ラベルを表示しません。「同URL」は実行時の除外予定、「同名候補」は取得後の確認に先立つ注意表示です。同名候補は実行候補数に含め、選択件数は実行候補数と同URL件数の和です。

### URI入力とファイル選択

各行の前後の空白を除き、空行を無視して `Uri.TryCreate` の絶対URIとして検証します。HTTP(S)、`file:`、Windowsドライブ・UNCパス、`bmseeker:` など、従来の絶対URI入力を受理する範囲を維持し、独自のスキーム制限は設けません。

有効なURIだけを初出順で選択一覧の末尾へ追加します。修正後の再追加でも既存の選択を重複・再配置しません。受付・通信・登録は実行時だけです。

| 入力 | 追加後の入力欄・案内 |
| --- | --- |
| 全行有効（全件選択済みを含む） | 入力と案内を消す。 |
| 無効行あり（全行無効を含む） | 原文全体を保持し、無効行だけを案内する。 |
| 空または空白だけ | 選択と入力を変えず入力案内を表示する。 |

ファイル選択は共通のファイル選択ダイアログを使います。取消は入力を変更せず、選択成功時は入力欄へ追記します。失敗を取消や成功として扱いません。

### 受付・重複・結果

全入力元を一回のインポート要求として受付へ渡します。URIの重複は初出順で除き、準備・終了状態を確認してPを非待機で取得します。競合する要求は予約も再試行もしません。

| 受付結果 | 画面の挙動 |
| --- | --- |
| `Started` | 対象を既存の一括処理へ引き渡して閉じます。取得後の成否は完了通知で確認します。 |
| `Busy` | 他操作の実行中を表示し、選択を保持します。 |
| `NotReady` | プレイリストの準備未完了を表示し、選択を保持します。 |
| `ShuttingDown` | 新規受付の終了を表示し、開始しません。 |
| `NoTargets` | 空選択または全件が同URLで除外されたことを件数とともに表示し、選択を保持します。インポート完了通知は出しません。 |

P取得後に最新の既存表を短い読取り区間で捕捉し、ページURLと絶対ヘッダーURLを照合します。画面を開いた後の登録もここで反映します。相対ヘッダーURLは表のページURLを基準に解決します。通信中にモデルの読取りロックを保持しません。

残った対象を選択順で取得します。別URIが取得後に同じ表名へ解決された場合は、先に登録対象となる表を残し、後続を同名として除外します。候補リストの表示名でこの判定を代用しません。既存処理の一括登録、必要なLR2/BMT出力、参照・表示公開、結果の発行まで同じPを保持します。出力などが集めた警告と集計は一つの完了結果で画面へ渡します。画面は警告と集計を順に表示しますが、通知画面の完了は待たず、結果の発行後にPを解放します。

完了結果は成功、同URL除外、同名除外、失敗を別々に集計します。一部の取得・登録失敗は成功済み対象を巻き戻しません。登録後の必須出力の失敗は、既存の確定DBを保持したまま失敗として通知します。

### 寿命と保存

画面の検索・フィルター・通常の分類開閉・URI入力・選択は一時状態で、再表示時に初期状態へ戻します。取消、Esc、閉じる操作は未開始の選択を破棄します。開始済みインポートのTaskと取消は画面へ移管しません。

外部カタログの更新は次に開いた画面で使います。開いている間は登録済み表と言語の変更を反映し、閉じる際に購読を解除します。メインウィンドウの終了処理は子画面を閉じ、その後片付けを待ちます。受理済みインポートの終了は既存のアプリケーション終了経路が待ちます。

## 実装とテストの対応

| 仕様項目・主な条件 | 実装箇所 | テスト箇所・確認内容 |
| --- | --- | --- |
| URI単位の共通選択、検索、階層、フィルター、入力検証 | [PlaylistImportDialogViewModel](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistImportDialogViewModel.cs) | [PlaylistImportDialogViewModelTests（Core）](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistImportDialogViewModelTests.cs) / [PlaylistImportDialogViewModelTests（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/PlaylistImportDialogViewModelTests.cs)。入力元をまたぐ重複・順序、URLを含む部分一致検索、三状態集約と条件一致対象だけの一括選択・解除、外部/内蔵の共通フィルターのURI集合、元構造に従う初期展開、開閉保持と検索後復帰、混在入力の有効行追加・原文と無効行案内の保持、修正再追加の順序・重複除去、全無効・空入力、絶対URI形式の受理、開始時だけの受付を確認。 |
| 三入力元、受付結果と画面の開閉、非同期ファイル選択、配置とテーマ | [PlaylistImportDialog](../../../BeMusicSeeker/Views/Playlist/PlaylistImportDialog.xaml)、[コード](../../../BeMusicSeeker/Views/Playlist/PlaylistImportDialog.cs) | [PlaylistImportDialogTests](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/PlaylistImportDialogTests.cs)。実コントロールからの混在入力追加と原文・案内のBinding、開始時だけの受付、開閉とチェックの分離、葉と空分類の表示・非表示、遅延検索、ホイールとスクロールバーの画素移動・範囲とつまみの安定性、行の配置と全幅選択、ライブテーマ切替、受付拒否時の保持、pickerの結果・取消・失敗を確認。`Presentation_UsesSingleLineRowsAndLiveThemeAcrossBothCatalogs` はタブ列と選択一覧の横並びと、各タブでの検索欄・フィルターの表示を、`CompiledCategoryRows_SeparateExpansionFromAggregateToggle` は各タブで見えるフィルターの共有を、`CompiledTabs_SwitchingAwayAndBackKeepsTreeSearchInputAndSelection` はタブ切替後の開閉・スクロール位置・反映前の検索語・URI入力・選択一覧の保持とタブの選択契約を確認。 |
| 共通チェックの中間表示と既存操作 | [CanonicalControls](../../../BeMusicSeeker/Themes/CanonicalControls.xaml) | [PlaylistSummaryBulkEditTests](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/PlaylistSummaryBulkEditTests.cs) の `PlaylistSummaryBulkEditDialog_BindsAllCustomFolderOptionsTwoWayAndLocalized` が全出力種別の双方向接続に加え、中間表示・標準三状態循環・二状態の実Toggleを確認。インポート専用の集約操作は共通の循環へ移さない。 |
| カタログの保存・取得状態・世代、画面ごとの候補固定と購読解除 | [ExternalTableList](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.ExternalTableList.cs)、[ImportDialog接続](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.ImportDialog.cs) | [PlaylistWorkspaceExternalSourceTests（Core）](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistWorkspaceExternalSourceTests.cs) / [PlaylistWorkspaceExternalSourceTests（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/PlaylistWorkspaceExternalSourceTests.cs) の `ExternalTableListCatalog_*` が保存版の先行利用、本文による更新判定、保存失敗、空の成功と取得失敗、終了取消、旧応答の非反映を確認。表示中の候補固定と再表示時の更新は `MainWindowPlaylistWorkspaceWpfTests.PlaylistImportDialog_FreezesCatalogUntilReopenedWhileStartupRefreshContinues` が分担。 |
| 最新URL再照合、型付き受付、一括処理、通信・必要出力中のP | [ExternalPlaylistImport](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.ExternalPlaylistImport.cs)、[受付契約](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistImportContracts.cs) | `PlaylistWorkspaceExternalSourceTests.TryStartPlaylistImport_*` が全除外、混在結果、Busy後の次明示要求、HTTP・BMT出力の実終端を確認。 |
| 成功・同URL・同名・失敗の集計、内蔵推薦の三方針 | [ExternalPlaylistImportQueueSummary](../../../BeMusicSeeker/ViewModels/Playlist/ExternalPlaylistImportQueue.cs) | [ExternalPlaylistImportQueueTests](../../../tests/BeMusicSeeker.Core.Tests/Playlist/ExternalPlaylistImportQueueTests.cs) が件数・対象URI、[PlaylistWorkspaceActionWorkflowTests（Core）](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistWorkspaceActionWorkflowTests.cs) / [PlaylistWorkspaceActionWorkflowTests（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/PlaylistWorkspaceActionWorkflowTests.cs) の `PlaylistWorkspaceRecommendedImport*` が実スコアからの三方針と準備前拒否を確認。 |
| ルートの右クリック入口、所有モーダル、終了時の閉鎖と後片付け | [MainWindow](../../../BeMusicSeeker/Views/MainWindow/MainWindow.cs)、[XAML](../../../BeMusicSeeker/Views/MainWindow/MainWindow.xaml) | [MainWindowPlaylistWorkspaceWpfTests](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/MainWindowPlaylistWorkspaceWpfTests.cs)。実ルートへのメニュー接続とそこからの所有者設定、独立ボタン撤去、閉鎖後の再表示と終了時の寿命を確認。`PlaylistImportDialog_StartedClosesBeforeWorkspaceImportFinishes` は開始後のHTTP・登録・出力の継続と、結果画面の応答前にPを解放することを確認。`PlaylistImport_Lr2OutputFailurePreservesCommittedDatabaseAndReleasesAdmissionBeforeWarningResponse` は実LR2出力失敗時の保存済みDBと非空の警告・集計を維持し、警告への応答前にPを解放することを確認。 |

## 関連資料

- [プレイリストの保存と更新](storage-and-export.md)
- [内蔵の難度推定表とリコメンド](local-recommendations.md)
- [beatoraja向けBMT出力](bmt-export.md)
- [ダイアログの表示境界](../ui/dialogs.md)
- [操作の競合ポリシー](../core/operation-concurrency-policy.md)
