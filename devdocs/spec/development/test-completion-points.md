# テストの完了条件と共通補助

## 目的と適用範囲

テストが操作の後に何を待てば結果を表明できるか、共通補助が何を保証し何を保証しないか、完了する時機を変えるときに影響するテストをどう探すかを示します。テストを書くとき、不安定なテストを調べるとき、製品の非同期処理や保存の時機を変えるときに読みます。

待ち方の規則は[非同期処理の待機](test-runtime.md#非同期処理の待機)と[表示入力と待機](ui-test-isolation.md#表示入力と待機)、保証の選び方は[テスト設計](test-authoring.md)が正本です。機能の挙動は各機能仕様に従います。本書は間違えやすい操作と利用の多い補助を扱い、すべての操作や補助の台帳にはしません。

## 用語

[共通用語集](../glossary.md)の終端、公開、世代番号を使います。

- **完了条件**: テストが結果を表明する前に成立を確かめる条件。操作のTaskの終端、通知の到着、表示の反映は、それぞれ別の完了条件です。
- **投影**: 譜面の集合から一覧の行を作り、画面へ公開する処理。

## 仕様

### 完了条件の選び方

操作のTaskが終わっても、後から予約される再表示や、workerが遅れて登録する投影は残ることがあります。次の順で完了条件を決めます。

1. 表明する結果を決める。戻り値、DB・ファイル、一覧の行、ツリーの項目は、更新される時機が異なる。
2. その結果を更新する経路をすべて挙げる。一回の変更が複数の経路で同じ一覧を作り直すことがある。
3. 各経路の終わりを示すTaskか通知を[操作ごとの完了条件](#操作ごとの完了条件)で選ぶ。通知は操作の前に購読する。
4. 通知が来ない失敗・取消も同じ待機で観測する。通知を生む処理のTaskがある場合は `TestUiDispatcherHost.AwaitNotificationAsync` を使う。
5. UIへ届いた後の表示を確かめるときは、最後に `ProcessQueuedPresentation` で反映する。

次の待ち方は、結果が確定した証明になりません。

| 待ち方 | 不足するもの |
| --- | --- |
| 名前が `WaitFor…Idle` の窓口だけを待つ | 多くは呼出し時点で動いている処理だけを対象にする。まだ登録・予約されていない後続は含まない。 |
| 一覧が一度空になった、または一度差し替わったことを待つ | 別の経路による作り直しが残りうる。 |
| 最初に観測した投影のTaskを待つ | 操作の前から動いていた別の要求の投影でありうる。 |
| `ProcessQueuedPresentation`・`ProcessQueuedBackground` だけを呼ぶ | workerがまだ予約していない処理は実行されない。 |

### 操作ごとの完了条件

「含まれないもの・補足」が表明に関係するときは、その補足か別の行の条件を合わせて待ちます。待機が正常に終わっても、操作の成功を示すとは限りません。UIスレッドから待つときは、`AwaitTaskOnDispatcher` を使います。結果をUIへ同期に適用する処理があり、UIスレッドを塞いで待つと互いに待ち続けるためです。

#### 一覧と保守結果

| 操作・表明する結果 | 待つ対象 | 含まれないもの・補足 |
| --- | --- | --- |
| ライブラリの変更を通常一覧の管理主体へ届ける | `RegularChartListOwner.DeliverPendingLibraryChangesAsync` | 配送が起こす一覧の再表示の終端。呼出し側の取消は待機だけを終え、共有の配送は続く。停止後や別のライブラリを渡した場合は取消で、一覧更新の抑制中に未処理の通知がある場合は例外で終わる。 |
| 登録済みの配送と一覧の表示準備をすべて終える | `RegularChartNavigationTestFixture.AwaitViewPreparationsOnDispatcher` | まだ届いていない通知が後から登録する表示準備。先に通知の到着を待つ。 |
| 譜面の全置換で、分裂配置・重複音源・重複検索の結果が失効した後の一覧とツリー | 下の[保守結果の失効](#保守結果の失効)の手順 | 一覧が空になった時点では、ツリーへの反映と次の作り直しが残りうる。 |
| 重複の解析を始め、結果データを使えるようにする | `NavigateMaintenanceAsync` の戻りTask、または開始済みの準備を返す `PrepareDuplicateDataAsync` | 重複一覧の表示。`NavigateMaintenanceAsync` の結果が偽なら、受付が使用中で解析を始めていないため、真であることを表明する。重複の移動だけは戻りTaskがデータ準備までで、表示は `DuplicateDataReady` の後に別のTaskで進む。`PrepareDuplicateDataAsync` は、進行中の準備がなければ解析を始めずに完了済みTaskを返す。 |
| 分裂配置・重複音源など、重複以外の保守画面へ移動した後の一覧 | `NavigateMaintenanceAsync` の戻りTask | 移動の後に届く変更による作り直し。後の画面選択に取って代わられた場合は、表示せずに真で完了する。 |
| 譜面を削除した後の一覧の行 | `MainChartList.PropertyChanged` の `Rows`。同時に `RowsReplacementCanceled`、`RowsReplacementPublishFailed`、投影のTaskの失敗・取消を観測する | 再投影は削除の通知の後にworkerから登録される。削除操作の終わりや最初の投影では代用しない。 |

##### 保守結果の失効

全置換は、カタログ変更の配送と、workerから出る失効通知の、独立した経路で一覧を作り直します。次の順に待ちます。

1. 変更の前に、`MaintenanceTree` の `SplitPlacementPresentationChanged`、`AudioDuplicatePresentationChanged`、`DuplicatePresentationChanged` のうち、結果がある種類を購読する。
2. 変更し、購読した通知の到着を待つ。結果がなかった種類の通知は来ないため待たない。重複検索は `DuplicateChartGroupsInvalidationVersion` が進んだ場合だけ待つ。
3. `AwaitViewPreparationsOnDispatcher` で、通知が登録した表示準備まで終える。
4. `ProcessQueuedPresentation` で表示へ反映する。

使用例は [`InvalidateMaintenanceResultsAndSettle`](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/MainWindowPackageMaintenanceWpfTests.SplitPlacement.cs) です。

#### プレイリスト

窓口は `PlaylistWorkspaceViewModel` にあります。

| 操作・表明する結果 | 待つ対象 | 含まれないもの・補足 |
| --- | --- | --- |
| プレイリスト一覧の集計 | `WaitForPlaylistSummaryDataBuildIdleAsync` | 保留中の再表示と、Background優先度で予約された再表示。下の手順で消化する。 |
| 指定した詳細要求が終わる | `WaitForDetailRequestCompletionAsync` | 適用の成功。置換、取消、失敗でも完了するため、適用後の選択や行を別に表明する。 |
| 詳細の構築と項目の配送が止まる | `WaitForDetailBuildIdleAsync` | 配送の成否。過去の配送の失敗は再送出しないため、元の編集操作のTaskで確かめる。 |
| 再読込みの後片付け | `WaitForPlaylistReloadCleanupIdleAsync` | 再読込み操作そのものの結果。実行中に積まれた後続の後片付けは含む。 |
| プロパティ保存の通知が始めた集計 | `PlaylistPropertyEntriesChangedEventArgs.Completion` | 後から来た別の要求の適用。取消や、後の要求に取って代わられた場合も完了する。 |

集計の行へ値を注入する前や、行のインスタンスを捕捉する前は、保留を残さない状態にします。`ProcessQueuedBackground`、`WaitForPlaylistSummaryDataBuildIdleAsync` の待機、`ProcessQueuedBackground` の順に進め、`HasDeferredPlaylistSummaryRefresh` が偽で、集計が終端していることを表明します。消化中に新しく積まれた予約は対象外なので、この表明を省略しません。

#### 設定の保存

| 操作・表明する結果 | 待つ対象 | 含まれないもの・補足 |
| --- | --- | --- |
| 変更した通常設定を設定ファイルから読む | `Settings.Deferred.FlushAsync` の結果が真であること | 保存の失敗は例外にならず、偽で返る。結果を表明しないと、失敗を見逃す。 |
| 自動保存の時機そのもの | `DeferredSettingsWriter` を `ManualRequestTimeProvider` で直接構築して `Start(null)` を呼び、時計を進めて書込みを観測する | `Settings.Deferred` の時計は差し替えられないため、`Settings` を通すテストは `FlushAsync` で保存する。自動保存は `Start` の後だけ動き、本番では `MainWindow` が開始する。画面を作らないテストで待っても保存されない。 |
| 終了時の保存または破棄 | `Settings.Deferred.StopAsync` | 破棄しない場合の保存失敗は例外で返る。 |

保存先のファイルを読むテストは、値を変える操作の直後に保存済みと仮定しません。設定の値の表明だけなら、保存を待つ必要はありません。

#### 導入・保守・起動・終了

| 操作・表明する結果 | 待つ対象 | 含まれないもの・補足 |
| --- | --- | --- |
| パッケージの導入 | `PackageInstallWorkflowOwner.WaitForIdleAsync` | 呼出し後に受理した導入と、`CompletionPublished`・`FailurePublished` のUIでの受信。失敗・取消でも正常に完了するため、成功は受信した結果か導入後の状態で確かめる。呼出し時点の入力の確保と、続く導入は含む。 |
| 譜面の保守 | `ChartMaintenanceWorkflowOwner.WaitForIdleAsync` | 途中の進捗通知の表示順と、読込み失敗の案内。案内は待機の完了後に始まるため、記録用の窓口への要求を待つ。失敗・取消でも正常に完了する。 |
| フォルダの自動リネーム | `FolderAutoRenameWorkflowOwner.WaitForIdleAsync` | 呼出し後に始まった処理。失敗・取消でも正常に完了する。 |
| フォルダツリーの遅延更新 | `LibraryFolderTreeViewModel.WaitForDeferredRefreshIdleAsync` | 更新の成功は示さない。UIへの適用が拒否・中止された場合も完了する。 |
| プレイ履歴のキーワードと表示対象の更新 | `PlayHistoryWorkflowOwner.WaitForRefreshQueuesIdleAsync` | 呼出し時点でキューが空なら完了済みTaskが返り、その後に入る更新は含まない。 |
| 設定画面の操作 | `SettingsDialogViewModel.SettingsOperationCompletionTask` | 操作の成功は示さない。失敗・取消でも正常に完了するため、結果は別に表明する。操作の開始後に取得する。操作が受け付けられなかった場合はTaskが置き換わらず、先行する操作のTask（実行中なら未完了）のままになる。 |
| 起動後の背景処理が落ち着く | `StartupCompletionTestFixture.WaitForStartupBackgroundTerminalAsync` | 追加処理の表示が非活動で、スケジューラー全体が同時に待機状態になるまで待つ。必須の起動処理の成功は示さず、背景処理の失敗でも完了する。UIスレッドから呼ぶ。背景処理が始まる前に呼ぶと直ちに完了するため、必須の起動処理の終端を先に待つ。 |
| `MainWindow` の閉鎖 | `MainWindow.CloseCompletion` | 実際に閉鎖されたことは示さない。保存の判断で閉鎖を取り消した場合も完了する。閉鎖を要求した後に取得する。 |

### 共通補助の早見表

補助は [`TestSupport`](../../../tests/BeMusicSeeker.TestSupport) にあります。引数や例外の詳細は各型のXMLコメントを参照します。新しい補助を作る前に、この表と既存の補助を確認します。

#### 準備と資源

| 用途 | 補助と使用例 | 保証すること | 保証しないこと |
| --- | --- | --- | --- |
| ケース専用のファイル領域 | `using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);` | 固有のディレクトリを作り、`Dispose` でその領域だけを削除する。 | DB・Window・プロセスの終了。先に終わらせないと削除が失敗する。 |
| 専用の設定 | `TestSettingsFactory.CreateIsolatedSettings(values => …)` | 利用者の設定から独立し、専用ファイルへ実際に保存できる。 | 値の自動保存と、作成時点での設定ファイルの存在。領域はケースの終わりではなくテストホストの終わりに回収する。 |
| ケースの終わりに消す設定ファイル | `using var files = new SettingsFiles();` と `TestSettingsFactory.OpenSettings(files.Path)` | 保存と読戻しに使う領域をケースが所有する。 | 進行中の保存の終端。`Dispose` の前に `FlushAsync` か `StopAsync` で終える。 |
| 譜面の値 | `ChartTestValues.Empty() with { Path = path, Md5 = hash }` | 指定した値だけを持つ不変の譜面を作る。 | 譜面ファイルとDBの行。必要なら別に準備する。 |
| 実ライブラリ | `new TestBmsLibrary(databaseScope, songDbPath)` | 専用の設定を使い、既定でEverythingへ接続しない。宣言していない確認・通知を失敗として表す。 | 本番の起動処理。`BmsCharts` への代入はDBの行を作らない。UIの配送先は構築したスレッドで変わる。 |
| 画面の管理主体一式 | `MainWindowViewModelTestFactory.Create(settings)` | 専用の設定と共有ホストのDispatcherで構成を作る。 | Windowの表示、起動の完了、ライブラリの接続。設定編集の `Save` は何もしない。 |
| 固定した走査結果 | `CapturedChartFileScanner.FromFixture(…)` | 準備時に渡した譜面とリソースを走査結果として返す。 | 実際のファイル走査。準備後のファイルの変化も反映しない。 |
| 外部プロセス | `OwnedProcess` | 子孫と出力を一つの所有境界で回収する。 | 製品側の停止・期限の成立。回収できたことを製品の終了とみなさない。 |
| ループバックHTTP | `SingleRequestHttpServer` | 決めた回数の接続を受け、要求・送信・切断を観測できる。 | 回数を超えた接続への応答。待機と回収は[HTTP fixtureの待機と回収](test-runtime.md#http-fixtureの待機と回収)に従う。 |

#### UIと待機

| 用途 | 補助と使用例 | 保証すること | 保証しないこと |
| --- | --- | --- | --- |
| UIスケジューラーの既定 | `TestUiScheduler.CreateDefault()` | 共有ホストのスレッドで作ればそのDispatcherへ、それ以外ではその場で実行する。 | 共有ホストの外でのUIスレッドへの直列化。必要なら共有ホストのDispatcherを明示する。 |
| UIスケジューラーの一部の差替え | `ForwardingUiScheduler` を継承し、保留・拒否・観測する呼出しだけを上書きする | 上書きしない呼出しを、包んだスケジューラーへそのまま転送する。各メンバーは互いを経由しない。 | 上書きしていない入口からの配送の保留・観測。必要な入口をすべて上書きする。 |
| Taskの待機 | `TestUiDispatcherHost.AwaitTaskOnDispatcher(task, "段階名")` | Dispatcherを動かしながらTaskの終端を待ち、待機中の未処理例外も失敗にする。 | そのTaskに含まれない後続の表示。 |
| 成功通知の待機 | `TestUiDispatcherHost.AwaitNotificationAsync(notification, operation, "操作名")` | 操作の先行した失敗と、通知なしの終了を失敗にする。 | 通知の後の操作の終端。別に待って回収する。 |
| 表示の反映 | `TestUiDispatcherHost.ProcessQueuedPresentation()` | Loaded優先度以上の予約と、接続済みの画面の配置を反映する。 | Background優先度の予約、描画の完了、workerの処理。 |
| Background優先度までの消化 | `TestUiDispatcherHost.ProcessQueuedBackground()` | 呼出し前に積まれたBackground優先度以上の予約を実行する。 | 消化中に積まれたBackgroundの予約と、workerがまだ積んでいない予約。 |
| `async void` ハンドラーの終端 | `MainWindowEventCompletion.CaptureAsyncEventCompletion(() => item.IsSelected = true)` | 発生したハンドラーと、その継続の終端までを待てる。 | ハンドラーが別に始めて待たない処理。 |
| ロックに阻まれないことの確認 | `ConcurrencyProbe.AssertCompletesWhileHeld` | 保持したまま別スレッドの処理が完了することを確かめる。 | 処理の速さ。通常の完了待ちには使わない。 |
| Window・Popupの所有 | `TestUiDispatcherHost.RunWindowTest` と `TestWindowPresentationScope` | 画面外での表示と、表示範囲のWindow・HWNDの回収を行う。 | 機能処理のTaskの回収。 |
| `MainWindow` の寿命 | `MainWindowTestLifetime.Run` | 終了処理、`Closed`、共有リソースの復元までを回収する。 | 機能の操作の完了。本体で待つ。 |
| 一覧の投影の回収 | `RegularChartNavigationTestFixture.ProjectionTaskCollector` の `DrainPriorAsync` | 捕捉済みの投影と、待機中に加わった投影を終端まで待つ。 | まだ登録されていない投影。取り消された投影があると、失敗がなければ取消を返す。 |
| 重複画面の準備 | `RegularChartNavigationTestFixture.RunColdDuplicateFixture` | 専用のDB・実ライブラリ・画面の管理主体を渡し、終了時に回収する。渡された準備データの `StartDuplicate` で解析を始めると、解析の結果が確定した後の一覧更新の通知を保留する。`AwaitGate` で到達を待ち、`ReleaseProducer` で解放する。 | 補助を呼ぶだけでの保留と、開始時に表示中の画面の種類。画面の種類は[前提状態の確認](test-authoring.md#前提状態の確認)に従って表明する。 |
| 成績・順位の配送の順序 | `RegularScoreDeliveryTestFixture` の `Scheduler` | 予約した配送を `NextAsync`、`Run`、`Complete` で一段ずつ進める。 | 実Dispatcherでの優先度と再表示。 |

UI側の詳しい契約は[画面テストの分離](ui-test-isolation.md)が正本です。

#### ダイアログの窓口

| 用途 | 補助 | 注意 |
| --- | --- | --- |
| 画面の確認・通知が出ないはずのテスト | `UndeclaredDialogs.Create()` | Coreでは例外になり、製品が例外を捕捉する経路では到達が隠れうる。 |
| ライブラリの確認・通知が出ないはずのテスト | `UnexpectedBmsLibraryDialogService` | 確認は例外、待たない通知は記録になる。Coreの通知はケースではなくmoduleの終了時に失敗する。 |
| 通知の内容を表明するテスト | `FileDbReportRecordingDialogs` など記録用の窓口 | 確認へ自動で承諾を返すものがある。応答が結果を左右する場合は、返す値を確認する。 |

選び方は[ダイアログ窓口の接続](ui-test-isolation.md#ダイアログ窓口の接続)に従います。

### 完了する時機を変えるとき

同期で終わっていた処理を非同期にする、保存や通知を遅らせてまとめる、Taskが含む範囲を変える、通知の回数・順序・優先度を変える場合に適用します。共通補助の待ち方を変える場合も同じです。変更したファイルのテストだけでは、以前の時機に依存する別の機能のテストを見つけられません。

#### 影響するテストの検索

次の三つを `tests/` 全体から検索します。結果は作業中の確認に使い、台帳として残しません。

| 検索する対象 | 例 |
| --- | --- |
| 変更する操作・Task・通知・イベントの名前 | `FlushAsync`、`DuplicateDataReady` |
| その操作が更新する結果を直接読む箇所 | 保存先のファイル、`Rows`、ツリーの項目、DBの読取り |
| 上の二つを内部で使う共通補助の名前 | `AwaitViewPreparationsOnDispatcher`、`RunColdDuplicateFixture` |

```powershell
git grep -n -E 'DuplicateDataReady|PrepareDuplicateDataAsync|RunColdDuplicateFixture' -- tests
```

共通補助で見つかった場合は、その補助を呼ぶテストまで続けて検索します。製品側でも同じ名前を検索し、操作を間接的に起こす入口があれば、その入口の名前でも検索します。

見つけたテストごとに、待っている対象が変更後も表明する結果の確定を示すかを確認します。操作の直後に結果を読むテストと、否定の表明（変わらない、呼ばれない）をするテストは、成功したままでも確認します。否定の表明は、遅れた処理が届く前に読むと誤って成功します。

#### 必ず実行する範囲

レビュー前の局所検証では、次をすべて実行します。

- 検索で見つけた、変更する完了条件か結果に依存するテストのクラス。CoreとWindowsなど、moduleが分かれる場合は両方。
- 変更した共通補助を使うテストのクラス。利用箇所が多く選別できない場合は、そのmodule全体。
- 変更した操作の完了・失敗・取消を直接確かめるテスト。

実行方法は[直接MTP実行](testing.md#直接mtp実行)、コミット前の検証は[実行範囲の選択](testing.md#実行範囲の選択)に従います。局所検証の成功で `verify` を省略しません。

完了条件を変えた変更では、本書の表と、待ち方を説明する補助のXMLコメントも同じ変更で更新します。

## 実装とテストの対応

本書の表は既存の窓口の案内であり、表の文言を固定するテストは設けません。変更時に、次の実装の宣言・XMLコメント・処理と照合します。

| 仕様項目 | 実装箇所 | 確認方法 |
| --- | --- | --- |
| 一覧と保守結果 | [`RegularChartListOwner`](../../../BeMusicSeeker/ViewModels/ChartList/RegularChartListOwner.cs)、[`MainChartListViewModel`](../../../BeMusicSeeker/ViewModels/ChartList/MainChartListViewModel.cs)、[`MaintenanceTreeViewModel`](../../../BeMusicSeeker/ViewModels/Maintenance/MaintenanceTreeViewModel.cs) | [`RegularChartNavigationTests`](../../../tests/BeMusicSeeker.Windows.Tests/ChartList/RegularChartNavigationTests.cs)、[`MainWindowPackageMaintenanceWpfTests`](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/MainWindowPackageMaintenanceWpfTests.cs) が、配送・失効・削除の後の表示を待って確認する。 |
| プレイリスト | [`PlaylistWorkspaceViewModel`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistWorkspaceViewModel.cs)、[`PlaylistDetailBuildQueueCoordinator`](../../../BeMusicSeeker/ViewModels/Playlist/PlaylistDetailBuildQueueCoordinator.cs) | [`PlaylistWorkspaceDetailRefreshTests`](../../../tests/BeMusicSeeker.Core.Tests/Playlist/PlaylistWorkspaceDetailRefreshTests.cs)、[`MainWindowPlaylistWorkspaceWpfTests`](../../../tests/BeMusicSeeker.Windows.Tests/MainWindow/MainWindowPlaylistWorkspaceWpfTests.cs) が、詳細要求の終端と集計の表示を確認する。 |
| 設定の保存 | [`DeferredSettingsWriter`](../../../BeMusicSeeker/Properties/DeferredSettingsWriter.cs) | [`DeferredSettingsWriterTests`](../../../tests/BeMusicSeeker.Core.Tests/Settings/DeferredSettingsWriterTests.cs) が、自動保存、明示的な保存、失敗、停止を確認する。 |
| 導入・保守・起動・終了 | [`PackageInstallWorkflowOwner`](../../../BeMusicSeeker/ViewModels/Install/PackageInstallWorkflowOwner.cs)、[`ChartMaintenanceWorkflowOwner`](../../../BeMusicSeeker/ViewModels/Maintenance/ChartMaintenanceWorkflowOwner.cs)、[`StartupBackgroundTaskSchedulerOwner`](../../../BeMusicSeeker/ViewModels/Startup/StartupBackgroundTaskSchedulerOwner.cs)、[`MainWindow`](../../../BeMusicSeeker/Views/MainWindow/MainWindow.cs) | 各窓口のXMLコメントと処理を静的に照合する。 |
| 共通補助 | [`TestSupport/Components`](../../../tests/BeMusicSeeker.TestSupport/Components)、[`TestSupport/Wpf`](../../../tests/BeMusicSeeker.TestSupport/Wpf)、[`TestSupport/Files`](../../../tests/BeMusicSeeker.TestSupport/Files) | 各型のXMLコメントと処理を静的に照合する。UI側の補助を検査するテストは[画面テストの分離](ui-test-isolation.md#実装とテストの対応)に示す。 |
| 完了する時機を変えるときの検索と実行 | 本書の[完了する時機を変えるとき](#完了する時機を変えるとき) | レビューで、検索した名前、依存するテスト、実行結果の対応を確認する。 |

## 関連資料

[テスト設計](test-authoring.md)、[テストの実行基盤](test-runtime.md)、[画面テストの分離](ui-test-isolation.md)、[テストの実行と受入検証](testing.md)、[ワークフローと並行性](../core/workflow-concurrency.md)。
