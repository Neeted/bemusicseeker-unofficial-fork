using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views;
using BeMusicSeeker.Views.Dialogs;

namespace BeMusicSeeker.Tests;


public sealed partial class MainWindowPackageMaintenanceWpfTests
{
    /// <summary>保留rootと個別表示だけで検索下・一覧上へ現れ、他区分・概要では高さを残さず、履歴バーとも排他的に表示します。設定の切替えはボタンの後に並び、一行に収まらない幅では二つまとめて次の行へ移り、切れません。</summary>
    /// <remarks>実ApplyRowsからcompiled Bindingと実配置までを確認し、区分の分類判断は既存の一覧テストへ任せます。</remarks>
    [TestMethod]
    public void PendingInstallBar_TracksPresentedSectionAndCollapsesOutsidePending()
    {
        MainWindowPackageMaintenanceTestHarness.RunConstructorOnly(
            TestSettingsFactory.CreateIsolatedSettings(s => s.StartupSelectInstallPending = false),
            (scope, vm, window) =>
            {
                MainWindowPresentationTestHarness.ShowCompiledContent(scope, vm, window);
                var bar = (Border)window.FindName("pendingInstallOperationBar");
                var history = (Border)window.FindName("playHistorySummaryBar");
                var search = (Border)window.FindName("mainTableToolbar");
                var table = (CustomTableView)window.FindName("customTableView");
                (CheckBox keep, CheckBox auto) = PendingBarSettings(window);
                var pendingRoot = (TreeViewItem)window.FindName("treeViewItemInstallPending");
                PackageChartEntry entry = CreatePendingBarEntry("A");
                var package = ChartPackage.FromChartEntries([entry]);
                package.path = @"C:\pending-bar";
                pendingRoot.ItemsSource = new[] { package };
                pendingRoot.IsSelected = true;
                PresentPendingBarRows(vm, [LibraryChartRow.FromPackageChartEntry(entry)]);
                AssertVisiblePendingBar();
                pendingRoot.UpdateLayout();
                var child = pendingRoot.ItemContainerGenerator.ContainerFromIndex(0) as TreeViewItem;
                Assert.IsNotNull(child);
                child.IsSelected = true;
                PresentPendingBarRows(vm, [LibraryChartRow.FromPackageChartEntry(entry)]);
                AssertVisiblePendingBar();
                AssertSettingsWrapTogether();

                // 通常・導入済み・保守・playlist詳細・履歴は同じAuto行に余白を残しません。
                foreach (MainViewUpdateMode mode in new[] { MainViewUpdateMode.FolderFilterSelected,
                    MainViewUpdateMode.NewlyInstalledFolderSelected, MainViewUpdateMode.FullScanAllChartsFilterSelected,
                    MainViewUpdateMode.PlaylistFilterSelected, MainViewUpdateMode.PlayHistorySelected })
                {
                    PresentPendingBarRows(vm, [], mode);
                    AssertCollapsedPendingBar();
                }
                PresentPendingBarRows(vm, []);
                vm.PlaylistWorkspace.IsPlaylistSummaryMode = true;
                AssertCollapsedPendingBar();
                vm.PlaylistWorkspace.IsPlaylistSummaryMode = false;
                vm.PlayHistory.BeginRequest(PlayHistoryPeriodRequest.All(), string.Empty,
                    vm.PlayHistory.SelectedDisplayTargetIdentity, vm.PlayHistory.DisplayTargetRevision);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual(Visibility.Collapsed, bar.Visibility);
                Assert.AreEqual(Visibility.Visible, history.Visibility);
                vm.PlayHistory.Deactivate();
                TestUiDispatcherHost.ProcessQueuedPresentation();
                AssertVisiblePendingBar();

                void AssertSettingsWrapTogether()
                {
                    // バー自身の幅を指定し、フォント・画面・右ペインの最小幅に結果を左右されないようにします。
                    SetBarWidth(1200);
                    Rect last = BoundsInBar(PendingBarButtons(window)[^1]);
                    Rect wideKeep = BoundsInBar(keep);
                    Rect wideAuto = BoundsInBar(auto);
                    double wideHeight = bar.ActualHeight;
                    Assert.IsTrue(last.Right <= wideKeep.Left && wideKeep.Right <= wideAuto.Left, "ボタン、新規でも保留、自動整理の順に並びます。");
                    Assert.IsTrue(wideKeep.Top < last.Bottom && last.Top < wideKeep.Bottom && wideAuto.Top < last.Bottom && last.Top < wideAuto.Bottom,
                        "広い幅ではボタンと同じ行に並びます。");

                    // 自動整理だけが収まらない幅にして、片方だけが折り返す配置と区別します。
                    SetBarWidth(wideAuto.Right - 1);
                    last = BoundsInBar(PendingBarButtons(window)[^1]);
                    Rect narrowKeep = BoundsInBar(keep);
                    Rect narrowAuto = BoundsInBar(auto);
                    Assert.IsTrue(narrowKeep.Top >= last.Bottom && narrowAuto.Top >= last.Bottom, "二つとも次の行へ移ります。");
                    Assert.AreEqual(narrowKeep.Top + narrowKeep.Height / 2, narrowAuto.Top + narrowAuto.Height / 2, 1d);
                    Assert.IsTrue(narrowAuto.Right <= bar.ActualWidth);
                    Assert.AreEqual(wideKeep.Width, narrowKeep.Width, 0.5);
                    Assert.AreEqual(wideAuto.Width, narrowAuto.Width, 0.5);
                    Assert.IsTrue(bar.ActualHeight > wideHeight);
                    AssertVisiblePendingBar();
                    bar.ClearValue(FrameworkElement.WidthProperty);
                    AssertVisiblePendingBar();
                }
                void SetBarWidth(double width)
                {
                    bar.Width = width;
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    bar.UpdateLayout();
                }
                Rect BoundsInBar(FrameworkElement element)
                    => new(element.TranslatePoint(new Point(), bar), new Size(element.ActualWidth, element.ActualHeight));
                void AssertVisiblePendingBar()
                {
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    bar.UpdateLayout();
                    Assert.AreEqual(Visibility.Visible, bar.Visibility);
                    Assert.IsTrue(bar.ActualHeight > 0);
                    Assert.IsTrue(bar.IsAncestorOf(keep) && bar.IsAncestorOf(auto));
                    Assert.IsTrue(keep.IsVisible && auto.IsVisible);
                    Assert.AreEqual(Visibility.Collapsed, history.Visibility);
                    var parent = (Grid)bar.Parent;
                    double top = bar.TranslatePoint(new Point(), parent).Y;
                    Assert.IsTrue(top >= search.TranslatePoint(new Point(), parent).Y + search.ActualHeight);
                    Assert.IsTrue(top + bar.ActualHeight <= table.TranslatePoint(new Point(), parent).Y);
                }
                void AssertCollapsedPendingBar()
                {
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    ((Grid)bar.Parent).UpdateLayout();
                    Assert.AreEqual(Visibility.Collapsed, bar.Visibility);
                    Assert.IsFalse(keep.IsVisible || auto.IsVisible);
                    Assert.AreEqual(0d, ((Grid)bar.Parent).RowDefinitions[Grid.GetRow(bar)].ActualHeight,
                        "同じ行の履歴バーが非表示のときは空白を残しません。");
                }
            }, installTreeTerminal: new MainWindowInstallTreeTerminal((_, _) => Task.FromResult(true)));
    }

    /// <summary>未選択・単一・複数・解除・差替え・空化・並替えで実Bindingの有効状態と現在の要求が一致し、フォーカス要求後も選択を維持し、未選択の兄弟を追加しません。</summary>
    /// <remarks>導入で選択中のpackageが保留から外れた場合だけ、一覧の選択解除とツリーの選択計画が適用されます（外れない導入では変えません）。実Button.Clickから選択譜面用terminalへの要求を観測し、推定/導入/クリア本体とreceiptは既存の下位・代表フローテストが担当します。</remarks>
    [TestMethod]
    public void PendingInstallBar_UsesCurrentBoundSelectionAndPreservesMultipleRowsAfterFocusRequest()
    {
        var estimates = new List<PendingInstallDestinationSearchRequest>();
        var installs = new List<PendingInstallPackageOperationRequest>();
        var clears = new List<PendingInstallDestinationClearRequest>();
        var firstCandidates = new List<FirstInstallCandidateRequest>();
        int packageInstalls = 0;
        int repairs = 0;
        var installCompletion = new TaskCompletionSource<PendingPackageMutationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task installEvent = Task.CompletedTask;
        MainWindowPackageMaintenanceTestHarness.RunConstructorOnly(
            TestSettingsFactory.CreateIsolatedSettings(s => s.StartupSelectInstallPending = false),
            (scope, vm, window) =>
            {
                MainWindowPresentationTestHarness.ShowCompiledContent(scope, vm, window);
                var table = (CustomTableView)window.FindName("customTableView");
                Button[] buttons = PendingBarButtons(window);
                CollectionAssert.AreEqual(buttons, ((Panel)buttons[0].Parent).Children.OfType<Button>().ToArray());
                var installButton = (Button)window.FindName("pendingInstallExecuteButton");
                var clearButton = (Button)window.FindName("pendingInstallClearButton");
                PackageChartEntry[] entries = [CreatePendingBarEntry("A"), CreatePendingBarEntry("B"), CreatePendingBarEntry("Sibling")];
                LibraryChartRow[] rows = entries.Select(entry => LibraryChartRow.FromPackageChartEntry(entry)).ToArray();
                var package = ChartPackage.FromChartEntries(entries);
                package.path = @"C:\pending-bar";
                var pendingRoot = (TreeViewItem)window.FindName("treeViewItemInstallPending");
                pendingRoot.ItemsSource = new[] { package };
                pendingRoot.UpdateLayout();
                var child = pendingRoot.ItemContainerGenerator.ContainerFromIndex(0) as TreeViewItem;
                Assert.IsNotNull(child);
                child.IsSelected = true;
                PresentPendingBarRows(vm, rows);
                try
                {
                    AssertBarEnabled(false);
                    table.SelectRowsByPredicate(row => ReferenceEquals(row, rows[0]));
                    AssertBarEnabled(true);
                    table.SelectRowsByPredicate(row => ReferenceEquals(row, rows[0]) || ReferenceEquals(row, rows[1]));
                    AssertBarEnabled(true);
                    foreach (Button button in buttons)
                    {
                        Assert.IsTrue(button.Focusable);
                        // 非活性表示ではOSの取得成功を条件にせず、実ボタンへのフォーカス要求後の選択を観測します。
                        Keyboard.Focus(button);
                        TestUiDispatcherHost.ProcessQueuedPresentation();
                        CollectionAssert.AreEquivalent(rows[..2], table.GetSelectedRowsSnapshot().Cast<LibraryChartRow>().ToArray());
                    }
                    ClickPendingBar(buttons[0]);
                    Assert.AreEqual(1, estimates.Count);
                    Assert.AreEqual(InstallEstimationCandidatePolicy.RelatedOnly, estimates[0].CandidatePolicy);
                    CollectionAssert.AreEqual(entries[..2], estimates[0].PackageTargets.Select(t => t.PackageEntry).ToArray());
                    Assert.AreEqual(0, installs.Count, "推定後の自動導入はありません。");
                    ClickPendingBar((Button)window.FindName("pendingInstallFirstCandidateButton"));
                    CollectionAssert.AreEqual(entries[..2], firstCandidates.Single().Entries.ToArray());
                    Assert.IsFalse(firstCandidates[0].IsOwnedChartEdit);
                    Assert.AreEqual(1, estimates.Count);
                    Assert.AreEqual(0, installs.Count);
                    Assert.AreEqual(0, clears.Count);
                    ClickPendingBar(clearButton);
                    CollectionAssert.AreEqual(entries[..2], clears.Single().PackageTargets.Select(t => t.PackageEntry).ToArray());
                    Assert.AreEqual(0, repairs);
                    table.SelectRowsByPredicate(_ => false);
                    AssertBarEnabled(false);
                    // RaiseEventでも入口自身が空選択を拒否し、左の個別packageへ補完しません。
                    foreach (Button button in buttons) { ClickPendingBar(button); }
                    Assert.AreEqual(1, estimates.Count);
                    Assert.AreEqual(1, clears.Count);
                    Assert.AreEqual(0, installs.Count);

                    vm.MainChartList.SetRows(new List<LibraryChartRow> { rows[2] }, updateSummary: false);
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    AssertBarEnabled(false);
                    table.SelectRowsByPredicate(_ => true);
                    ClickPendingBar(buttons[0]);
                    Assert.AreSame(entries[2], estimates[^1].PackageTargets.Single().PackageEntry);
                    // 行の並替え後の選択保持/解除そのものは固定せず、現在の実選択を要求へ渡します。
                    vm.MainChartList.SetRows(new List<LibraryChartRow> { rows[2], rows[1], rows[0] }, updateSummary: false);
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    AssertBarEnabled(table.GetSelectedRowsSnapshot().Count > 0);
                    table.SelectRowsByPredicate(row => ReferenceEquals(row, rows[1]));
                    ClickPendingBar(buttons[0]);
                    Assert.AreSame(entries[1], estimates[^1].PackageTargets.Single().PackageEntry);
                    vm.MainChartList.SetRows(new List<LibraryChartRow>(), updateSummary: false);
                    AssertBarEnabled(false);
                    PresentPendingBarRows(vm, rows);
                    table.SelectRowsByPredicate(row => ReferenceEquals(row, rows[0]) || ReferenceEquals(row, rows[1]));
                    // 実変更活動中の全入口は終端へ到達せず、解放だけでは予約実行されません。
                    int estimateCount = estimates.Count;
                    using (vm.ChartMutationActivity.Enter())
                    {
                        foreach (Button button in buttons) { ClickPendingBar(button); }
                        Assert.AreEqual(estimateCount, estimates.Count);
                        Assert.AreEqual(1, clears.Count);
                        Assert.AreEqual(0, installs.Count);
                    }
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    Assert.AreEqual(estimateCount, estimates.Count);
                    Assert.AreEqual(0, installs.Count);
                    installEvent = MainWindowEventCompletion.CaptureAsyncEventCompletion(
                        () => installButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, installButton)));
                    Assert.IsFalse(installEvent.IsCompleted);
                    Assert.AreEqual(PendingInstallPackageOperationKind.ManualInstall, installs.Single().Kind);
                    CollectionAssert.AreEqual(entries[..2], installs.Single().Targets.Select(t => t.PackageEntry).ToArray());
                    Assert.AreEqual(0, packageInstalls);
                    Assert.IsTrue(child.IsSelected, "導入完了前はツリー選択を移しません。");
                    // 実際の導入は区画からパッケージを外す。外れた場合だけ、一覧の選択解除とツリーの選択計画（最後のpackageからrootへ）が適用される。
                    pendingRoot.ItemsSource = Array.Empty<ChartPackage>();
                    installCompletion.SetResult(PendingPackageMutationResult.CompletedFor(PackageCatalogSection.Pending));
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(installEvent, "pending-bar install consumer");
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    Assert.AreEqual(0, table.GetSelectedRowsSnapshot().Count);
                    AssertBarEnabled(false);
                    Assert.IsTrue(pendingRoot.IsSelected, "実view terminalが既存の最後のpackageからrootへのplanを適用します。");
                    PresentPendingBarRows(vm, []);
                    AssertBarEnabled(false);
                    Assert.IsTrue(BindingOperations.IsDataBound(table, CustomTableView.ItemsSourceProperty));

                    PresentPendingBarRows(vm, rows, MainViewUpdateMode.FolderFilterSelected);
                    table.SelectRowsByPredicate(_ => true);
                    foreach (Button button in buttons) { ClickPendingBar(button); }
                    Assert.AreEqual(estimateCount, estimates.Count);
                    Assert.AreEqual(1, installs.Count);
                    Assert.AreEqual(1, clears.Count);
                    Assert.AreEqual(1, firstCandidates.Count, "空選択・活動中・他区分の押下では要求を作りません。");
                }
                finally
                {
                    installCompletion.TrySetResult(PendingPackageMutationResult.Rejected);
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(installEvent, "pending-bar install cleanup");
                }
                void AssertBarEnabled(bool enabled)
                {
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    foreach (Button button in buttons) { Assert.AreEqual(enabled, button.IsEnabled); }
                }
            },
            pendingInstallEstimationTerminal: new MainWindowPendingInstallEstimationTerminal(
                (_, _) => Task.CompletedTask, request => { estimates.Add(request); return Task.CompletedTask; },
                request => { clears.Add(request); return Task.CompletedTask; }, _ => Task.CompletedTask,
                request => { firstCandidates.Add(request); return Task.CompletedTask; }),
            pendingInstallationTerminal: new MainWindowPendingInstallationTerminal(
                _ => { packageInstalls++; return Task.FromResult(PendingPackageMutationResult.Rejected); },
                _ => { packageInstalls++; return Task.FromResult(PendingPackageMutationResult.Rejected); },
                request => { installs.Add(request); return installCompletion.Task; }),
            installedLocationRepairTerminal: new MainWindowInstalledLocationRepairTerminal(
                _ => { repairs++; return Task.CompletedTask; }, _ => { repairs++; return Task.CompletedTask; }, _ => { repairs++; return Task.CompletedTask; },
                _ => { repairs++; return Task.CompletedTask; }),
            installTreeTerminal: new MainWindowInstallTreeTerminal((_, _) => Task.FromResult(true)));
    }

    /// <summary>設定の切替えは未選択でも使え、切り替えた時点で対応する項目だけを保存し、設定画面側の値と双方向に一致します。一覧の選択とボタンの有効条件は変えず、自動整理をオンに戻しても確認しません。保存に失敗した切替えは保存済みの表示へ戻して一度だけ通知し、その後も連動します。</summary>
    /// <remarks>項目の取違え、片方向の接続、表示だけが切り替わる誤り、復元でのBindingの喪失を、実コントロールと実ファイルで検出します。自動整理のViewModel単体の保存と失敗は <c>SettingsDialogBehaviorTests</c> が分担します。</remarks>
    [TestMethod]
    public void PendingInstallBar_SettingShortcutsSaveImmediatelyAndRevertOnSaveFailure()
    {
        using var files = new SettingsFiles();
        Settings values = TestSettingsFactory.OpenSettings(files.Path);
        values.StartupSelectInstallPending = false;
        values.KeepInstallablePackagesPending = false;
        values.AutoCleanTempDirectory = true;
        values.Save();
        var dialogs = new SettingsDialogHarness.RecordingDialogService
        {
            MessageResult = UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK)
        };
        MainWindowPackageMaintenanceTestHarness.RunConstructorOnly(
            values,
            (scope, vm, window) =>
            {
                MainWindowPresentationTestHarness.ShowCompiledContent(scope, vm, window);
                var table = (CustomTableView)window.FindName("customTableView");
                Button[] buttons = PendingBarButtons(window);
                (CheckBox keep, CheckBox auto) = PendingBarSettings(window);
                LibraryChartRow[] rows = [LibraryChartRow.FromPackageChartEntry(CreatePendingBarEntry("A")), LibraryChartRow.FromPackageChartEntry(CreatePendingBarEntry("B"))];
                PresentPendingBarRows(vm, rows);
                Assert.AreEqual(0, table.GetSelectedRowsSnapshot().Count);
                Assert.IsTrue(keep.IsEnabled && auto.IsEnabled);
                AssertSettings(expectedKeep: false, expectedAuto: true);
                AssertButtonsEnabled(false);

                Toggle(keep);
                AssertSettings(expectedKeep: true, expectedAuto: true);
                Toggle(auto);
                AssertSettings(expectedKeep: true, expectedAuto: false);
                AssertButtonsEnabled(false);

                vm.SettingDialog.KeepInstallablePackagesPending = false;
                vm.SettingDialog.AutoCleanTempDirectory = true;
                AssertSettings(expectedKeep: false, expectedAuto: true);

                table.SelectRowsByPredicate(_ => true);
                AssertButtonsEnabled(true);
                Toggle(keep);
                Toggle(auto);
                AssertSettings(expectedKeep: true, expectedAuto: false);
                Toggle(auto);
                AssertSettings(expectedKeep: true, expectedAuto: true);
                CollectionAssert.AreEquivalent(rows, table.GetSelectedRowsSnapshot().Cast<LibraryChartRow>().ToArray());
                AssertButtonsEnabled(true);
                Assert.AreEqual(0, dialogs.MessageCount);

                using (File.Open(files.Path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    Toggle(keep);
                    AssertRejected(expectedMessages: 1);
                    Toggle(auto);
                    AssertRejected(expectedMessages: 2);
                }
                AssertSettings(expectedKeep: true, expectedAuto: true);

                Toggle(keep);
                Toggle(auto);
                AssertSettings(expectedKeep: false, expectedAuto: false);
                vm.SettingDialog.KeepInstallablePackagesPending = true;
                vm.SettingDialog.AutoCleanTempDirectory = true;
                AssertSettings(expectedKeep: true, expectedAuto: true);
                Assert.AreEqual(2, dialogs.MessageCount);
                Assert.AreEqual(0, dialogs.ConfirmationCount);

                // 保存は切替えの中で同期に終わるため、画面への反映だけを待ちます。
                static void Toggle(CheckBox box)
                {
                    ((IToggleProvider)new CheckBoxAutomationPeer(box)).Toggle();
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                }
                void AssertSettings(bool expectedKeep, bool expectedAuto)
                {
                    AssertDisplayed(expectedKeep, expectedAuto);
                    Settings saved = TestSettingsFactory.OpenSettings(files.Path);
                    Assert.AreEqual(expectedKeep, saved.KeepInstallablePackagesPending);
                    Assert.AreEqual(expectedAuto, saved.AutoCleanTempDirectory);
                }
                void AssertDisplayed(bool expectedKeep, bool expectedAuto)
                {
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    Assert.AreEqual(expectedKeep, keep.IsChecked);
                    Assert.AreEqual(expectedAuto, auto.IsChecked);
                    Assert.AreEqual(expectedKeep, vm.SettingDialog.KeepInstallablePackagesPending);
                    Assert.AreEqual(expectedAuto, vm.SettingDialog.AutoCleanTempDirectory);
                }
                void AssertRejected(int expectedMessages)
                {
                    AssertDisplayed(expectedKeep: true, expectedAuto: true);
                    Assert.AreEqual(expectedMessages, dialogs.MessageCount);
                    Assert.AreEqual(Resources.Error, dialogs.LastMessageCaption);
                    StringAssert.Contains(dialogs.LastMessageText, files.Path);
                }
                void AssertButtonsEnabled(bool enabled)
                {
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    foreach (Button button in buttons) { Assert.AreEqual(enabled, button.IsEnabled); }
                }
            },
            dialogService: dialogs);
    }

    /// <summary>6言語の実切替で短縮名と正式tooltip/Automation名が更新され、バー自身の背景がLight/Darkの意味brushへ追従し、ボタンと設定のチェックボックスが共通スタイルの見た目を保ちます。右ペインの最小幅でも、どの言語の短縮名もバーの幅に収まります。</summary>
    /// <remarks>辞書のキー/非空/整合はLocalizationResourceParityTestsへ分担し、ここではResourceServiceとthemeからcompiled Bindingへの接続だけを確認します。ボタンの配色・状態のテーマ追従は共通スタイルの既存テスト(SettingsControlPresentationTests・DialogPresentationTests)が担当し、画面内に旧スタイル（個別の配色・テンプレート・無効時の不透明度）を残さないことをここで確認します。</remarks>
    [TestMethod]
    public void PendingInstallBar_UpdatesLocalizedNamesAndThemeBrushes()
    {
        MainWindowPackageMaintenanceTestHarness.RunConstructorOnly(
            TestSettingsFactory.CreateIsolatedSettings(s => s.StartupSelectInstallPending = false),
            (scope, vm, window) =>
            {
                CultureInfo? previousCulture = Resources.Culture;
                string previousTheme = Settings.Default.AppearanceTheme;
                MainWindowPresentationTestHarness.ShowCompiledContent(scope, vm, window);
                var bar = (Border)window.FindName("pendingInstallOperationBar");
                var table = (CustomTableView)window.FindName("customTableView");
                Button[] buttons = PendingBarButtons(window);
                PresentPendingBarRows(vm, [LibraryChartRow.FromPackageChartEntry(CreatePendingBarEntry("A"))]);
                table.SelectRowsByPredicate(_ => true);
                (CheckBox keep, CheckBox auto) = PendingBarSettings(window);
                AssertToolbarKeepsCanonicalPresentation(buttons, keep);
                AssertToolbarKeepsCanonicalPresentation([], auto);
                try
                {
                    Window.GetWindow(bar).Width = 600;
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    ColumnDefinition rightPane = ((Grid)bar.Parent).ColumnDefinitions[Grid.GetColumn(bar)];
                    Assert.AreEqual(rightPane.MinWidth, rightPane.ActualWidth, 0.5, "右ペインが最小幅であることを前提にします。");
                    foreach (string culture in new[] { "ja-JP", "en-US", "fr-FR", "ko-KR", "zh-CN", "zh-TW" })
                    {
                        ResourceService.Current.ChangeCulture(culture);
                        TestUiDispatcherHost.ProcessQueuedPresentation();
                        string[] labels = [Resources.Pending_install_estimate, Resources.Pending_install_first_candidate, Resources.Install, Resources.Pending_install_clear];
                        string[] formalNames = [Resources.Estimate_install_loc, Resources.Set_first_install_candidate, Resources.Install_to_estimation, Resources.Clear_estimation];
                        for (int i = 0; i < buttons.Length; i++)
                        {
                            Assert.AreEqual(labels[i], buttons[i].Content);
                            Assert.AreEqual(formalNames[i], buttons[i].ToolTip);
                            Assert.AreEqual(formalNames[i], AutomationProperties.GetName(buttons[i]));
                        }
                        Assert.AreEqual(Resources.Pending_install_keep_new, keep.Content);
                        Assert.AreEqual(Resources.Pending_install_keep_new_tooltip, keep.ToolTip);
                        Assert.AreEqual(Resources.Pending_install_auto_clean_temp, auto.Content);
                        Assert.AreEqual(Resources.Pending_install_auto_clean_temp_tooltip, auto.ToolTip);
                        bar.UpdateLayout();
                        foreach (CheckBox box in new[] { keep, auto })
                        {
                            Assert.IsTrue(box.TranslatePoint(new Point(box.ActualWidth, 0), bar).X <= bar.ActualWidth, $"{culture}: {box.Name}");
                        }
                    }
                    foreach (string theme in new[] { AppThemeService.Light, AppThemeService.Dark })
                    {
                        AppThemeService.ApplyTheme(theme);
                        TestUiDispatcherHost.ProcessQueuedPresentation();
                        Assert.AreSame(bar.FindResource("App.SurfaceBrush"), bar.Background);
                    }
                }
                finally
                {
                    ResourceService.Current.ChangeCulture(previousCulture?.Name ?? "en-US");
                    Resources.Culture = previousCulture;
                    AppThemeService.ApplyTheme(previousTheme);
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                }
            });
    }

    private static PackageChartEntry CreatePendingBarEntry(string name)
        => PackageChartEntry.FromChart(ChartTestValues.Empty() with
        {
            Path = @"C:\pending-bar\" + name + ".bms",
            Md5 = name.PadRight(32, 'a'),
            RawTitle = name
        });

    private static Button[] PendingBarButtons(MainWindow window)
        => [(Button)window.FindName("pendingInstallEstimateButton"), (Button)window.FindName("pendingInstallFirstCandidateButton"), (Button)window.FindName("pendingInstallExecuteButton"), (Button)window.FindName("pendingInstallClearButton")];

    private static (CheckBox Keep, CheckBox Auto) PendingBarSettings(MainWindow window)
        => ((CheckBox)window.FindName("pendingInstallKeepNewCheckBox"), (CheckBox)window.FindName("pendingInstallAutoCleanTempCheckBox"));

    private static void PresentPendingBarRows(MainWindowViewModel vm, LibraryChartRow[] rows,
        MainViewUpdateMode mode = MainViewUpdateMode.PendingInstallFolderSelected)
    {
        vm.MainChartList.ApplyRows(new MainChartListRowsApplyRequest
        {
            Rows = rows,
            ColumnsSettings = new CustomTableColumnSettings(CustomTableColumnSettings.ViewKind.INSTALL),
            SelectionPolicy = MainChartListSelectionPolicy.Reset,
            Summary = MainChartListSummaryUpdate.Preserve(),
            Stopwatch = Stopwatch.StartNew(),
            OperationContextMode = mode
        });
        TestUiDispatcherHost.ProcessQueuedPresentation();
    }

    private static void ClickPendingBar(Button button)
    {
        Task completion = MainWindowEventCompletion.CaptureAsyncEventCompletion(
            () => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button)));
        TestUiDispatcherHost.AwaitTaskOnDispatcher(completion, "pending-bar click consumer");
    }

}
