# 操作の競合ポリシー

## 目的と適用範囲

公開コマンド、セル編集、設定ボタン、自動処理を含むアプリ内の操作を、共有する変更対象で分類します。各機能の仕様では受付の開始・拒否、受理済みの継続と終端について本書を参照します。

外部のLR2・beatoraja・利用者によるファイル変更はこの受付では排他しません。外部変更への防御、保存互換性、部分成功、計算の並列度は各機能の仕様に従います。

競合対策を新しく決める手順は[ワークフローと並行性](workflow-concurrency.md#競合対策を決める手順)に従います。

## 用語

[共通用語集](../glossary.md)の操作の受付、競合拒否、排他権、操作権限、終端を使います。

| 用語 | 意味 |
| --- | --- |
| L | ライブラリ変更の受付。ライブラリ・保留・推定・保守の変更と、元の譜面の状態を保護する譜面ビューア登録のコピーを対象とする。 |
| P | プレイリスト変更の受付。プレイリストの正本と、必要な管理出力の変更を対象とする。 |
| 論理的な受付 | 操作の実行責任を表す受付。短いモデルロック、DBトランザクション、ネイティブ資源の所有とは異なる。 |
| 生存中の権限 | 受理した操作が終端するまで有効な操作権限。解放すると、その権限から借用したものも無効になる。 |
| 受理済みの継続 | 受理した操作の一部として、同じ権限で続ける内部処理。新しい要求とは区別する。 |
| 見送り | 開始の時点で競合したため実行しない結果。競合拒否と同じく未受理であり、予約しない。 |

## 仕様

### 分類と並行可否

| 新しい要求 / 実行中 | L | P | L＋P |
| --- | --- | --- | --- |
| L | 競合拒否 | 非交差なら受理 | 競合拒否 |
| P | 非交差なら受理 | 競合拒否 | 競合拒否 |
| L＋P | 競合拒否 | 競合拒否 | 競合拒否 |
| 確定済みの入力の読取り | 継続可能 | 継続可能 | 継続可能 |

同じ領域の要求は、別の譜面・表が対象でも、待たずに競合拒否とします。通常の非交差のLとPは、スタンドアロンとLR2連携の両方で並行できます。

物理的なライブラリ変更の対象（再帰的な入力元・出力先・整理範囲）が、LR2の管理出力と交差する場合は、L＋Pです。交差の判定には、操作で捕捉した確定済みの設定の出力基点（通常・追加・ROOT）だけを使います。各表の出力先は単一名へ整形されて必ず基点の直下になるため、`song.db` や表の一覧は読みません。`song.db` を読めないことは交差の判定では検出せず、後続のDB処理の失敗として扱います。判定のために、設定ドラフト全体の別の保存状態は作りません。変更の確定後に行うLR2の局所同期は、実際に行を書き換える範囲だけで交差を判定し、Pを新たに取得せず、物理変更の前に取得したPを借用します（[局所同期の書込み範囲と管理出力の受付](../integration/lr2-song-db.md#局所同期の書込み範囲と管理出力の受付)）。

両方の受付が必要な要求は、副作用の前に両方を待たずに取得します。一部だけ取得して競合した場合は、取得した側を解放します。LとPのほかに第三の全体受付はありません。

#### 競合拒否と見送り

| 要求 | 開始時に競合した場合 |
| --- | --- |
| 通常の要求 | 未開始のまま競合拒否とする。 |
| 全体のLR2同期の新規の開始 | 未実行のまま見送る。 |
| 受理済みの継続・必須の更新 | 競合拒否・見送りにしない。生存中の権限の借用、または先行する操作の終端の待機で続ける（[受理済みの継続](#受理済みの継続)）。 |

競合拒否・見送りにした要求は、予約も自動の再実行もしません。次の明示的な要求を、新しい要求として扱います。一要求の中の複数の入力、成功した対象の集約、内部の上限付きの並列計算は、別の契約として維持します。

#### 明示要求の競合の案内

メニュー、ボタン、キー操作、セル編集、設定の操作、試聴の開始などの明示要求をL・Pの競合で拒否・見送りにした場合は、要求を受け付ける管理主体が副作用なしで `Warn_LibraryOperationBusy` を一回だけ表示します。タイトルバーなどで警告を閉じても案内済みです。

| 条件 | 案内と処理 |
| --- | --- |
| 確認ダイアログが受付より先 | 確認前に可否を検査し、使用中なら確認を出さずに警告する。検査は予約ではない。確認中に別の操作が先着して取得時に競合した場合も同じ警告を一回出す。 |
| 管理出力との交差でPを拒否 | Lと同じ警告。対象確定時の判定なので確認後に拒否することもある。 |
| 自分の管理主体が実行中 | 同じ警告。譜面URLセルでは、実取得の受付中の拒否と進捗対象の取得中のブラウザー起動拒否に適用し、警告表示中は重ねない（[URL取得の受付](../playlist/downloads.md#受付とuriの境界)）。 |
| 譜面ビューア登録の二重受付 | [専用の案内](#音声と独立した読取り)を使う。 |
| 背景処理、受理済みの継続、試聴の自然終了による次曲、終了要求中・受付閉鎖・ライブラリ未接続による不成立 | 警告しない。 |

呼出側で表示を分ける場合は受付拒否を成功・利用者取消・処理失敗と区別して返します。汎用エラー（`Msg_error_unexpected`）は実際の処理失敗に限り、受付拒否には使いません。何がLを保持しているかは案内の対象外です。

背景処理もLを非同期に取得するため、表示時の判定では押下時の競合は防げません。Lが不要な項目まで制限しないよう、Lの使用中というだけではメニューやボタンを無効にしません。物理変更中のメニューや起動中の操作の抑止は受付前の入力制御です。

#### 設定画面の未確定の候補

設定画面の未確定のBMS・LR2詳細の候補は、実操作の受付とは区別します。

- 候補の編集自体には、LとPの制限を加えません。
- 競合する別の編集へ切り替えるときは、対象範囲の名前を示して破棄を確認し、既存の画面の編集可否と、実処理の受付を再検査します。
- 実処理を伴う即時保存では、実際のLとPの受付と最終検証を通った採用点で、関係する候補だけを破棄します。
- 独立した導入先は、確認後の最終検証と同期項目の保存の間だけ、共通のLを待たずに取得します。Lの実行中は、非交差の導入先も拒否します。確認中はLを保持せず、Pも追加しません。
- BMS候補の破棄の確認だけを、既存の設定の担当の単一操作に渡します。取消、同値、不正な入力、受付の拒否では元の候補を保ち、新しい要求を予約しません。
- 稼働環境の変更は、破棄の案内と再起動の確認を一回にまとめます。Shellの先着の受付が拒否した場合も、候補を保ちます。
- 保存済みの媒体と、受理済みの処理の変更不能な入力は、破棄の対象に含めません。

操作ごとの範囲は[設定の候補切替](../runtime/settings.md#競合する候補の切替)を正本とします。

### 受付の開始・終端と権限

#### 取得の時点

形式の検査と、副作用のない選択・確認を終えて実行を確定したら、対象の解決、通信、コピーなどの準備より前に受付を取得します。確認の前から受付を保持する操作（管理データの撤去など）は、操作ごとの表に示します。確認の前の可否の検査と案内は[明示要求の競合の案内](#明示要求の競合の案内)に従います。

#### 保持する範囲

管理主体は入力の取得、計算、一括保存、必要な出力・参照の公開に同じ権限を使い、開始した全Taskと取消・失敗時の後片付けが実際に終わるまで保持します。通知の受理、`Running` 表示、スケジューラーの空き、世代の変化から完了を推測しません。短いロックとDB接続は論理的な受付と分け、`await` の前に解放します。

#### 受理済みの継続

内部の継続は、同じ管理主体の生存中の権限を明示的に借用します。

- 自己の受付の再取得や、自己の受付の空き待ちをしません。
- 解放済みの権限と、別の管理主体の権限は拒否します。

すでに受理した必須の更新（初期化・差分の入力の更新など）は、先行する操作の終端を非同期に待てます。新しい要求とは違い、競合拒否で捨てません。

標準構成のLとPは、[構成の寿命](architecture.md#構成が共有する管理主体)で共有します。ライブラリ・保存先・対象・終了状態は個別です。共有する受付を閉じる契機は[構成で共有する受付の閉鎖](../runtime/shutdown.md#構成で共有する受付の閉鎖)に従います。再構築の後にPが有効であることを、旧い保存先の対象が有効である根拠にしません。

#### 保留復元の失敗時の選択

必須初期化での保留復元の失敗に対する選択は、同じ生存中のLとPの中の、受理済みの継続です。

- DBトランザクションとモデルロックを解放してから、非同期に利用者の選択を待ちます。
- 再試行と明示的なリセットだけを、同じ権限で実行します。
- 終了が選ばれた場合は、親のLとP、排他、UIの抑止を解放してから、通常のCloseを要求します。初期化のTask自身から、終了の完了を待ちません。

詳細は[保留復元の失敗時選択](../runtime/startup.md#保留復元の失敗時選択)に従います。

### ライブラリ・保留・保守

| 操作と入口 | 受付と終端 | 継続・結果・機能仕様 |
| --- | --- | --- |
| 導入・ドロップ: [`PackageInstallWorkflowOwner`](../../../BeMusicSeeker/ViewModels/Install/PackageInstallWorkflowOwner.cs)<br>URL取得後の引渡し: [`PlaylistUrlAcquisition`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.PlaylistUrlAcquisition.cs) | L。副作用のある入力確保の前から推定・後段の導入・必要な同期・必須公開・入力回収の終端まで。実行中に追加された入力は未受理の競合拒否。 | 取込み時の直接推定と設定が有効な場合の後段導入は同じLを借用する。[ドロップ導入](../library/drop-install.md)、[導入先推定](../library/install-estimation.md)。確認: [対応表](#実装とテストの対応)の「導入→直接推定・後段導入・取消/例外・全Taskの合流」。 |
| 保留の登録・削除・手動推定: [`PendingPackageWorkflowOwner`](../../../BeMusicSeeker/ViewModels/Install/PendingPackageWorkflowOwner.cs)<br>目録: [`PackageCatalogWorkflowOwner`](../../../BeMusicSeeker/ViewModels/Install/PackageCatalogWorkflowOwner.cs) | L。取得・解放と実行中の追加入力の拒否は導入と同じ。目録の消去・削除は確認の前から保持する。 | 起動時に復元した保留は手動推定のみ。[保留目録の解除](../library/mutations.md#保留目録の解除と管理入力の回収)による管理入力の回収は同じLで再生停止・開始済みの読込みの合流を待ってから行う。 |
| 一時ファイルの手動削除: 詳細設定から [`PackageCatalogWorkflowOwner`](../../../BeMusicSeeker/ViewModels/Install/PackageCatalogWorkflowOwner.cs) | L。確認の前に待たずに取得し、再生停止と削除の終端まで保持する。競合時は案内一回で予約しない。設定操作の受付は外側で保持する。 | 結果の案内はLの解放後に一回。終了要求後は案内しない。[一時ファイルの手動削除](managed-temp-files.md#一時ファイルの手動削除)。 |
| [保留譜面の操作バー](../ui/table-view.md#保留譜面の操作バー)の推定・第一候補の設定・手動導入・クリアと、[第一候補の一括設定](../library/install-estimation.md#第一候補の一括設定)のメニュー | 一覧メニューと同じ保留操作のLと終端。変更活動中のクリックはUIで抑止する。 | 競合拒否後の予約・自動実行はせず、解放後の次のクリックを新しい要求とする。 |
| 重複結果の新規解析<br>[`RegularChartListOwner`](../../../BeMusicSeeker/ViewModels/ChartList/RegularChartListOwner.cs) | L。選択の受理前に待たずに取得し、解析・警告の確定と必要な通知の完了まで。競合時は有効な表示と検索を保ち予約しない。統合候補一覧のノードも同じ受付を使い、画面受付が現行の場合だけ一覧を構築・採用する。 | 完成結果の表示・進行中の解析の参照でLを新規取得しない。受理済みの変更の仕上げは同じ権限で更新抑制の解除前に開始し、親のL解放前に終える。行の構築・描画の終端とは独立。[重複ファイル](../library/duplicate-files.md#初回解析中の画面移動)。確認: [対応表](#実装とテストの対応)の「重複解析の新規のL受付、参照、内部の継続」。 |
| 譜面の削除、配置・フォルダの改名、難度、重複の除去・統合<br>譜面変更: [`SelectedChartMutationWorkflowOwner`](../../../BeMusicSeeker/ViewModels/ChartOperations/SelectedChartMutationWorkflowOwner.cs)、フォルダ改名: [`RegularChartListOwner`](../../../BeMusicSeeker/ViewModels/ChartList/RegularChartListOwner.cs)、重複の除去・統合: [`DuplicateMaintenanceWorkflowOwner`](../../../BeMusicSeeker/ViewModels/Maintenance/DuplicateMaintenanceWorkflowOwner.cs) | L。実際の対象の解決から、物理変更、一つの変更セッションでのDB・索引の反映、必要な公開、後片付けまで。管理出力と交差する場合だけL＋P。削除・移動・無効な拡張子への変更・フォルダの一括自動リネーム・重複の統合とハッシュ整理は、確認の前の対象の固定からLを保持する。 | 右クリックの譜面の削除は、物理処理の間だけ[進捗行からの取消](../library/mutations.md#削除の進捗と取消)を受け付け、反映と後片付けの終端までLを保持する。統合の確定後の必須保守へ、同じ生存中のLを渡す。明示した統合・ハッシュ整理では、成功後の自動選択のためのグループの準備も、現在の画面によらず親のLの中で完了する。先行して確定した事実と元の失敗を保持する。[ライブラリ変更](../library/mutations.md)、[ファイルとDBの整合性](../library/file-db-consistency.md)。確認: [対応表](#実装とテストの対応)の「実際のLの入口、通知・後片付け、予約なし」。 |
| 警告の無視: [`SelectedChartResourceHealthWorkflowOwner`](../../../BeMusicSeeker/ViewModels/ChartOperations/SelectedChartResourceHealthWorkflowOwner.cs)<br>解析失敗の登録の除去: [`ChartInfoParseFailureRemovalWorkflowOwner`](../../../BeMusicSeeker/ViewModels/Maintenance/ChartInfoParseFailureRemovalWorkflowOwner.cs)<br>ゼロノートの保守: [`ZeroNoteMaintenanceWorkflowOwner`](../../../BeMusicSeeker/ViewModels/Maintenance/ZeroNoteMaintenanceWorkflowOwner.cs)<br>譜面情報の保守 | L。操作の確定後から実際のモデル更新と必要な公開まで。 | 新しい要求を予約しない。[譜面情報](../library/chart-info.md)、[ライブラリ変更](../library/mutations.md)。確認: [対応表](#実装とテストの対応)の「実際のLの入口、通知・後片付け、予約なし」。 |
| 再検査（選択譜面・全譜面の再スキャン）、選択譜面の文字コード操作（指定・修正済みマーク・再判定）<br>[`ChartMaintenanceWorkflowOwner`](../../../BeMusicSeeker/ViewModels/Maintenance/ChartMaintenanceWorkflowOwner.cs) | L。全譜面のみ確認し、同じ管理主体が処理の起動前に待たずに取得する。入力再検査・保存・必須参照通知・取消の回収まで保持し、選択譜面では解放後に読込み失敗の案内を終えてから結果を返す。 | 再スキャンと文字コード操作は同時実行せず、いずれかの実行中や他の操作がLを保持中の要求は、副作用の前に拒否し、一回だけ警告して予約しない。取消・終了要求後・ライブラリの差替え・未接続は案内せず、失敗とも扱わない。確認: [対応表](#実装とテストの対応)の「実際のLの入口、通知・後片付け、予約なし」。 |
| 初期化・差分の必須入力の更新、譜面情報の読込み・補完解析・所持譜面の保守<br>初期化: [`BmsLibraryInitializationService`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Startup/BmsLibraryInitializationService.cs)、差分: [`FileDiffReloadWorkflowOwner`](../../../BeMusicSeeker/ViewModels/Startup/FileDiffReloadWorkflowOwner.cs)、必須保守: [`BMSLibrary.InstallableMaintenance`](../../../BeMusicSeeker/Models/Library/BMSLibrary.InstallableMaintenance.cs) | Lの受理済みの継続。入力変更と実際のTask・後片付けの終端まで。 | 必須更新は先行操作の終端を非同期に待てる。競合拒否で捨てず、任意の通信・表示の先行読込みと区別する。[起動](../runtime/startup.md)。確認: [対応表](#実装とテストの対応)の「設定・再構築・ScoreOnly・終了の実際の終端」。 |

**分裂配置の探索**（[`SplitPlacementSearchWorkflowOwner`](../../../BeMusicSeeker/ViewModels/Maintenance/SplitPlacementSearchWorkflowOwner.cs)）

利用者の選択と「再探索」は、有効な結果（`HasCurrentSplitPlacementGroups`）がない場合だけLを待たずに取得し、UIスレッド外の探索の終端まで保持します。進捗画面が先に閉じても解放せず、保持中にUIの完了を同期的に待ちません。L取得時の競合は警告一件、受付閉鎖時は案内なしで、どちらも未開始のまま予約・一覧変更・遷移をしません。

| 入口 | 有効な結果がある場合 | 探索した場合 |
| --- | --- | --- |
| ツリーのルート・グループ・フォルダ・統合候補一覧の選択、選択済みルートのクリック・Enter | Lが使用中・閉鎖済みでも受付・進捗・探索なしで一覧に遷移する。 | 成功・取消・失敗ともLの解放後に遷移する。統合候補一覧も同じ入口で専用の表（`DuplicateViewContext.ForCandidateList()`）を使う。 |
| 統合候補一覧の探索条件の「再探索」（`ResearchAsync`） | 入力中の条件に対する有効な結果があればLを取らず何も変えない。 | 成功時は適用し、L解放後に統合候補一覧へ一回遷移する。取消・失敗では適用中の条件・結果・入力値を保ち、遷移しない。 |

取消は案内せず、失敗は一回だけ報告します。取消要求後もモデルが結果を格納して戻れば成功です。失効だけで再探索せず、選択中の子の消失によるルートの自動再選択でもLを取らず使用中の案内を出しません。[ツリーと一覧](../library/split-placement.md#ツリーと一覧)、[探索条件の調整と再探索](../library/split-placement.md#探索条件の調整と再探索)。確認: [対応表](#実装とテストの対応)の「分裂配置の探索のL受付」。

**統合候補一覧と重複音源の操作**

以下はLを待たずに取得し、保持中にUIの完了を同期的に待ちません。対象0件ではLを取得しません。Lの競合時は警告一件、閉鎖時は案内なしで、未開始のまま状態を変えず予約しません。確認・整理の結果はLの解放後に案内します。

| 統合候補一覧の操作 | Lの範囲と処理 | 取消・失敗・結果 |
| --- | --- | --- |
| ツールバー・右クリックの[統合候補一覧の安全性確認](../library/duplicate-files.md#安全性確認)<br>[`DuplicateMergeVerificationWorkflowOwner`](../../../BeMusicSeeker/ViewModels/Maintenance/DuplicateMergeVerificationWorkflowOwner.cs) | 検査開始から結果の一括書込みまで。読取り専用で、ファイル・DB・カタログの変更、再生停止、P取得はない。競合時に検査・進捗を開始しない。 | 取消は処理中のグループを終えて止まり、未着手の結果とSELECTを保つ。確認中に状態表から消えたグループを除いて結果を書き込み、一件だけ案内する。入出力以外の予期しない例外は完了分の書込み・解放後に伝える。 |
| [統合候補一覧からの一括整理](../library/duplicate-files.md#統合候補一覧からの一括整理)（ツールバー）<br>[`DuplicateMaintenanceWorkflowOwner.OrganizeSelectedGroupsAsync`](../../../BeMusicSeeker/ViewModels/Maintenance/DuplicateMaintenanceWorkflowOwner.BatchOrganize.cs) | 確認の表示中からモデルの終端・重複結果の準備・更新抑制の解除まで。競合時は確認・再生停止・進捗・モデル呼出しなし。確認は一回だけ。表示中はモデルを呼ばず、ライブラリの書込みロック・DBトランザクションを持たない。 | キャンセル・閉じる・表示失敗は未開始で解放。承認後は取消可能な進捗画面内で再生停止、更新抑制、UIの文脈外でのモデル呼出しの順。取消時は処理中のグループを終えて止まる。物理処理後の確定・必須保守は取消不可。結果案内は一回。確定・反映・保守の失敗は単体統合と同じ報告を先に一回出す。 |

[分裂配置の統合候補一覧](../library/split-placement.md#統合候補一覧と一括整理)も同じ受付・手順を使い、次の点だけが異なります。

- 安全性確認は重複とは別のインスタンスで、分裂配置の全グループを対象と巻き込みの基準にします。
- 一括整理（`OrganizeSelectedSplitPlacementGroupsAsync`）の対象に未確認のグループがあれば、L取得前に一件だけ案内して終えます。受付取得・使用中の案内・確認・再生停止・モデル呼出し・探索はしません。
- モデルが結果を返し、適用中の条件で有効な分裂配置の結果がないときは、同じLと更新抑制の中で取消不可の再探索を行います。取消で停止した場合と操作全体を未適用で返した場合は含み、例外終了は除きます。重複結果は明示的に準備せず、探索失敗は重複結果の準備失敗と同じ経路で報告します。

| 重複音源の操作 | Lの範囲と処理 | 継続・結果 |
| --- | --- | --- |
| 探索: [`AudioDuplicateSearchWorkflowOwner`](../../../BeMusicSeeker/ViewModels/Maintenance/AudioDuplicateSearchWorkflowOwner.cs) | ツリーの選択、選択済みルートのクリック・Enterの時点で有効な結果（`HasCurrentAudioDuplicateFolders`）がない場合に取得し、UIスレッド外の探索の終端まで保持する。 | 解放後に一覧へ遷移する。有効な結果の表示は新規取得不要。取消は案内せず失敗は一回だけ報告する。 |
| 確認: [`AudioDuplicateVerificationWorkflowOwner`](../../../BeMusicSeeker/ViewModels/Maintenance/AudioDuplicateVerificationWorkflowOwner.cs) | 検査開始から結果の書込みまで。 | 読取り専用。再生停止・P取得なし。 |
| 整理: [`AudioDuplicateOrganizeWorkflowOwner`](../../../BeMusicSeeker/ViewModels/Maintenance/AudioDuplicateOrganizeWorkflowOwner.cs) | 未確認のフォルダが対象にあれば取得前に一件だけ案内して終了。それ以外は確認表示中からモデルの終端まで保持する。 | 承認後は取消可能な進捗画面内で再生を止め、UIの文脈外でモデルを呼ぶ。変更セッションは開かず、カタログ・DB・索引を変えない。 |

統合候補一覧からの一括整理と重複音源の整理では、管理出力の保護（P）をモデルが全フォルダの和集合で一回取得します。取得できなければ操作全体を未適用で返します。[重複音源の確認と整理](../library/audio-duplicates.md)。確認: [対応表](#実装とテストの対応)の「重複音源の探索・確認・整理のL受付」。

#### 推定の取消と失敗

推定が取り消された場合や、最初の評価で例外が起きた場合は、まだ適用していない兄弟の結果を以後適用せず、保留に残します。以前に適用した結果と確定済みの導入は保持し、開始したすべてのTaskの合流、`SEARCHING` の解除、後片付けを待ちます。候補の分類、先行成功の一時反映、単一候補の並列度と一括の外側の並列は、[導入先推定](../library/install-estimation.md)の保証です。

#### 物理対象が後で確定する取り込み

物理対象が、入力の展開や候補の計算の後に確定する取り込みでは、入口からLを保持し、Pは対象が分かった時点で追加します。

| 状況 | Pの扱い |
| --- | --- |
| 対象が初めから分かる物理変更 | 停止の前にPを取得する。設定などで最初のL＋Pの取得に失敗した場合は、操作全体を未開始とする。 |
| 自動導入の候補から実際の移動先が確定した（`MovePackageFilesForInstallSession` へ渡す範囲が分かった） | 停止・移動・削除・管理DBの出力より先に、Pを取得する。 |
| 自動推定の後の導入 | 初期の検出単位の実際の入力元・出力先・親の片付け範囲で、候補ごとに追加のPを確認する。 |
| 純粋な推定 | 物理的な作用を伴わないため、Pを追加しない。 |

Pが競合拒否となり交差する対象は、部分結果の未処理（自動推定の後の導入では、未開始の保留）として残し、先行する非交差の確定事実を保持します。許可された候補は、同じLで一つの後段のバッチへ渡し、書込みの前に再生の停止を待ちます。取得した追加のPは、必要な局所同期・公開・入力の回収まで保持します。競合した対象の予約や自動の再実行はしません。

### プレイリストと必要出力

#### 一覧セルの編集

一覧セルの編集は、P（詳細・表の属性）またはL（譜面のフォルダ名・保留の導入先。第一候補の一括設定を含む）を、現在の表示への必要な確定値の反映と、編集の後片付けの実際のTaskの終端まで保持します。

- 短いモデルの保護・抑制・変更活動の終了を、論理的な受付の解放と同一視しません。
- 必要な表示の後の独立した並べ替えと全体の再構築は、受付を延ばす理由にしません。取消・古い要求・競合拒否の既存の分類を保ちます。

保証の分担は[一覧セル編集](../ui/table-view.md#実装とテストの対応)を参照します。

#### プロパティと一括編集の準備

| 段階 | Pの取得・解放と検証 |
| --- | --- |
| 既存・新規のプロパティと一括編集の準備 | Pを待たずに取得。旧い選択を同じIDで解決し、初期値・セッション・画面用ViewModelを作る間は `await` をまたいで保持する。空・解決不能は全体を拒否し、重複する現行対象はまとめる。 |
| 準備の成功・失効・例外 | `ShowWindowAsync` の前に解放する。表示中は別のP操作を許すため保存時に現行性を検証する。一覧セルの保存では取得済みのPを借用し、再取得しない。 |
| 一括の六操作 | Pの取得・借用後、差分抽出・属性変更・通信より前に、全対象の保存先と正本の参照が開始時と同じか検証する。失効、同じIDの別参照、別の保存先が一件でもあれば、無変更の対象でも全体を拒否してDB・管理出力・入力を保つ。 |

外部属性の初期化での取得失敗・空の属性・出力競合などによる対象別の除外と、起動時の外部同期の予約・スケジューラーは維持します。

| 操作と入口 | 分類と開始・終端 | 継続・結果・機能仕様 |
| --- | --- | --- |
| 新規作成・既存プロパティの保存、詳細セル、フラグ、順序、項目の追加・削除、表の削除<br>プロパティ保存: [`PlaylistPropertySaveService`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistPropertySaveService.cs)、詳細セル: [`DetailEditing`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.DetailEditing.cs)、フラグ: [`PlaylistSummaryBulkEdit`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.PlaylistSummaryBulkEdit.cs)、保存の並べ順: [`PlaylistSummaryBmtSortCoordinator`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistSummaryBmtSortCoordinator.cs)、項目変更: [`Mutations`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.Mutations.cs)、表の削除: [`PlaylistRemovalWorkflowOwner`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistRemovalWorkflowOwner.cs) | P。対象の解決の前から、正本DB、一括のLR2・BMT出力、必要な参照・表示の公開と後片付けまで。 | 新規のドラフトは保存まで正本の外。既存のドラフトは、元の保存先・対象と、編集開始時の保存対象の値を受付時に一度確認し、退役または値が変更されていれば拒否する。同名やURLへの読替え、後からの予約、再適用はしない。[保存と出力](../playlist/storage-and-export.md)、[プロパティ](../ui/playlist-properties.md)。 |
| 共通の選択からの外部表・内蔵表・URI/JSONの登録、beatoraja Table URLの取込み、外部の再同期<br>登録: [`ExternalPlaylistImport`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.ExternalPlaylistImport.cs)、beatoraja: [`BeatorajaTableUrlImport`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.BeatorajaTableUrlImport.cs)、外部同期: [`ExternalPlaylistSync`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.ExternalPlaylistSync.cs) | P。入力の検証の後、登録済みURLの最終照合・通信・解析の前から、複数対象の一括登録、必要な出力・公開まで。 | 取込みが競合拒否の場合は、選択を保持して拒否し、次の明示的な要求だけを受ける。任意の起動時の同期は、新規に待たずにPを取得し、競合したら見送る。親の必須の同期は、生存中のPを借用する。先入れ先出しの追加と、取得後の再捕捉はしない。有限の一要求の中での、成功・同じURL・同名・失敗の集約は維持する。[取込み](../playlist/import.md)、[URL取込み](../playlist/table-url-import.md)、[保存と出力](../playlist/storage-and-export.md)。 |
| 表一覧の再読込み、必須の項目読込み・出力の修復<br>再読込み: [`PlaylistTablesReloadWorkflowOwner`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistTablesReloadWorkflowOwner.cs)、初期化・項目読込みの継続: [`BMSPlaylist.InitializeAsync`](../../../BeMusicSeeker/Models/Playlist/BMSPlaylist.cs) | P。親の初期化・再読込みの直接のTaskとして、必要な更新・出力・公開まで。 | 同期的な通知から別の予約へ流さない。任意の表示キャッシュ・オンラインの準備を、親の完了条件へ加えない。[起動](../runtime/startup.md)、[保存と出力](../playlist/storage-and-export.md)。 |
| LR2管理表の部分反映、BMTの生成・削除・Table URLの反映<br>LR2の部分反映: [`BMSPlaylist`](../../../BeMusicSeeker/Models/Playlist/BMSPlaylist.cs)、BMTの実出力: [`PlaylistBmtOutputOwner`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Playlist/PlaylistBmtOutputOwner.cs)、変更元の必須出力の待機: [`PlaylistWorkspaceViewModel`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.cs) | P。変更元と同じ権限で、実際の出力と失敗通知まで。 | 同期的な `BMSPlaylist` の中核は有限の変更事実を返し、機能の管理主体が実際の出力をawaitする。部分集合の出力で、全量の古い出力の片付けをしない。[LR2カスタムフォルダ](../playlist/lr2-custom-folders.md)、[BMT出力](../playlist/bmt-export.md)。 |

以上の確認は[対応表](#実装とテストの対応)の「Pの通信前の取得、有限のバッチ、ドラフト、保存後の出力・公開の失敗」に示します。

#### 再同期の前の編集

再同期の前の古い詳細行から届く編集は、同じ永続ID・ハッシュ・題名などを持っていても、最新の項目へ読み替えて保存しません。Pの取得後に元の表・項目の参照を確認して拒否し、現行のDBと表示を維持して、最新の行からの再操作を案内します。通常の閲覧用の参照の更新と、最新の行からの新しい編集は維持します。

#### 保存後の出力・公開の失敗

DB確定後の出力・公開の失敗は、確定したDBを保持する部分失敗です。失敗をログだけの成功に変えず、次を維持します。

- 未変更の出力の省略、manifestの互換、管理外のファイル、生成の並列と準備資源の再利用。
- 出力用のハッシュの補完は、確定済みの読取りモデルを使い、Lを取らない。
- 進行中の管理配置の移行では、準備済みの旧い出力先と新しい出力先を、実際の終端まで保護する。
- 新しい配置の確定後に旧い出力先の削除が失敗した場合は、新しい配置、残余、元の警告を保つ。次の日常の処理は新しい配置を使い、旧い出力先の片付けを再開しない。過去の全残余の永久的な履歴は持たない。

### 設定・全体操作・終了

#### 設定画面の操作の受付

設定から明示する非同期の実操作は、設定のViewModelが同時に一件だけ受け付けます。競合時はファイル選択・確認の前に拒否し、画面の無効表示と実際の入口を揃えます。受理後は設定の受付を取り直さず、必要なL・Pの受付と最終検査に進みます。無関係な同期項目の保存、ページ移動、自動の音声列挙・能力照会はこの単一受付に含めません。

設定画面を閉じても、受理済みの入力・Task・操作制限は設定の担当が保持します。通常の閉鎖後も手動同期前の自動閉鎖後も、ShellはそのTaskに直接合流します。

| 操作 | 設定画面の閉鎖と再表示 |
| --- | --- |
| 通常の実操作・明示した音声テスト | 実行中もClose・Escと再表示を許し、未確定の候補だけを破棄する。 |
| 再起動・復元・撤去 | 必須の終端まで通常の閉鎖を保留する。 |
| 初回の利用開始 | 読取り専用の準備と確認を終えて初期化を始めると決めた時点（最初の書込み前）で閉じる。必須の終端まで画面なしで続行し、再表示を受け付けない。 |

[設定の補助操作](../runtime/settings.md#補助操作の対象受付閉鎖)は確定した環境を使います。候補破棄の承認は受付ではありません。手動LR2同期・履歴スキーマの変更はL＋P、Table URLの取込みはPを取得し、最終検査を通った後にだけ関係する候補を戻します。競合時は候補と画面を保ち、予約・自動再実行をしません。

| 操作と入口 | 分類と開始・終端 | 継続・結果・機能仕様 |
| --- | --- | --- |
| 通常の設定項目、局所の候補の編集・取消、再生方式・レコードなどの同期的な局所確定 | LとPは不要。成立した通常項目は即時公開し、非同期で保存する。保存成功が確定条件の項目は対象を限定して保存し、成功後に公開する。 | 別のセクションの候補を混ぜない。通知や処理待ちの最中も、無関係な通常項目と独立した同期確定を受け付ける。音声テストと環境の開始・再起動の制約は維持する。[設定](../runtime/settings.md)。 |
| BMS一覧の局所確定、スコア取得元の有効な選択 | ライブラリに依存する処理の保存前から、必要な継続まで、L＋P。BMSは最終の一覧を一回、スコアはスコアだけを処理する。 | 競合拒否では保存・実処理を0として候補を保持する。実処理・後片付け、親の受付の解放、必須のUI・通知の実際の終端までを、同じ設定のViewModelが、受理済みの要求とTaskとして所有する。通常のClose・Escと再表示でも、この所有と操作制限を継続する。 |
| BMTの局所確定、同値の全表の再更新 | 準備・保存の前から、全表の投影、URLの切替、今回の旧い出力先の整理までP。通常項目には昇格させない。 | 最新の入力の再保存と強制投影を許容し、過去の成功した段階は保持しない。既存の担当を使い、管理外のデータとDBの元のハッシュを保つ。 |
| beatorajaのルート・プレイヤー・派生パスの有効な選択 | 必要なスコア・BMTの更新の準備・保存の前から、L＋P。既存の担当で、スコアだけの更新、旧新のBMTとURLの反映を、同じ操作として待つ。 | 保存済みのBMT方針を使い、未確定の候補を混ぜない。同じ操作の旧新の入力は終端まで保持し、次の変更は最新の入力から処理する。BMTが失敗しても、採用済みのルートに必要なスコアの処理を回収する。再起動しない。通常起動の準備から必須UIの終端までは受け付けない。[beatorajaの局所反映](../runtime/settings.md#beatorajaの局所反映)。 |
| 出力先の明示選択、追加・削除・改名 | 保存の前から、設定・検索ルート・表ヘッダーDBの保存、公開・生成・今回の旧い出力先の整理の終端まで、L＋P。 | 捕捉した今回の入力を終端まで使い、次の明示操作は最新の入力を再保存・再生成する。旧い出力先の整理の失敗だけで、次の設定変更を制限しない。通常型が使う追加先の名前と配置定義が一致しない場合は、該当する表の出力を止め、通常の出力先へ読み替えない。ROOT型は追加先の名前を使わず、ROOT出力を続ける。 |
| 稼働中のモード・LR2パスの反映と再起動 | [通常項目の保存](../runtime/shutdown.md#終了時の設定保存)を待ち、先着の受付と必要なL＋Pを通し、モードとLR2の組だけを保存する。個別のDB・XMLは詳細欄でまとめて確定する。 | モードの保存は最新の確定LR2パスが未設定・不正でも許す。ルート選択・詳細パスの組の確定、利用開始の必須検証は維持する。確認取消では保存値に戻す。再起動の受理後はCloseと合流の後に後継を起動する。 |
| 初回の明示的な開始 | 確定済みの必須設定で一回だけ初期化する。下記の親のL＋P解放後も必須UIの公開と初回完了まで操作抑止・設定操作の単一受付を保つ。 | 閉鎖後に成功以外（終了要求を除く）で終われば通常起動と同じ案内を一回出す。受付の解放後に設定画面を開き直して再試行できる。 |
| 起動と全再初期化の必須手続き<br>[`StartupLibraryInitializationWorkflowOwner`](../../../BeMusicSeeker/ViewModels/Startup/StartupLibraryInitializationWorkflowOwner.cs) | 事前判断後から、必須出力・必要な起動時LR2全体同期・開始した全Task・後片付けの終端まで親のL＋P。初回の環境設定から始める場合は同じ管理主体の権限を借用する。 | 通常起動・初回設定からの起動・Allとも、親の解放、受付外の必須UIのTask、初回・成功の公開と解禁の順。通常起動の準備から必須UIの終端までは重複した開始と環境の反映を拒否する。任意の登録は解禁後に閉鎖して開始し、外部同期は通信前に新規のPを取得する。読取り・解析の並列性と正本の変更順序は別。[起動](../runtime/startup.md)。 |
| Allの再初期化、全体の復元、履歴スキーマの変更<br>再初期化: [`MainWindowViewModel.InitializeAsync`](../../../BeMusicSeeker/ViewModels/MainWindow/MainWindowViewModel.cs)、復元: [`PlaylistRestore`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.PlaylistRestore.cs)、スキーマ: [`SettingsDialogViewModel`](../../../BeMusicSeeker/ViewModels/Settings/SettingsDialogViewModel.cs) | L＋P。変更の開始前から、新しい保存先の必須の初期化・公開、必要な出力・後片付けまで。 | 短いDB・スキーマの保護は別に維持する。終了が必要な操作は、自己の排他を待つ構成にしない。[起動](../runtime/startup.md)、[保存と出力](../playlist/storage-and-export.md)、[終了](../runtime/shutdown.md)。確認: [対応表](#実装とテストの対応)の「設定・再構築・ScoreOnly・終了の実際の終端」。 |
| 全体のLR2同期（起動時・設定画面の強制再同期）<br>[`Lr2SongDbSyncWorkflowOwner`](../../../BeMusicSeeker/ViewModels/Lr2/Lr2SongDbSyncWorkflowOwner.cs) から [`Lr2SongDbSyncRequestCoordinator.QueueAsync`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Lr2/Lr2SongDbSyncRequestCoordinator.cs) | L＋P。起動時は親の生存中のLとPを借用する。強制再同期は、設定入力の捕捉・`Running` の公開・準備の前に、ワークフローの管理主体がLとPを待たずに取得して同期へ渡す。競合したら未実行のまま見送って[案内](#明示要求の競合の案内)する。設定画面は閉じず、候補も戻さない。 | 開始後は同じ権限で、実際の作業と保存・後片付けを直接待つ。内側でスケジューラーの枠や第二の受付を待たない。[LR2楽曲DB](../integration/lr2-song-db.md)。確認は[対応表](#実装とテストの対応)の「共通の規則、生存中・失効・別の管理主体、通常のLとP、交差・両取得」を参照。 |
| 管理データの撤去 | 確認までL＋P。通常のShellの終了要求を受理して、要求元のLとP・設定操作のTaskを解放する。 | Close・モード・更新と同じUI Dispatcher上の先着判定。全実処理の終端の後に、撤去と成否の通知を行い、失敗時も終了する。自己の受付を待つ循環は作らない。[終了](../runtime/shutdown.md)、[設定](../runtime/settings.md)。 |
| 通常のClose、モードの再起動、更新適用のための終了<br>[`MainWindow.OnClosing`](../../../BeMusicSeeker/Views/MainWindow/MainWindow.cs) から [`ShellShutdownWorkflowOwner`](../../../BeMusicSeeker/ViewModels/MainWindow/ShellShutdownWorkflowOwner.cs) | 新規の受付を閉じ、規定の取消の後に、受理済みのすべてのLとP・音声・DB・後片付けの実際の終端を待つ。 | 共有する受付の閉鎖の時機と、閉鎖後も保持する継続は[構成で共有する受付の閉鎖](../runtime/shutdown.md#構成で共有する受付の閉鎖)に従う。Closeを競合拒否で放置しない。終了要求の通知だけを、UIのClosedや実際の終端として扱わない。[終了](../runtime/shutdown.md)。確認: [対応表](#実装とテストの対応)の「設定・再構築・ScoreOnly・終了の実際の終端」。 |

#### LR2の閏年バグの修復の確認

通常起動、設定の明示的な初回開始、公開されている `Initialize` / `Reinitialize` での[LR2の閏年（2/29）バグの修復](../runtime/startup.md#lr2閏年日時修復の判断と終端通知)は、次の受付順に従います。

1. 設定検証・未設定の案内後、既に競合する場合は候補の確認・保存・修復を始めません。
2. L＋Pの取得前に修復候補を読み、予約せずに確認します。設定適用時も保存前に確認します。
3. L＋Pを待たずに取得します。他の操作が先着したら副作用の前に拒否し、次の明示要求で候補を捕捉し直します。
4. 承認対象の再検証、修復、通常の初期化、開始済みTaskの後片付けを同じL＋Pで行います。終端の警告・失敗は両受付、書込みの保護、DBトランザクションの解放後に通知します。

#### ディレクトリ前処理の警告

専用のディレクトリ前処理の警告は、未実行の失敗を確定し、開始したすべてのTaskと後片付けを回収した後に、LとPを続けて解放してから提示します。警告自体では、設定の変更・必要な出力・参照の公開を行わず、提示後の新しい明示的な要求を受け付けます。必要な出力や後片付けの途中で受付を解放する例外ではありません。

#### スコアの確定と設定の公開

スコアの確定は、最新の受理済みの入力だけを保存・読込みし、過去の読込みの失敗による予約や入力の固定を持ちません。実処理と後片付けの後に親のLとPを解放しても、必須UIと失敗通知の実際の終端までは、同じ設定操作のTaskを所有します。過去の失敗だけを理由に、次のスコアの入力・LR2環境の確定・復元を拒否しません。[beatorajaの局所反映](../runtime/settings.md#beatorajaの局所反映)に従います。

保存・適用済みの配置は、設定の永続化の段階が正常に完了したときに公開します。部分保存や確定後の失敗の扱いは[設定](../runtime/settings.md)に従います。一操作で必要な小さい設定の入力を捕捉して、非同期の準備へ明示的に渡します。次の明示的な操作は、新しい入力を捕捉します。

### 音声と独立した読取り

| 操作と入口 | 分類・寿命・理由 | 継続・結果・機能仕様 |
| --- | --- | --- |
| 新規の試聴・Next<br>[`PlaybackPanelViewModel`](../../../BeMusicSeeker/ViewModels/Playback/PlaybackPanelViewModel.cs) | 譜面ビューア登録のコピー中は通常の試聴と別窓起動を受理し、内蔵での一時配置を伴う試聴はLの競合で拒否する。ほかのLの実行中は通常の試聴も競合拒否。競合した明示的な開始（再生ボタン、行の起動、前へ・次へ）は[案内](#明示要求の競合の案内)し、競合した自然次曲は案内せずに止める。通常の試聴同士の既存の受理と順次実行は維持する。 | プレイヤーの開始・保留のコピーの前に判定する。変更の側は、必要な受理済みの準備・停止・回収を待つ。停止は競合拒否にしない。推定の開始だけで通常の再生を止めない。[音声](../runtime/audio.md)。確認: [対応表](#実装とテストの対応)の「一時試聴の受付・回収」「譜面ビューア登録の二重受付、コピーとライブラリ変更の相互拒否、コピー中の試聴」。 |
| 譜面ビューア登録のコピー<br>[`ScoreViewerRegistrationWorkflowOwner`](../../../BeMusicSeeker/ViewModels/ChartOperations/ScoreViewerRegistrationWorkflowOwner.cs)、[`ChartFileOperationSynchronizer.TryEnterScoreViewerCopy`](../../../BeMusicSeeker/Models/BmsLibraryInternal/ChartFileOperationSynchronizer.cs) | パスのある候補の実在確認より前にLを待たずに取得し、コピーの実終端まで保持する。導入・移動・削除など、同じLを使う変更と相互に競合する。登録の照会・確認・送信ではLもPも保持しない。 | Lの競合は[共通の案内](#明示要求の競合の案内)を一回行い、元パスに触れずに要求を終える。コピーが終われば、照会・確認・送信の途中でもライブラリ変更を受け付けられる。[外部起動](../ui/external-launch.md#譜面ビューアの項目と登録結果の通知)、[一時ファイル](managed-temp-files.md#譜面ビューア登録の一時コピー)。 |
| 譜面ビューア登録の操作全体とパスのない単一行の「開く」<br>[`ScoreViewerRegistrationWorkflowOwner`](../../../BeMusicSeeker/ViewModels/ChartOperations/ScoreViewerRegistrationWorkflowOwner.cs) | 右クリックと[表示譜面の一括登録](../ui/external-launch.md#表示譜面の一括登録)の受付を共有し、入口から後片付けまで同時に一操作を受け付ける。実行中の新しい登録要求は専用の `Warn_ScoreViewerRegistrationBusy` を一回案内し、予約しない。パスのない単一行をMD5で開く操作は登録の受付・L・Pを使わない。 | [外部起動](../ui/external-launch.md#譜面ビューアの項目と登録結果の通知)、[進捗と中断](../runtime/progress.md#譜面ビューア登録の進捗と中断)、[終了](../runtime/shutdown.md#終了準備で待つもの)。 |
| 一時コピーの試聴、音声変換<br>一時試聴: [`PlaybackPanelViewModel`](../../../BeMusicSeeker/ViewModels/Playback/PlaybackPanelViewModel.cs)、変換: [`SelectedChartAudioConversionWorkflowOwner`](../../../BeMusicSeeker/ViewModels/ChartOperations/SelectedChartAudioConversionWorkflowOwner.cs) | L。内蔵の一時試聴は、候補の解決の後、その候補に関してセッション・世代・選択・表示を変更する前に待たずに取得し、コピー・開始の境界・保持時間・全回収・元の名前の復元の試行まで保持する。変換は、入力の利用から、エンコーダー・セッション・ネイティブの実際の解放まで保持する。 | 一時試聴の拒否では、その候補の開始を予約しない。再生状態と表示の扱いは[再生パネル](../ui/playback-panel.md#一時配置と受付の拒否)に従う。[音声](../runtime/audio.md)、[一時ファイル](managed-temp-files.md)。確認: [対応表](#実装とテストの対応)の「一時試聴の受付・回収」と「URLの一時領域・JSON・音声ネイティブの実寿命」。 |
| [WAV・OGG検査詳細の準備](../library/duplicate-audio-details.md) | 元音源・元譜面の読取りと合成ではLを待たず取得し、音声準備の実終端まで保持する。診断の閲覧、作成済みPCMの波形・試聴ではLは不要。 | 通常の音声や変更を自動で止めない。音声の受付と所有は既存のネイティブ境界を共用する。同一グループの素材選択は曲の準備・試聴を中断せず、解放後に最新の一組だけを読む。素材の明示試聴は再生中の曲から切り替える。取消・閉鎖後も開始済みの処理と資源を回収する。 |
| 譜面URLのダウンロード<br>[`PlaylistUrlAcquisition`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.PlaylistUrlAcquisition.cs) | 変更不能な入力の確保であり、Pは不要。一括取り込みは開始時の設定に従って取得と検査を並行し、採用した入力を一度にLの導入へ渡す。 | 取消時は新規取得を止め、開始済みの実作業を待ち、採用確定分を渡す。競合拒否は予約しない。取得の成功と、導入の受理・確定を、別に報告する。未受理のアプリ所有の一時領域は取得側が回収を待ち、受理済みの入力は導入の実際の終端まで保持する。持込み・利用者指定の保存物は削除しない。[URL取得](../playlist/downloads.md)。確認: [対応表](#実装とテストの対応)の「URLの一時領域・JSON・音声ネイティブの実寿命」。 |
| 選択行・表のBMS自動収集<br>[収集の受付](../../../BeMusicSeeker/ViewModels/Install/PackageInstallWorkflowOwner.PlaylistCollection.cs) | 確認前にLの空きを調べる。承諾後、L、LR2連携時は続けてPを待たずに取得する。Pに物理パスは不要。現在の所持の再判定、通信、検査、各段階の局所反映・必要な公開、管理入力の回収まで同じ受付を保持する。 | 先着操作と競合した要求は未開始のまま警告を一回表示し、予約せず終了する。閉鎖・終了・未接続では案内せず終了する。受理後は最初の通信前に一回だけ再生を停止する。利用者取消は新規探索・通信と先行適用を止め、実作業の合流後に同じ受付で取得済み入力を最終適用する。最終検査・適用は終了要求で中断できる。終了・操作失敗が先なら最終受付を開始せず、開始済みの作業と管理入力の回収を待って確定事実を保持する。操作の案内・結果は受付解放後に配送する。[自動収集](../playlist/downloads.md#選択したbmsの自動収集)。 |
| JSON出力、SQLバックアップ<br>JSON: [`PlaylistExport`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.PlaylistExport.cs)、バックアップ: [`PlaylistBackup`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.PlaylistBackup.cs) | 整合した読取り。JSONは出力値だけを加工し、Data_urlを書き換えない。 | [保存と出力](../playlist/storage-and-export.md)。確認: [対応表](#実装とテストの対応)の「URLの一時領域・JSON・音声ネイティブの実寿命」。 |
| 閲覧・検索・表示の並べ替え・選択、設定の閲覧・編集・取消、項目の表示用の読込み、URLの補完、先行読込み<br>表示・選択: [`RegularChartListOwner`](../../../BeMusicSeeker/ViewModels/ChartList/RegularChartListOwner.cs)、設定の編集: [`SettingsDialogViewModel`](../../../BeMusicSeeker/ViewModels/Settings/SettingsDialogViewModel.cs)、派生表示: [`PlaylistWorkspaceViewModel`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.cs) | 確定済みの入力と派生キャッシュを使う、独立した処理。 | 独立した表示世代・対象の識別・ネイティブと読取りの寿命は維持する。正本の更新が必要なら、対応する領域へ分類し直す。[データと索引](data-and-indexes.md)、[画面](../ui/README.md)。確認: 各機能の既存テストが、独立した表示キャッシュの失効・再接続・現行性を維持する。 |
| プレイリスト詳細の未所持行の本体候補の構築・表示・フォルダを開く操作<br>[`CatalogOwnedCollectionOwner.BaseCandidates`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Catalog/CatalogOwnedCollectionOwner.BaseCandidates.cs)、[`PlaylistWorkspaceViewModel`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.cs) | 所持譜面の現在値から作る読取り専用の目印で、L・Pの受付や排他、Busyはない。索引の構築完了・所持譜面の変更後に `BASE` の表示・並べ替え・絞込みが画面に配送した索引へ収束すればよい。各行の時機、カタログ版との一致、開いたメニューやツールチップの追従は保証しない。フォルダを開く時は実ファイルを使う。 | 起動後の索引準備で構築し、取消時は未構築。書込みだけを集合排他で直列化する。詳細の構築・表示の排他内で、ライブラリ変更と同じUI配送で索引の更新と元集合の照合を行う。並びに使う判定は元行が持ち、行の差替えで局所更新する。保持するのは画面に配送した索引と元集合が照合した索引への参照だけ。確定結果のスナップショットへの共有、版番号・履歴・再試行はない。[競合対策を決める手順](workflow-concurrency.md#競合対策を決める手順)、[未所持行の本体候補](../playlist/base-candidates.md)。 |
| 譜面プロパティの明示的な表示<br>[`ChartPropertiesViewModel`](../../../BeMusicSeeker/ViewModels/ChartOperations/ChartPropertiesViewModel.cs)、[`ChartResourceDiagnosticsService`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Resources/ChartResourceDiagnosticsService.cs) | L・P不要の独立した読取り。毎回別の窓を開き、複数表示と読取り中のメイン操作を許す。捕捉した単一ファイルとその後の存在確認を示し、進行中の変更・外部更新との原子的な整合や、表示後の選択・ファイル変更への追従は求めない。取得・解析の失敗は画面内で扱う。 | メインの終了受付で全窓を閉じて新規受付を止め、個別に閉じた窓も含む読取りTaskの終端を最終終了前に待つ。通常の失敗を回収し、閉鎖後は反映しない。[譜面プロパティ](../ui/chart-properties.md)。確認: `ChartPropertiesViewModelTests` / `ChartResourceDiagnosticsTests`。メニュー・管理・MainWindowの終了は同機能の対応表、L・Pを取得しないことは静的に確認する。 |
| 外部リンク・Explorer・外部プレイヤー、順位キャッシュ、音声一覧の取得・能力照会・デバイステスト<br>外部起動: [`MainWindowViewModel`](../../../BeMusicSeeker/ViewModels/MainWindow/MainWindowViewModel.cs)、音声の照会・テスト: [`SettingsDialogViewModel`](../../../BeMusicSeeker/ViewModels/Settings/SettingsDialogViewModel.cs) | 外部の起動と候補の取得を、LとPの変更に含めない。独立した音声セッションの既存の所有と終了待ちを維持する。 | 設定の一覧の列挙はLとPを取得せず、列挙のTaskの実際の終端まで、能力照会と明示的なテストを開始しない。他の設定の編集・保存・取消・通常の閉鎖は継続でき、表示が失効した後も、音声の管理主体の完了のTaskを既存の終了経路で待つ。通信や外部プロセスとの全競合を、確認済みとは扱わない。[音声](../runtime/audio.md)、[外部連携](../integration/README.md)。確認: 各機能の既存テストが、独立した表示キャッシュの失効・再接続・現行性を維持する。 |

### 新機能・変更時の手順

1. 実装の前に、本番の入口と、読む・変える共有物を、既存の操作群へ対応付けます。
2. 新しい分類や例外が必要なら、利用上必要な並行性を[競合対策を決める手順](workflow-concurrency.md#競合対策を決める手順)で判断し、未確定事項は利用者へ確認します。
3. 開始・終端・競合拒否・継続の期待は本書で確定し、機能仕様には固有の処理だけを書きます。
4. 保証は、既存の小さい受付の検証、各入口への実際の接続、代表的な横断効果で分担します。操作の全組合せや行数に対応するテストは増やしません。
5. 同じ変更で、本書、機能仕様からの参照、実装・検証の対応を更新します。調査履歴や、重複した競合の台帳は残しません。

## 実装とテストの対応

各入口の分類と権限の転送は、本番の接続の静的な確認も分担します。テストで同じ内部の処理順を再生成して判定せず、実際の受理、副作用、保存した事実、すべての実際の終端を観測します。

| 保証・境界 | 実装 | 検証・確認の分担 |
| --- | --- | --- |
| 独立した導入先の短いLと、明示的な再操作 | [`SettingsDialogViewModel`](../../../BeMusicSeeker/ViewModels/Settings/SettingsDialogViewModel.cs) | `SettingDialogCandidateSwitchTests.IndependentInstallSelection_*` / `ConflictingBmsCandidates_SwitchOnlyAfterValidAcceptedOperation` が、実際のLの最中の拒否、確認中の先着、保存区間、候補の保持を確認する。コンパイル済みの代表ケースが、元の表示と次の明示的な選択を確認する。通常の保存と、Pや別のWindowの既存の許可を保持する。 |
| BMTの準備・採用・URL・整理と、ルートの後の必要なスコアの回収 | [`SettingsDialogViewModel`](../../../BeMusicSeeker/ViewModels/Settings/SettingsDialogViewModel.Confirmation.cs)、[`PlaylistBmtOutputOwner`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Playlist/PlaylistBmtOutputOwner.cs) | `SettingDialogEditCompletionTests.BmtSettingsAdoption_PreservesAdoptedMediaAndAllowsCurrentNextInput` が採用前後の実際の媒体を、`SettingsDialogBehaviorTests.BeatorajaRootConfirmation_BmtFailureStillAwaitsScoresAndRequiredUi` が、親のLとPの中のスコアと、解放後の必須UI・設定のTaskを確認する。通常のClose・再表示、コンパイル済みのBMT、Shellの合流は、既存の設定の表示・終了の系列が分担する。 |
| LR2の短い保存の排他と、操作ごとの限定公開 | [`Lr2ConfigOwner`](../../../BeMusicSeeker/Models/LR2/Lr2ConfigOwner.cs)、[表の削除](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistRemovalWorkflowOwner.cs) | [`Lr2PartialBmsSaveRetainsDeletedManagedRootThroughExplicitRetry`](../../../tests/BeMusicSeeker.Windows.Tests/Settings/SettingDialogLr2OwnerTests.cs) が、XMLだけの成功・実際のROOT表の削除・明示的な再試行を確認する。 |
| 保留譜面の操作バーの、変更活動中の拒否と次の明示的な操作 | [`MainWindow.GetPendingInstallBarTargets`](../../../BeMusicSeeker/Views/MainWindow/MainWindow.cs) と既存の保留の終端 | [`MainWindowPackageMaintenanceWpfTests.PendingInstallBar_UsesCurrentBoundSelectionAndPreservesMultipleRowsAfterFocusRequest`](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/MainWindowPendingInstallBarWpfTests.cs) が、実際の変更活動の最中のクリックが終端に届かないこと、解放だけでは実行されないこと、次の明示的な導入だけが届くことを確認する。LとPの受付の本体は、既存の管理主体のテストが担当する。 |
| 重複解析の新規のL受付、参照、内部の継続 | `RegularChartListOwner`、`BMSLibrary.CompleteAcceptedDuplicateDataAsync` と、各変更の非同期の外側 | [重複ファイルの対応表](../library/duplicate-files.md#実装とテストの対応)に従い、実際の解析と実際の移動の相互拒否、競合拒否時に副作用がないこと、通知中の受付の保持、描画との独立性、表示中の内部継続と非表示時の失効、抑制解除の時点の選択の準備への合流を確認する。共通の権限の別の所有者と解放済みの権限の拒否は、既存の `ChartFileOperationSynchronizerTests` が分担する。 |
| 重複音源の探索・確認・整理のL受付 | [`AudioDuplicateSearchWorkflowOwner`](../../../BeMusicSeeker/ViewModels/Maintenance/AudioDuplicateSearchWorkflowOwner.cs)、[`AudioDuplicateVerificationWorkflowOwner`](../../../BeMusicSeeker/ViewModels/Maintenance/AudioDuplicateVerificationWorkflowOwner.cs)、[`AudioDuplicateOrganizeWorkflowOwner`](../../../BeMusicSeeker/ViewModels/Maintenance/AudioDuplicateOrganizeWorkflowOwner.cs)、[`BMSLibrary.AudioDuplicates`](../../../BeMusicSeeker/Models/Library/BMSLibrary.AudioDuplicates.cs) | [`AudioDuplicateSearchWorkflowOwnerTests`](../../../tests/BeMusicSeeker.Core.Tests/Maintenance/AudioDuplicateSearchWorkflowOwnerTests.cs) が、有効な結果での受付・進捗なしの遷移、探索中の受付の保持と解放後の遷移一回、競合時のBusy案内一件と予約なし、閉鎖時の無案内、不定進捗と取消ボタン、取消の無案内、失敗の報告一回を確認する。[`AudioDuplicateVerificationWorkflowOwnerTests`](../../../tests/BeMusicSeeker.Core.Tests/Maintenance/AudioDuplicateVerificationWorkflowOwnerTests.cs) が、検査の開始から書込みまでの保持と案内の前の解放、Busy・閉鎖・対象0件、取消は処理中のフォルダを終えてから止まること、予期しない例外での解放と伝播を確認する。[`AudioDuplicateOrganizeWorkflowOwnerTests`](../../../tests/BeMusicSeeker.Core.Tests/Maintenance/AudioDuplicateOrganizeWorkflowOwnerTests.cs) が、未確認の案内（受付の取得より前）、Busy・閉鎖、確認ダイアログ、再生停止からモデルの呼出し（UIの文脈の外）までの保持と結果の案内の前の解放、停止の失敗・モデルの例外の報告一回、未受理の拒否の案内を確認する。[`RegularChartNavigationTests`（重複音源）](../../../tests/BeMusicSeeker.Windows.Tests/ChartList/RegularChartNavigationTests.AudioDuplicate.cs) と [`MainWindowPackageMaintenanceWpfTests`（重複音源）](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/MainWindowPackageMaintenanceWpfTests.AudioDuplicate.cs) が、実際の選択からの進捗の所有者・一覧・Busy案内を確認する。 |
| 分裂配置の探索のL受付 | [`SplitPlacementSearchWorkflowOwner`](../../../BeMusicSeeker/ViewModels/Maintenance/SplitPlacementSearchWorkflowOwner.cs)、[`BMSLibrary.SplitPlacement`](../../../BeMusicSeeker/Models/Library/BMSLibrary.SplitPlacement.cs) | [`SplitPlacementSearchWorkflowOwnerTests`](../../../tests/BeMusicSeeker.Core.Tests/Maintenance/SplitPlacementSearchWorkflowOwnerTests.cs) が、有効な結果での受付・進捗なしの遷移、競合時のBusy案内一件と予約なし、閉鎖時の無案内、探索中の受付の保持（探索スレッドでの通知の時点）、進捗画面が先に閉じても保持し続けること、解放後の遷移一回、取消・失敗の扱いを確認する。「再探索」（`ResearchAsync`）についても、入力中の探索条件に対する有効な結果での受付なしの無変更（受付が空き・保持中・閉鎖）、Busy案内一件と無変更、閉鎖時の無案内、探索中の受付の保持と解放後の遷移一回、成功での適用、取消・失敗で遷移も適用もしないことを確認する。統合候補一覧のノードの選択の文脈（`DuplicateViewContext.ForCandidateList()`）でも、有効な結果があれば受付が空き・他者の保持中・閉鎖済みのどれでも受付・進捗・探索・案内なしに一回遷移すること（`Select_WithCurrentResult_NavigatesOnceWithoutAdmissionProgressSearchOrNotice`）と、結果がなければ探索し、受付の解放後にその文脈で一回遷移すること（`Select_OnSuccess_NavigatesOnceWithCapturedContextAfterReleasingAdmission`）を確認する。[`RegularChartNavigationTests`（分裂配置）](../../../tests/BeMusicSeeker.Windows.Tests/ChartList/RegularChartNavigationTests.SplitPlacement.cs) と [`MainWindowPackageMaintenanceWpfTests`（分裂配置）](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/MainWindowPackageMaintenanceWpfTests.SplitPlacement.cs) が、重複の解析・受付を始めないこと、実際の選択からの進捗・一覧・Busy案内、自動の選び直しでLを取得せず案内もしないこと、選択済みのルートのクリックとEnterキーからの探索、探索条件の行の「再探索」の進捗の所有者と0件でも一覧を保つことを確認する。 |
| 共通の規則、生存中・失効・別の管理主体、通常のLとP、交差・両取得 | [`ChartFileOperationSynchronizer`](../../../BeMusicSeeker/Models/BmsLibraryInternal/ChartFileOperationSynchronizer.cs)、[`ApplicationComposition`](../../../BeMusicSeeker/ViewModels/MainWindow/ApplicationComposition.cs) | [`ChartFileOperationSynchronizerTests`](../../../tests/BeMusicSeeker.Core.Tests/ChartOperations/ChartFileOperationSynchronizerTests.cs)、[`ApplicationCompositionAdmissionTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/MainWindow/ApplicationCompositionAdmissionTests.cs) / [`ApplicationCompositionAdmissionTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/ApplicationCompositionAdmissionTests.cs)、[`BmsLibraryMutationBoundaryTests`](../../../tests/BeMusicSeeker.Windows.Tests/Library/BmsLibraryMutationBoundaryTests.cs)。設定と全体のLR2同期の実際の入口での両方の取得とDBも併せて確認する。 |
| 保留目録の管理入力の回収と、停止待ちの最中のL・競合拒否・次の明示的な要求 | [`PackageCatalogWorkflowOwner`](../../../BeMusicSeeker/ViewModels/Install/PackageCatalogWorkflowOwner.cs)、[`BMSLibrary.PackageInstall`](../../../BeMusicSeeker/Models/Library/BMSLibrary.PackageInstall.cs) | [ライブラリ変更の対応表](../library/mutations.md#実装とテストの対応)の、保留の解除・再生状態・実際の入力の終端の項目が分担する。 |
| 実際のLの入口、通知・後片付け、予約なし | [`SelectedChartMutationWorkflowOwner`](../../../BeMusicSeeker/ViewModels/ChartOperations/SelectedChartMutationWorkflowOwner.cs)、[`SelectedChartResourceHealthWorkflowOwner`](../../../BeMusicSeeker/ViewModels/ChartOperations/SelectedChartResourceHealthWorkflowOwner.cs)、[`ChartMaintenanceWorkflowOwner`](../../../BeMusicSeeker/ViewModels/Maintenance/ChartMaintenanceWorkflowOwner.cs)、[`ChartInfoParseFailureRemovalWorkflowOwner`](../../../BeMusicSeeker/ViewModels/Maintenance/ChartInfoParseFailureRemovalWorkflowOwner.cs) | 対応する管理主体のテストの実際のモデルと小さいDB、再スキャン（選択譜面・全譜面）と文字コード操作の受付は [`MaintenanceRescanWorkflowOwnerTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Maintenance/MaintenanceRescanWorkflowOwnerTests.cs) の `RunningRescan_RejectsEveryNewRequestAsBusyWithOneWarning`（実行中の選択・全譜面・文字コード操作 × 新しい要求の九通りで、確認・進捗・実行0件、警告一件、先行の継続、解放後の次の要求）、`SelectedRequest_WhenAdmissionIsHeldElsewhere_WarnsOnceAndRunsNextRequest`、`SelectedCancel_ReachesExecutorAndReturnsCanceledWithoutDialogs`、`SelectedShutdown_CancelsActiveRunAndBlocksLaterStartSilently`、`SelectedAttachLibrary_DropsStaleGenerationAndAllowsTheReplacementToRun`、`SelectedRequest_WithoutLibraryIsSilentAndNotStarted`（以上は選択の再スキャンと文字コード操作の両方）、`EncodingRequest_FromDispatcherKeepsUiResponsiveUntilTerminal` と、[`SelectedChartResourceHealthWorkflowOwnerTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/ChartOperations/SelectedChartResourceHealthWorkflowOwnerTests.cs) の `RealStore_WarningIgnoreAndRescanBorrowAcceptedLibraryAuthority`（実ライブラリでLの保持中は使用中で無保存、解放後は保存）、[`RegularChartFolderRenameTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/ChartList/RegularChartFolderRenameTests.cs) / [`RegularChartFolderRenameTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/ChartList/RegularChartFolderRenameTests.cs) の競合拒否と次の明示的な要求。 |
| 明示要求の競合の案内（一回の警告、確認の前の検査、確認後の受付の喪失、Pの拒否、案内しない場合） | 各入口の管理主体、[`PlaybackPanelViewModel`](../../../BeMusicSeeker/ViewModels/Playback/PlaybackPanelViewModel.cs)、[`SettingsDialogViewModel`](../../../BeMusicSeeker/ViewModels/Settings/SettingsDialogViewModel.cs)、[`Lr2SongDbSyncWorkflowOwner`](../../../BeMusicSeeker/ViewModels/Lr2/Lr2SongDbSyncWorkflowOwner.cs) | [`SelectedChartMutationWorkflowOwnerTests`](../../../tests/BeMusicSeeker.Core.Tests/ChartOperations/SelectedChartMutationWorkflowOwnerTests.cs)、[`DuplicateMaintenanceWorkflowOwnerTests`](../../../tests/BeMusicSeeker.Core.Tests/Maintenance/DuplicateMaintenanceWorkflowOwnerTests.cs)、[`ZeroNoteMaintenanceWorkflowOwnerTests`](../../../tests/BeMusicSeeker.Core.Tests/Maintenance/ZeroNoteMaintenanceWorkflowOwnerTests.cs)、[`PackageCatalogWorkflowOwnerTests`](../../../tests/BeMusicSeeker.Core.Tests/Install/PackageCatalogWorkflowOwnerTests.cs)、[`PendingPackageWorkflowOwnerTests`](../../../tests/BeMusicSeeker.Core.Tests/Install/PendingPackageWorkflowOwnerTests.cs)、[`RegularChartFolderRenameTests`](../../../tests/BeMusicSeeker.Core.Tests/ChartList/RegularChartFolderRenameTests.cs) のフォルダ名セルの編集でのPの拒否（失敗にせず完了する）、[`PlaybackPanelViewModelTests`](../../../tests/BeMusicSeeker.Core.Tests/Playback/PlaybackPanelViewModelTests.cs) の明示的な開始と自然終了、[`MaintenanceRescanWorkflowOwnerTests`](../../../tests/BeMusicSeeker.Windows.Tests/Maintenance/MaintenanceRescanWorkflowOwnerTests.cs)、[`FolderAutoRenameWorkflowOwnerTests`](../../../tests/BeMusicSeeker.Windows.Tests/Maintenance/FolderAutoRenameWorkflowOwnerTests.cs)、[`ChartInfoParseFailureRemovalWorkflowOwnerTests`](../../../tests/BeMusicSeeker.Windows.Tests/Maintenance/ChartInfoParseFailureRemovalWorkflowOwnerTests.cs)、[`SettingDialogCandidateSwitchTests`](../../../tests/BeMusicSeeker.Windows.Tests/Settings/SettingDialogCandidateSwitchTests.cs) の独立導入先、[`SettingsWindowPresentationTests.SettingsWindow_ManualResyncClosesAndQueuesForcedWorkflow`](../../../tests/BeMusicSeeker.Windows.Tests/Settings/SettingsWindowPresentationTests.cs)。[`MainWindowSelectedChartContextMenuWpfTests.CompiledSelectedMutationBusyShowsOneOwningWarning`](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/MainWindowSelectedChartContextMenuWpfTests.cs) と [`MainWindowPackageMaintenanceWpfTests.CompiledInstalledClearAllBusyShowsOneOwningWarning`](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/MainWindowPackageMaintenanceWpfTests.cs) が、本番の接続で警告が一回だけになることを確認する。 |
| Pの通信前の取得、有限のバッチ、ドラフト、保存後の出力・公開の失敗 | [`PlaylistWorkspaceViewModel`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.cs)、[`PlaylistPropertySaveService`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistPropertySaveService.cs)、[`PlaylistBmtOutputOwner`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Playlist/PlaylistBmtOutputOwner.cs) | [`PlaylistWorkspaceExternalSourceTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistWorkspaceExternalSourceTests.cs) / [`PlaylistWorkspaceExternalSourceTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/PlaylistWorkspaceExternalSourceTests.cs)、[`PlaylistWorkspaceActionWorkflowTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistWorkspaceActionWorkflowTests.cs) / [`PlaylistWorkspaceActionWorkflowTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/PlaylistWorkspaceActionWorkflowTests.cs)、[`BmsPlaylistPersistenceLifecycleTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Playlist/BmsPlaylistPersistenceLifecycleTests.cs) / [`BmsPlaylistPersistenceLifecycleTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/BmsPlaylistPersistenceLifecycleTests.cs)、[`BmsPlaylistMigrationAndRegistrationTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Playlist/BmsPlaylistMigrationAndRegistrationTests.cs) / [`BmsPlaylistMigrationAndRegistrationTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/BmsPlaylistMigrationAndRegistrationTests.cs)。[`MainWindowPlaylistWorkspaceWpfTests.ResyncedDetailEdit_RejectsOldRowThroughOwnedNotificationAndSavesCurrentRow`](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/MainWindowPlaylistWorkspaceWpfTests.cs) が、実際の再同期後の旧い行の拒否、実際に所有するWindowへの通知、最新のDBと項目の保全、最新の行の明示的な保存を、一つの本番の接続で確認する。実DB・ファイルシステム・出力の障壁を上位の判定とし、BMTの形式と並列資源の再利用は [`BmtTableExportServiceTests`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/BmtTableExportServiceTests.cs) が分担する。 |
| 編集準備の短期のPと、六操作の全対象の現行性 | `PlaylistWorkspaceViewModel.PropertyEditing`、`PlaylistSummaryBulkEdit`、`PlaylistSummaryBuild` | [プレイリストのプロパティの対応表](../ui/playlist-properties.md#実装とテストの対応)の、三つの準備の入口、実際の項目読込み中のP、全件・一部・無変更の対象の失効、同じIDの置換、別の保存先と、実際の外部再同期の後の旧いドラフトの拒否から開き直しての保存。保存境界での全件の失効・空の入力・非厳格な互換は、`BmsPlaylistPersistenceLifecycleTests.CommitHeaders_CurrentTargetRequirementRejectsAllAndPartialRetirementButAllowsEmpty` が分担する。 |
| 設定・再構築・ScoreOnly・終了の実際の終端 | [`SettingsDialogViewModel`](../../../BeMusicSeeker/ViewModels/Settings/SettingsDialogViewModel.cs)、[`ShellShutdownWorkflowOwner`](../../../BeMusicSeeker/ViewModels/MainWindow/ShellShutdownWorkflowOwner.cs) | [`SettingDialogEditCompletionTests`](../../../tests/BeMusicSeeker.Windows.Tests/Settings/SettingDialogEditCompletionTests.cs)、[`SettingDialogEnvironmentConfirmationTests`](../../../tests/BeMusicSeeker.Windows.Tests/Settings/SettingDialogEnvironmentConfirmationTests.cs)、[`SettingDialogOperationShutdownTests`](../../../tests/BeMusicSeeker.Windows.Tests/Settings/SettingDialogOperationShutdownTests.cs)、[`MainWindowViewHostTests`](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/MainWindowViewHostTests.cs)、[`MainWindowPlaylistWorkspaceWpfTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/MainWindow/MainWindowPlaylistWorkspaceWpfTests.cs) / [`MainWindowPlaylistWorkspaceWpfTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/MainWindowPlaylistWorkspaceWpfTests.cs) が、同じ生存中の権限、実際の保存先・スコア・保存、Task・出力・終了の順序、環境の組の競合拒否時の候補の保持と次の明示的な確定を確認する。スキーマと撤去は [`Lr2PlayHistorySchemaUiTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/PlayHistory/Lr2PlayHistorySchemaUiTests.cs) / [`Lr2PlayHistorySchemaUiTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/PlayHistory/Lr2PlayHistorySchemaUiTests.cs) と [`ApplicationDataUninstallWorkflowOwnerTests`](../../../tests/BeMusicSeeker.Core.Tests/Settings/ApplicationDataUninstallWorkflowOwnerTests.cs)、BMS一覧の局所確定は設定の実際の差分の継続のテストが、両方の受付と実際の終端を分担する。`SettingsWindowPresentationTests.MainWindow_NormalSettingsCloseEndsModalBeforeActualFileDiffTerminates` が、通常の閉鎖と新しいWindowへの同じTaskの接続、Shellの合流を、`SettingsDialogBehaviorTests.SettingsOperation_RejectsCompetingRequestsUntilCleanupAndFailureNotificationTerminate` が、実際の入口での拒否と、通知の終端までの受付を確認する。 |
| 譜面ビューア登録の二重受付、コピーとライブラリ変更の相互拒否、コピー中の試聴 | [`ScoreViewerRegistrationWorkflowOwner`](../../../BeMusicSeeker/ViewModels/ChartOperations/ScoreViewerRegistrationWorkflowOwner.cs)、[`ChartFileOperationSynchronizer`](../../../BeMusicSeeker/Models/BmsLibraryInternal/ChartFileOperationSynchronizer.cs)、[`PlaybackPanelViewModel`](../../../BeMusicSeeker/ViewModels/Playback/PlaybackPanelViewModel.cs) | [`ScoreViewerRegistrationWorkflowOwnerTests` のコピーのケース](../../../tests/BeMusicSeeker.Core.Tests/ChartOperations/ScoreViewerRegistrationCopyTests.cs) は実際のLで前着・後着の拒否とコピー後のL解放、Lと登録受付それぞれの競合で警告一回・予約なし、パスなしの単一行の独立を確認する。[`PlaybackPanelViewModelTests`](../../../tests/BeMusicSeeker.Core.Tests/Playback/PlaybackPanelViewModelTests.cs) は通常の開始・前後送り・自然次曲と、一時配置の拒否による表示の扱いを確認する。 |
| 一時試聴の受付・回収 | [`PlaybackPanelViewModel`](../../../BeMusicSeeker/ViewModels/Playback/PlaybackPanelViewModel.cs) | [`PlaybackPanelViewModelTests.TemporaryCopy_AdmissionRacePreservesExistingSessionUntilExplicitInput`](../../../tests/BeMusicSeeker.Core.Tests/Playback/PlaybackPanelViewModelTests.cs) が、冒頭の確認の後に実際のLを先取りして、各入口の拒否と副作用がないこと、明示的な操作での終端を確認する。既存のReadyと残留通知のケースが、回収・元の名前の復元までの保持と、通知前の解放を分担する。 |
| 自動収集の開始と実終端、通常URL取込みの受付 | [収集の受付](../../../BeMusicSeeker/ViewModels/Install/PackageInstallWorkflowOwner.PlaylistCollection.cs)、[取得の入口](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.PlaylistUrlAcquisition.cs) | [Coreの選択行・表の収集テスト](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistUrlAcquisitionOwnershipTests.Unowned.cs) で前着L/Pの拒否、確認中の受付、非LR2でのPとの独立、所持の再判定を確認する。[WindowsのURL取得テスト](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/PlaylistUrlAcquisitionOwnershipTests.cs) で通信と実導入をまたぐ受付、後着の導入・試聴の拒否、停止一回、局所反映・入力回収・終了までを確認する。利用者取消後の最終受付と終了・失敗の優先は[自動収集の対応表](../playlist/downloads.md#実装とテストの対応)で確認する。手動取得は、通信・検査を通常導入受付から分離するCoreの同名テストが分担する。 |
| 譜面URLセルの競合の案内 | [取得の入口](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.PlaylistUrlAcquisition.cs) | [URL取得の対応表](../playlist/downloads.md#実装とテストの対応)の「受付中のURLセルの警告と終了時の抑止」で、準備・確認、取得中、導入の実終端と結果通知、終了の各境界を確認する。 |
| URLの一時領域・JSON・音声ネイティブの実寿命 | [`PlaylistUrlAcquisition`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.PlaylistUrlAcquisition.cs)、[`SelectedChartAudioConversionWorkflowOwner`](../../../BeMusicSeeker/ViewModels/ChartOperations/SelectedChartAudioConversionWorkflowOwner.cs) | [`PlaylistUrlAcquisitionOwnershipTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistUrlAcquisitionOwnershipTests.cs) / [`PlaylistUrlAcquisitionOwnershipTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/PlaylistUrlAcquisitionOwnershipTests.cs)、[`PlaylistWorkspaceActionWorkflowTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistWorkspaceActionWorkflowTests.cs) / [`PlaylistWorkspaceActionWorkflowTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Playlist/PlaylistWorkspaceActionWorkflowTests.cs)、[`SelectedChartAudioConversionWorkflowOwnerTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/ChartOperations/SelectedChartAudioConversionWorkflowOwnerTests.cs) / [`SelectedChartAudioConversionWorkflowOwnerTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/ChartOperations/SelectedChartAudioConversionWorkflowOwnerTests.cs) が、JSONの実際のシリアライザーでの正本の不変、実際の導入の入力の終端、ネイティブの解放を確認する。 |
| 導入→直接推定・後段導入・取消/例外・全Taskの合流 | [`PackageInstallWorkflowOwner`](../../../BeMusicSeeker/ViewModels/Install/PackageInstallWorkflowOwner.cs)、[`BMSLibrary.PackageInstall`](../../../BeMusicSeeker/Models/Library/BMSLibrary.PackageInstall.cs) | [`PackageInstallWorkflowOwnerAutomaticContinuationTests`](../../../tests/BeMusicSeeker.Core.Tests/Install/PackageInstallWorkflowOwnerAutomaticContinuationTests.cs)（`PackageInstallWorkflowOwnerTests` の部分クラス）が、後段の候補別のPの競合と独立した候補の一括成功、書込み前の実際の停止のTaskとLR2有効時の追加のPの保持、パッケージ境界での取消後の局所反映とLとPの解放を確認する。推定の停止と全Taskの合流は [`PackageInstallWorkflowOwnerEstimationTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Install/PackageInstallWorkflowOwnerEstimationTests.cs) / [`PackageInstallWorkflowOwnerEstimationTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Install/PackageInstallWorkflowOwnerEstimationTests.cs)（同じ部分クラス）、先行成功の一時反映・`SEARCHING`・実際の確定事実は [`BmsLibraryPackageInstallServiceTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/Install/BmsLibraryPackageInstallServiceTests.cs) / [`BmsLibraryPackageInstallServiceTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Install/BmsLibraryPackageInstallServiceTests.cs) など、機能仕様の下位の保証が分担する。 |
| 未所持行の本体候補が受付・排他を持たず、確定へ追従して収束すること | [`CatalogOwnedCollectionOwner.BaseCandidates`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Catalog/CatalogOwnedCollectionOwner.BaseCandidates.cs)、[`PlaylistWorkspaceViewModel.LibraryIndexPrewarm`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.LibraryIndexPrewarm.cs) | [`CatalogBaseCandidateIndexTests`](../../../tests/BeMusicSeeker.Core.Tests/Catalog/CatalogBaseCandidateIndexTests.cs) が、構築中の局所確定・全置換・取消を排他の保持中に完了させて確認する。[`PlaylistDetailBaseCandidateTests`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistDetailBaseCandidateTests.cs) の `CatalogCommits_ConvergeStateOrderAndFilterOnlyWhenIndexChanges`（背景16件・128件）と `PendingRequests_AdoptCandidatesReconciledToDeliveredIndex` が、構築完了と所持譜面の確定の後に、判定・並び・絞込みが配送済みの索引へ収束し、確定の後・配送の前には変わらないことを確認する。 |

## 関連資料

[ワークフローと並行性](workflow-concurrency.md)、[アーキテクチャ](architecture.md)、[テスト設計](../development/test-authoring.md)、[検証](../development/testing.md)。
