# 一時ファイルの管理

## 目的と適用範囲

URL取得、アーカイブ導入、譜面ビューア登録で作る一時ファイルを、利用者のファイルと区別して管理します。終了時の一括削除だけに依存せず、不要になったものから回収します。保留の入力を終了後も残すかは、[自動整理の設定](#自動整理の設定)で選べます。操作の入口は[ドロップ導入](../library/drop-install.md)、[URL取得](../playlist/downloads.md)、[譜面ビューア登録](../ui/external-launch.md#譜面ビューアの項目と登録結果の通知)に従います。

## 用語

[共通用語集](../glossary.md)の後片付けを使います。

| 用語 | 意味 |
| --- | --- |
| 管理一時領域 | 管理ルートの下に、アプリがセッションごとに作るディレクトリ。 |
| 管理ルート | 管理一時領域を置く場所。利用者が一時フォルダを指定した場合はその直下の `BeMusicSeeker\`。 |
| 既定ルート | 通常は `%TEMP%\BeMusicSeeker\`。[明示配置](../runtime/startup.md)では `tempDirectory`（未指定なら `<profile>\temp`）そのものを使い、その下に `BeMusicSeeker` は作らない。 |
| 一時フォルダ | 設定 `TempDirectoryPath` が指す、管理ルートの親ディレクトリ。空は既定の場所を意味する。 |
| セッション | 一つのプロセスが所有する管理一時領域の単位。名前は `session-` で始まる。中の作成印ファイルを所有するプロセスが排他的に開き続け、使用中であることを示す。 |
| 作業フォルダ | セッションの直下に、取得のたびに作るフォルダ。残すか消すかを決める単位。 |
| 管理一時パス | 現在のプロセスが `TempDirectoryPublisher` で作ったセッション配下のパス。名前が似ているだけの一時フォルダは含まない。 |

## 仕様

### 所有範囲

管理一時パスの判定は削除の権限だけを決め、入力の受付を制限しません。利用者がドロップ・選択した通常のファイルと導入済みの譜面は、同名・同内容でも削除しません。

管理ルートの直下にある `session-` で始まるフォルダは、すべてアプリのものとして扱います。利用者がその中へ置いたファイルは保護しません。管理ルート直下のほかの項目には触れません。

### 一時フォルダの設定

詳細設定の「一時フォルダ」で管理ルートの親を任意のドライブ・フォルダへ変更できます。URL取得、アーカイブ展開、ドロップ入力、自動収集、譜面情報の一括取込み、譜面ビューア登録のコピーはこのルートを使います。

設定画面では前後の空白を除き、空でなければ次の順に検査します。すべてに通った値だけを保存します。

1. 完全修飾パスである。
2. 指定先が存在する。
3. 管理ルートが登録BMSルートの内側にない。
4. 実使用と同じ条件でセッションを確立できる。検査用のセッションは必ず片付け、空の `BeMusicSeeker` は検査で作ったものだけ削除する。

起動時の設定確認直後に `TempDirectoryPublisher.StartAsync` が設定値を同期的に受け取ります。管理ルートはプロセスごとに一度だけ確定し、確定後の変更は次回起動から反映します。

| 条件 | 使用するルートと退避の扱い |
| --- | --- |
| 設定値を渡す前に領域を取得した、または設定値が空・空白だけ | 既定ルート。退避ではない。 |
| 設定値が完全修飾でない | 原因を記録して既定ルートへ退避する。 |
| 完全修飾で `<指定>\BeMusicSeeker\session-<GUID>` の作成と作成印の書込みに成功 | 指定先の管理ルート。 |
| 指定先での確立に失敗 | 途中のセッションを巻き戻し、原因を記録して既定ルートへ退避する。警告をログに残す。 |

`IApplicationLifetimePort.GetTemporaryDirectoryResolutionAsync` は指定値・使用中のルート・退避原因を `TemporaryDirectoryResolution` として返します。設定画面の「現在使用中の場所」と警告、起動完了時の警告はこの結果を使います。

退避時の起動警告はプロセスごとに一度だけ、バックアップ・閏年・LR2ルート未設定・出力停止・LR2失敗の各通知の後、初回の完了案内の前に表示します。設定不備で起動が止まった場合は、設定経路で初期化が完了するまで表示しません。

### 自動整理の設定

詳細設定の「一時フォルダを自動で整理する」（`AutoCleanTempDirectory`、既定はオン）で、保留の入力を残すかを選びます。値は、起動時・一覧からの削除の実行時・終了時のそれぞれで一回読みます。

| 時機 | オン | オフ |
| --- | --- | --- |
| 起動時 | 使用中でない過去のセッションをすべて削除する。 | 過去のセッションを削除しない。 |
| 保留一覧から削除 | 管理一時パスの実体も削除する。 | 一覧とDBの登録だけを外して実体を残し、[手動削除](#一時ファイルの手動削除)の対象として記録する。再生は止めない。 |
| アプリ終了 | 現在のセッションを削除する。 | 現在のセッションを残す。作成印以外のファイルがなければセッションごと削除する。 |

オフのまま再起動すると、残した入力から保留を復元します。オンへ戻した場合は、次回起動時の削除に保留の入力も含まれ、入力を失った保留は登録から外れます。

URL取得、展開済みの書庫、譜面ビューア用のコピーなど、処理ごとの回収は設定によらず行います。起動の構成に失敗して終了する場合は、保留を復元していないため、設定によらず現在のセッションを削除します。

### 一時ファイルの手動削除

自動整理がオフの間は、詳細設定の「一時ファイルを削除...」で、保留に入っていないファイルを削除できます。ごみ箱は経由しません。

1. [共通の受付L](operation-concurrency-policy.md#ライブラリ保留保守)を取得する。使用中なら案内して終える。
2. ライブラリの構成と保留の復元が完了していなければ、理由を案内して終える。保留が分からないまま必要な入力を消さないためである。
3. 確認を表示する。元に戻せないことと、別の `song.db` の保留の入力も削除されることを示し、既定の選択はキャンセルとする。
4. 対象があれば再生を停止し、停止を待ってから完全に削除する。停止に失敗した場合は何も削除しない。
5. Lを解放した後に、削除数・削除できなかったパスと原因、または対象がなかったことを一回案内する。画面に示すパスは最大5件で、全件をログに残す。終了要求後は案内しない。

使用中のルートと既定ルートの中で、次の作業フォルダを対象にします。以前に指定していた一時フォルダは対象にしません。

| セッション | 対象にする作業フォルダ |
| --- | --- |
| 過去のセッション | 現在の保留が参照しないものすべて。残りがなくなったセッションも片付ける。別のプロセスが使用中のセッションは除く。 |
| 現在のセッション | オフの間に保留一覧から外したもののうち、現在の保留が参照しないもの。取得・試聴など処理中の可能性があるほかの作業フォルダは残す。 |

保留のパスが作業フォルダ自身・その中・その上位のどれかなら、参照していると判定し、作業フォルダ全体を残します。一つの削除に失敗しても残りを続けます。現在のセッションで失敗したものは、次の手動削除で再び対象にします。

この操作は、適用の失敗後に残した復旧用の入力も、保留に入っていなければ削除します。[削除の時機](#削除の時機)の保全は、自動の終端処理に対する規定です。

### 領域の取得

`TempDirectoryPublisher` は、取得のたびに、同じセッションの中の独立したディレクトリを返します。返却した時点で、セッションの作成印の書込みは完了しています。同じプロセスから初回の取得が並列に始まっても、作成印の初期化は競合しません。

初期化の実際のI/Oが失敗した場合は、取得元へ伝播します。指定した一時フォルダを確立できない場合は、この失敗ではなく既定ルートへの退避として扱います。再試行や別の領域への置換で成功扱いにしません。終了処理が始まった後は、新しい領域を取得できません。

### 譜面ビューア登録の一時コピー

登録ワークフローは、元譜面の実在確認からコピーの実終端まで[L](operation-concurrency-policy.md#音声と独立した読取り)を保持します。一操作の管理一時領域へ譜面ファイルだけをコピーし、元のファイル名とバイト列を保ちます。同名のファイルを区別できるよう、選択行ごとに別のディレクトリに置きます。実在確認後の消失、固定したMD5とコピー内容の不一致、読取りの失敗は該当行のコピー失敗とし、その行を照会・送信へ進めません。

コピーを確定した後は、照会・登録の確認・送信が終わるまで一時コピーを所有します。この間に元譜面の移動や導入が進んでも、登録側の照会・確認・送信は元パスを開き直しません。

### 削除の時機

| 時機 | 回収するもの・残すもの |
| --- | --- |
| 起動時 | `Application_Startup` でミューテックス取得・設定確認後、管理ルートの確定と、自動整理がオンなら過去のセッションの回収を非同期に開始する。保留の復元は、この終端を待ってから入力を読む。回収の失敗は復元を失敗させない。使用中のルートと既定ルートだけを対象とし、以前の指定先がどちらとも異なる場合、異常終了で残ったセッションも回収しない。 |
| URL取得後 | 未受理の場合は、要求が所有する一時領域を一回回収し、取得のTaskが実際の終端を待つ。受理後は待ち行列へ、導入の開始直前からは導入側へ寿命を移す。開始前の取消や世代の退役では、未消費の入力の回収と実際の停止を待つ。開始後は、取得側で無条件には回収しない。 |
| 展開の正常終了 | 管理元のアーカイブを消費し、展開先を自動導入・保留登録・直接推定へ渡す。利用者が所有する元のアーカイブは保持する。 |
| 展開の失敗、準備中の例外、適用前の対象なし、取消 | 準備の開始から、操作が管理元の入力と作成済みの展開先を把握する。引き渡していない管理入力は、未展開の後続の入力も含めて、操作の終端までに回収する。 |
| 保留中 | 操作に必要な展開先と、取得した単体の譜面を残す。取得のTaskと導入の管理主体が実際に停止した後も、保留の理由によらずバイト列を保持し、後の明示的な手動導入に使う。 |
| 適用開始後の失敗・取消 | 確定済みの保留・導入と、部分的な物理変更の後の入力と確認候補を、[ファイルとDBの整合性](../library/file-db-consistency.md)に従って保全する。外側の終端処理で無条件には削除しない。 |
| 保留一覧から削除 | パッケージのパスが管理一時パスの場合だけ、[自動整理の設定](#自動整理の設定)に従って削除するか残す。利用者所有のパスは消さない。 |
| 譜面ビューア登録の終端 | 完了・中断・失敗のいずれでも、作成した一時物を回収する。開始済みの送信があるときは、その実終端を待って回収する。 |
| アプリ終了 | 新しい取得を止め、確定が未了なら既定ルートで確定し、開始済みの起動時の回収と一つの起動Taskへ合流して終わってから、使用中の保持を解放し、[自動整理の設定](#自動整理の設定)に従って現在のセッションを削除するか残す。削除に失敗しても終了を続ける。 |

過去のセッションが使用中かは、作成印を排他的に開けるかだけで判定します。開けないセッションは使用中として残し、作成印がないセッションは使用中でないものとして扱います。作成印の内容は照合しません。

処理の終端で未使用の展開先を回収するときは、保留・導入済み・登録ルート・復旧用の入力のどれかが展開ルート自身・その中・その上位を参照していれば、展開ルート全体を残します。

### 失敗の扱い

| 回収の対象 | 失敗時の扱い |
| --- | --- |
| 過去のセッション、保留一覧からの削除時の一時物、終了時のセッション | 容量回収の補助処理。ログに残し、取得・導入・保留一覧からの削除の結果は変えない。強制終了などで残った領域は次回起動時の回収規則に従う。 |
| URL取得の要求が所有する一時領域 | 回収を要求の終端に含め、例外は要求の失敗として残す。 |
| 譜面ビューア登録の一時物 | 回収の試行を操作の終端に含め、失敗はログに残す。 |

## 実装とテストの対応

| 仕様項目・主な条件 | 実装箇所 | テスト箇所・確認内容 |
| --- | --- | --- |
| セッション内外の判定と、管理下にないファイルの保護 | [`TempDirectoryPublisher`](../../../BeMusicSeeker/TempDirectoryPublisher.cs)、[`TemporaryDirectorySession`](../../../BeMusicSeeker/Runtime/TemporaryDirectorySession.cs) | [`TempDirectoryPublisherTests`](../../../tests/BeMusicSeeker.Core.Tests/FileOperations/TempDirectoryPublisherTests.cs) |
| 並列の初回取得、返却時の作成印、同じセッションの中の独立した領域 | `TempDirectoryPublisher.Get`、`TemporaryDirectorySession.Get` | `TempDirectoryPublisherTests.ConcurrentFirstGetsReturnDistinctDirectoriesWithCompletedSessionMarker` が、未使用のセッションから並列に取得して、各返却の直後に作成印を読む。内部のI/Oの交錯は強制しない。存在確認から書込み完了までの排他と失敗の伝播は、静的に確認する。 |
| 起動時の回収対象と使用中の保護、自動整理オフでの保持 | `TemporaryDirectorySession.StartAsync`、[`App`](../../../BeMusicSeeker/App.cs) | `TempDirectoryPublisherTests.CleanupStaleDirectoriesDeletesEveryInactiveSession` が、作成印の有無・内容によらず未使用のセッションを削除し、使用中のセッションと `session-` で始まらない項目を残すことを確認する。`CleanupCoversEffectiveAndDefaultRoots` が、オンでの両ルートの回収とオフでの保持を確認する。起動時の呼出し位置は静的に確認する。 |
| 保留の復元と起動時の回収の順序 | [`StartupLibraryInitializationWorkflowOwner`](../../../BeMusicSeeker/ViewModels/Startup/StartupLibraryInitializationWorkflowOwner.cs)、`TempDirectoryPublisher.StartupCompletion` | [`StartupLibraryInitializationWorkflowOwnerPendingTests.PendingRestore_WaitsForStartupCleanupBeforeReadingInputs`](../../../tests/BeMusicSeeker.Core.Tests/Startup/StartupLibraryInitializationWorkflowOwnerPendingTests.cs) が、回収の終端まで入力を読まず、回収の成功・失敗のどちらでも復元することを確認する。 |
| 自動整理オフの保留が再起動後も残り、オンへ戻すと次回起動で消える | `App`、[`AppApplicationLifetime`](../../../BeMusicSeeker/AppApplicationLifetime.cs)、`TemporaryDirectorySession` | [`SettingsScenarioTests.AutoCleanDisabled_ManagedPendingSurvivesRestart`](../../../tests/BeMusicSeeker.Scenarios.Tests/Settings/SettingsScenarioTests.cs) が、実際の書庫のドロップと三回の起動で、同じパスからの復元とファイル、最後の削除を確認する。 |
| 手動削除の対象、参照の判定、一部の失敗と再試行 | `TemporaryDirectorySession` の `FindUnreferencedWorkFolders`・`DeleteWorkFolders`・`ReleaseWorkFolder` | `TempDirectoryPublisherTests` の `ManualCleanupKeepsWholeReferencedWorkFoldersInPastSessions`、`ManualCleanupInCurrentSessionDeletesOnlyReleasedFolders`、`ManualCleanupContinuesAfterOneFailureAndReportsIt`。 |
| 自動整理オフでの一覧からの削除と、手動削除の受付・確認・停止・案内 | [`PackageCatalogWorkflowOwner.CleanUpTemporaryFilesAsync`](../../../BeMusicSeeker/ViewModels/Install/PackageCatalogWorkflowOwner.cs)、[`BMSLibrary.PackageInstall`](../../../BeMusicSeeker/Models/Library/BMSLibrary.PackageInstall.cs) | [`PackageCatalogWorkflowOwnerTests`（Windows）](../../../tests/BeMusicSeeker.Windows.Tests/Install/PackageCatalogWorkflowOwnerTests.cs) の `PendingRemoval_AutoCleanDisabledKeepsInputUntilManualCleanup`（単独・選択・全解除）、`TemporaryFileCleanup_HoldsAdmissionUntilTerminal`（成功・対象なし・取消・停止の失敗・終了要求）、`TemporaryFileCleanup_RejectsBeforeConfirmation`（使用中・ライブラリなし・復元前）。 |
| 参照が残る展開ルート全体の保持 | [`BMSLibrary.PackageInstall`](../../../BeMusicSeeker/Models/Library/BMSLibrary.PackageInstall.cs) の `SelectUnreferencedManagedInputs`、[`BMSLibrary.PlaylistCollectionInstall`](../../../BeMusicSeeker/Models/Library/BMSLibrary.PlaylistCollectionInstall.cs) | [`PackageInstallWorkflowOwnerAutomaticContinuationTests.PlaylistCollection_PreservesWholeRootWhenAnyPathIsReferenced`](../../../tests/BeMusicSeeker.Core.Tests/Install/PackageInstallWorkflowOwnerAutomaticContinuationTests.cs) が、参照元ごとに展開ルート全体の保持を確認する。 |
| 一時フォルダ指定時の管理ルートの確定・退避、確定前の取得、結果の公開 | `TemporaryDirectorySession`（`ResolveLocked`、`EstablishSession`）、`TempDirectoryPublisher.StartAsync` / `ResolutionAsync`、[`App`](../../../BeMusicSeeker/App.cs)、[`AppApplicationLifetime`](../../../BeMusicSeeker/AppApplicationLifetime.cs) | `TempDirectoryPublisherTests` の、空・空白、相対パス3種の退避、確立の成功と失敗の退避、起動Taskと取得の並行、確定前の取得、既定ルートでの失敗の伝播、両ルートの回収、起動前と起動直後と回収中の終了。呼出し位置は静的に確認する。 |
| 一時フォルダの保存値と設定画面の検査 | [`SettingsDialogViewModel.TempDirectory`](../../../BeMusicSeeker/ViewModels/Settings/SettingsDialogViewModel.TempDirectory.cs)、[`Settings`](../../../BeMusicSeeker/Properties/Settings.cs) | `PortableSettingsPersistenceTests` の往復と既定値、`SettingsDialogBehaviorTests.TempDirectoryField_*` の受理・拒否・保存値の保持・現在使用中の場所と、`SettingsWindowCompiledBehaviorTests.AdvancedPageTempDirectoryCommitsWithEnterFocusLossAndPickerAndShowsLocation` の実画面でのEnter・フォーカス移動・フォルダ選択の接続と表示。 |
| 指定した一時フォルダへの実Appのセッション作成と通常終了での回収 | `App`、`TempDirectoryPublisher.StartAsync` | [`SettingsScenarioTests`](../../../tests/BeMusicSeeker.Scenarios.Tests/Settings/SettingsScenarioTests.cs) の `ConfiguredTempFolder_HostsManagedSessionWhileRunningAndIsReclaimedOnExit` が、起動前に宣言した一時フォルダ直下の管理セッションの作成印を実行中は排他的に保持し、通常終了後に回収することを確認する。退避は含めない。 |
| 退避の警告の一度限りの通知 | [`StartupLibraryInitializationWorkflowOwner`](../../../BeMusicSeeker/ViewModels/Startup/StartupLibraryInitializationWorkflowOwner.cs) | `StartupLibraryInitializationWorkflowOwnerTests.CompletionNotifications_PresentTemporaryDirectoryFallbackOncePerProcess`、`MainWindowViewModelStartupProgressTests.StartupTemporaryDirectoryFallback_WarnsOncePerProcessOnBothTerminals`、`SettingDialogEditCompletionTests.TemporaryDirectoryFallbackWarning_IsShownOnceWhenSettingsRouteCompletes`。 |
| 並列に確保した入力の寿命と、一括の解放 | [`temporarilyCopyFiles`](../../../BeMusicSeeker/ViewModels/ChartOperations/temporarilyCopyFiles.cs) | [`TemporaryCopyFilesTests`（Core）](../../../tests/BeMusicSeeker.Core.Tests/ChartOperations/TemporaryCopyFilesTests.cs) |
| 展開・保留・削除に伴う寿命 | [ドロップ導入](../library/drop-install.md)と[ライブラリ変更](../library/mutations.md) | 各仕様の実入口のテストで確認する。 |
| URL取得の入力の所有の移転と、保留の保持 | [URL取得](../playlist/downloads.md) | `PlaylistUrlAcquisitionOwnershipTests.DownloadedChart_RealEstimationRetainsPendingBytesForLaterManualInstall` が、実際の推定後の保留の正本・DB・バイト列と、後の明示的な導入を確認する。開始前の回収、未受理、実際の導入中の寿命は、同じクラスの所有のテストが分担する。 |
| 形式別の保留と、入れ子の導入の局所的な回収 | 同上 | [`BmsLibraryPackageInstallServiceTests`](../../../tests/BeMusicSeeker.Windows.Tests/Install/BmsLibraryManagedArchiveInstallTests.cs) が、実際の7z・RAR・LZHの保留とZIPの入れ子の導入で、借用元を保ち、検証データ自身の展開先のルートだけを回収することを確認する。共有するセッションは削除せず、管理一時領域を共有する系列との並列実行を避ける。 |
| 正常な管理元の消費と、未引渡しの入力の回収 | [`BMSLibrary.PackageInstall`](../../../BeMusicSeeker/Models/Library/BMSLibrary.PackageInstall.cs)、[`BmsLibraryPackageInstallService`](../../../BeMusicSeeker/Models/BmsLibraryInternal/Install/BmsLibraryPackageInstallService.cs) | [`BmsLibraryPackageInstallServiceTests`](../../../tests/BeMusicSeeker.Windows.Tests/Install/BmsLibraryManagedArchiveInstallTests.cs) の `AutoInstall_ArchiveAndFolderInputsReachInstallOrPendingEstimation` が、管理ZIP・借用ZIP・フォルダの導入・保留と推定を確認する。[`PackageInstallWorkflowOwnerTests`](../../../tests/BeMusicSeeker.Windows.Tests/Install/PackageInstallWorkflowOwnerArchiveTests.cs) の `ProductionImport_PreApplyTerminalReclaimsManagedInputsBeforeAdmissionRelease` が、展開直後の取消、停止の失敗、譜面なし、実際の展開先の消失での回収と、利用者の元のファイルの保護を確認する。 |
| 譜面ビューア登録でのコピーと実終端の回収 | [`ScoreViewerRegistrationWorkflowOwner`](../../../BeMusicSeeker/ViewModels/ChartOperations/ScoreViewerRegistrationWorkflowOwner.cs)、[`TempDirectoryPublisher`](../../../BeMusicSeeker/TempDirectoryPublisher.cs) | [`ScoreViewerRegistrationWorkflowOwnerTests` のコピーのケース](../../../tests/BeMusicSeeker.Core.Tests/ChartOperations/ScoreViewerRegistrationCopyTests.cs) が、同名の分離、元を移動した後の送信名とバイト列、MD5不一致・読取りの個別失敗、成功・中断・個別失敗後の回収を確認する。単一行の最初の実在確認と、その後に開いたファイルの読取り失敗を扱う分岐は静的にも確認する。 |
| 終了時の回収 | `TemporaryDirectorySession.RemoveAllAsync`、[終了処理](../runtime/shutdown.md) | `TempDirectoryPublisherTests.RemoveAllStopsGetsAndDrainsCleanupBeforeReleasingLease` が、新しい取得の停止、開始済みの回収の終端までの現在のセッションの保持と、自動整理のオン・オフに応じたその後の削除・保持を確認する。`RemoveAllKeepingFilesRemovesOnlySessionsWithoutFiles` が、オフではファイルのないセッションだけを削除することを確認する。終了処理との接続は終了仕様の対応表で確認する。 |

## 関連資料

[ドロップ導入](../library/drop-install.md)、[URL取得](../playlist/downloads.md)、[終了](../runtime/shutdown.md)。
