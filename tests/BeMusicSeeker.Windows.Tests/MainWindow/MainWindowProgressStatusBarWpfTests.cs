using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.Update;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views;
using BeMusicSeeker.Views.Dialogs;

namespace BeMusicSeeker.Tests;


/// <remarks>行の受付・世代・集計はOperationProgressHubの下位ケースが担い、実Windowではcompiled表示と行ボタンの接続を確認します。MainWindowTestLifetimeで共有Resourcesを所有するため並列実行しません。</remarks>
[TestClass]
[TestCategory("Windows.Shell")]
[DoNotParallelize]
public sealed class MainWindowProgressStatusBarWpfTests
{
    public TestContext TestContext { get; set; } = null!;

    /// <summary>16件の並行取得を実テンプレートで描画し、子領域だけを末尾までスクロールしても全体取消・他作業・表示高さを保つことを確認します。</summary>
    [TestMethod]
    public void PlaylistCollectionRows_ScrollSixteenActivitiesWithoutHidingParentOrOtherWork()
    {
        int cancelRequests = 0;
        var terminals = new MainWindowProgressStatusBarTerminals(_ => { }, _ => { }, _ => cancelRequests++, () => { }, _ => { }, _ => { });
        RunConstructorOnlyWithStatusBarTerminals(terminals, (viewModel, window, host) =>
        {
            OperationProgressHubViewModel hub = viewModel.ProgressHub;
            hub.UpdateInstallEstimationProgress(new() { IsActive = true, TotalWorkCount = 2, CurrentDisplayName = "independent.bms" });
            PlaylistCollectionActivity[] activities = [.. Enumerable.Range(1, 16).Select(i =>
                new PlaylistCollectionActivity(i.ToString(), PlaylistCollectionStage.Download, "host", $"song-{i}.zip", 1, i == 16 ? null : 42))];
            void UpdateCollection(int completed) => hub.UpdatePlaylistUrlDownloadStatus(new(true, 32, completed, "", true,
                PlaylistUrlAcquisitionKind.ExternalPackageLookup, activities));
            UpdateCollection(2);
            host.UpdateLayout();
            StatusBar status = GetNamedElement<StatusBar>(window, "progressStatusBar");
            ScrollViewer viewer = FindVisualChildren<ScrollViewer>(status).Single(scroll => scroll.ScrollableHeight > 0);
            Assert.IsTrue(viewer.ViewportHeight < viewer.ExtentHeight);
            double boundedHeight = status.ActualHeight;
            viewer.ScrollToBottom();
            UpdateCollection(3);
            host.UpdateLayout();
            Assert.IsGreaterThan(0d, viewer.VerticalOffset);
            Assert.AreEqual(boundedHeight, status.ActualHeight);
            ItemsControl children = GetNamedElement<ItemsControl>(window, "collectionActivityRows");
            ProgressBar last = FindVisualChildren<ProgressBar>(children).Single(bar =>
                ((OperationProgressRow)bar.DataContext).Detail.Contains("song-16.zip"));
            Assert.IsTrue(last.IsIndeterminate);
            double lastY = last.TranslatePoint(new Point(), viewer).Y;
            Assert.IsTrue(lastY >= 0 && lastY < viewer.ActualHeight);
            Assert.IsTrue(FindVisualChildren<ProgressBar>(children).Any(bar => !bar.IsIndeterminate && bar.Maximum == 42));
            ItemsControl parents = GetNamedElement<ItemsControl>(window, "progressRows");
            Assert.IsTrue(FindVisualChildren<ProgressBar>(parents).Any(bar => bar.IsVisible && ((OperationProgressRow)bar.DataContext).Key == "estimate"));
            Button cancel = FindVisualChildren<Button>(parents).Single(button => button.IsVisible && ((OperationProgressRow)button.DataContext).Key == "url");
            cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, cancel));
            Assert.AreEqual(1, cancelRequests);
            hub.UpdatePlaylistUrlDownloadStatus(PlaylistUrlDownloadStatusSnapshot.Inactive);
            host.UpdateLayout();
            Assert.IsFalse(viewer.IsVisible);
            Assert.IsTrue(status.ActualHeight < boundedHeight);
        });
    }

    /// <summary>共通のテンプレートと実効色が同じボタンで明暗往復に追従し、従来の取消付き一行の高さを保つことを確認します。</summary>
    [TestMethod]
    public void ProgressCancelButton_FollowsCanonicalThemeAndKeepsLegacyOneRowHeight()
    {
        var terminals = new MainWindowProgressStatusBarTerminals(_ => { }, _ => { }, _ => { }, () => { }, _ => { }, _ => { });
        RunConstructorOnlyWithStatusBarTerminals(terminals, (viewModel, window, host) =>
        {
            string previousTheme = Settings.Default.AppearanceTheme;
            try
            {
                AppThemeService.ApplyTheme(AppThemeService.Light);
                Assert.IsEmpty(viewModel.ProgressHub.Rows);
                viewModel.ProgressHub.UpdatePlaylistUrlDownloadStatus(new(true, 2, 1, "first.zip", true,
                    PlaylistUrlAcquisitionKind.UrlDownload, executionId: 1));
                TestUiDispatcherHost.ProcessQueuedPresentation();
                StatusBar status = GetNamedElement<StatusBar>(window, "progressStatusBar");
                Button FindCancel() => FindVisualChildren<Button>(status).Single(button => button.IsVisible);
                Button cancel = FindCancel();
                var compact = (Style)cancel.FindResource("App.Canonical.CompactButtonStyle");
                Assert.AreSame(compact, cancel.Style.BasedOn);
                Assert.AreEqual(0d, cancel.MinHeight);
                Assert.AreEqual(70d, cancel.MinWidth);
                Assert.AreEqual(new Thickness(8, 0, 0, 0), cancel.Margin);
                Assert.AreEqual(new Thickness(8, 1, 8, 1), cancel.Padding);
                Assert.AreEqual(ClickMode.Release, cancel.ClickMode);

                (Color Background, Color Foreground, Color Border) ReadColors()
                {
                    Assert.AreSame(cancel, FindCancel());
                    Assert.AreSame(cancel.FindResource("App.Canonical.ButtonTemplate"), cancel.Template);
                    var chrome = (Border)cancel.Template.FindName("ButtonChrome", cancel);
                    Color background = ((SolidColorBrush)chrome.Background).Color;
                    Color foreground = ((SolidColorBrush)cancel.Foreground).Color;
                    Color border = ((SolidColorBrush)chrome.BorderBrush).Color;
                    string backgroundKey = cancel.IsMouseOver ? "App.ControlHoverBrush" : "App.ControlBackgroundBrush";
                    Assert.AreEqual(((SolidColorBrush)cancel.FindResource(backgroundKey)).Color, background);
                    Assert.AreEqual(((SolidColorBrush)cancel.FindResource("App.TextBrush")).Color, foreground);
                    Assert.AreEqual(((SolidColorBrush)cancel.FindResource("App.BorderBrush")).Color, border);
                    return (background, foreground, border);
                }

                (Color Background, Color Foreground, Color Border) light = ReadColors();
                double canonicalHeight = status.ActualHeight;
                Assert.IsGreaterThan(0d, canonicalHeight);
                Style canonicalStyle = cancel.Style;
                // 変更前の取消が可視の行と同じ実体・幅・文言で、従来のButtonの測定値を得ます。
                var legacyStyle = new Style(typeof(Button));
                legacyStyle.Setters.Add(new Setter(FrameworkElement.FocusVisualStyleProperty, new DynamicResourceExtension("App.FocusVisualStyle")));
                cancel.Style = legacyStyle;
                host.UpdateLayout();
                Assert.AreEqual(canonicalHeight, status.ActualHeight, "取消がある一行の実測高を保ちます。");
                cancel.Style = canonicalStyle;

                AppThemeService.ApplyTheme(AppThemeService.Dark);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                (Color Background, Color Foreground, Color Border) dark = ReadColors();
                Assert.AreNotEqual(light.Background, dark.Background);
                Assert.AreNotEqual(light.Foreground, dark.Foreground);
                AppThemeService.ApplyTheme(AppThemeService.Light);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual(light, ReadColors());
                Assert.AreEqual(canonicalHeight, status.ActualHeight);
            }
            finally { AppThemeService.ApplyTheme(previousTheme); }
        });
    }

    /// <summary>Hubの同一実行・別行の通知で取消ボタンを保持し、取消不可・終端・直接交代で退役したボタンの操作を拒否します。</summary>
    [TestMethod]
    public void ProgressCancelButton_KeepsSameExecutionAndRetiresUnavailableOrReplacedRows()
    {
        var cancellations = new List<long>();
        var terminals = new MainWindowProgressStatusBarTerminals(_ => { }, _ => { }, cancellations.Add, () => { }, _ => { }, _ => { });
        RunConstructorOnlyWithStatusBarTerminals(terminals, (viewModel, window, _) =>
        {
            OperationProgressHubViewModel hub = viewModel.ProgressHub;
            ItemsControl rows = GetNamedElement<ItemsControl>(window, "progressRows");
            Button? FindCancel() => FindVisualChildren<Button>(rows).SingleOrDefault(button => button.IsVisible);
            void UpdateUrl(long executionId, int completed, bool canCancel = true)
            {
                hub.UpdatePlaylistUrlDownloadStatus(new(true, 9, completed, $"file-{completed}.zip", canCancel,
                    PlaylistUrlAcquisitionKind.UrlDownload, executionId: executionId));
                TestUiDispatcherHost.ProcessQueuedPresentation();
            }
            static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));

            Assert.IsNull(FindCancel());
            UpdateUrl(10, 1);
            Button? first = FindCancel();
            Assert.IsNotNull(first);
            Point position = first.TranslatePoint(new Point(), rows);
            Assert.AreEqual(1d, FindVisualChildren<ProgressBar>(rows).Single(bar => bar.IsVisible).Value);
            UpdateUrl(10, 2);
            Assert.AreSame(first, FindCancel());
            Assert.AreEqual(position, first.TranslatePoint(new Point(), rows));
            TextBlock label = FindVisualChildren<TextBlock>(rows).Single(text => text.Inlines.Count != 0 && text.DataContext is OperationProgressRow);
            StringAssert.Contains(label.Text, "file-2.zip");
            StringAssert.Contains((string)((Grid)VisualTreeHelper.GetParent(label)).ToolTip, "file-2.zip");
            Assert.AreEqual(2d, FindVisualChildren<ProgressBar>(rows).Single(bar => bar.IsVisible).Value);
            hub.UpdateInstallEstimationProgress(new() { IsActive = true, TotalWorkCount = 4, CurrentDisplayName = "first.bms" });
            TestUiDispatcherHost.ProcessQueuedPresentation();
            ProgressBar estimate = FindVisualChildren<ProgressBar>(rows).Single(bar => ((OperationProgressRow)bar.DataContext).Key == "estimate");
            Assert.AreSame(first, FindCancel());
            position = first.TranslatePoint(new Point(), rows);
            hub.UpdateInstallEstimationProgress(new() { IsActive = true, TotalWorkCount = 4, CompletedWorkCount = 3, CurrentDisplayName = "other.bms" });
            TestUiDispatcherHost.ProcessQueuedPresentation();
            Assert.AreSame(first, FindCancel());
            Assert.AreEqual(position, first.TranslatePoint(new Point(), rows));
            Assert.AreSame(estimate, FindVisualChildren<ProgressBar>(rows).Single(bar => ((OperationProgressRow)bar.DataContext).Key == "estimate"));
            Assert.AreEqual(3d, estimate.Value);
            Assert.IsEmpty(cancellations);
            Click(first);
            CollectionAssert.AreEqual(new[] { 10L }, cancellations);

            UpdateUrl(10, 2, canCancel: false);
            Assert.IsNull(FindCancel());
            Click(first);
            UpdateUrl(20, 2);
            Button? second = FindCancel();
            Assert.IsNotNull(second);
            Assert.AreNotSame(first, second);
            hub.UpdatePlaylistUrlDownloadStatus(PlaylistUrlDownloadStatusSnapshot.Inactive);
            TestUiDispatcherHost.ProcessQueuedPresentation();
            Assert.IsNull(FindCancel());
            Click(second);

            UpdateUrl(30, 2);
            Button? beforeExchange = FindCancel();
            Assert.IsNotNull(beforeExchange);
            UpdateUrl(40, 2);
            Button? afterExchange = FindCancel();
            Assert.IsNotNull(afterExchange);
            Assert.AreNotSame(beforeExchange, afterExchange);
            Click(beforeExchange);
            CollectionAssert.AreEqual(new[] { 10L }, cancellations);
            Click(afterExchange);
            CollectionAssert.AreEqual(new[] { 10L, 40L }, cancellations);
        });
    }

    /// <summary>実起動で導入保守の開始通知後に処理を保持し、追加親の確定ゲージと子の文言・字下げを実表示で確認して、Bindingの接続漏れと実終端後の行残りを検出します。</summary>
    [TestMethod]
    public void StartupPostInitialization_ActualWorkReflectsThroughCompiledStatusBarBinding()
    {
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            var lifetime = new MainWindowPresentationTestHarness.PresentationApplicationLifetime();
            using var fixture = new StartupCompletionTestFixture.CompletionFixture(lifetime: lifetime);
            fixture.Owner.StartupUpdateWorkflow.NotifyClosing();
            using var ownership = new MainWindowTestLifetime(fixture.Owner, lifetime.ShutdownRequested.Task);
            var terminals = new MainWindowProgressStatusBarTerminals(_ => { }, _ => { }, _ => { }, () => { }, _ => { }, _ => { });
            MainWindow window = ownership.CreateWindow(() => new MainWindow(fixture.Owner, settingsWindowCreated: null, libraryReloadMenuTerminal: null,
                regularLibraryTreeTerminal: null, maintenanceTreeTerminal: null, installTreeTerminal: null,
                zeroNoteRecheckTerminal: null,
                folderAutoRenameTerminal: null, duplicateMaintenanceTerminal: null, maintenanceRescanTerminal: null,
                packageCatalogTerminal: null, pendingInstallEstimationTerminal: null, pendingInstallationTerminal: null,
                installedLocationRepairTerminal: null, pendingBulkMaintenanceTerminal: null, mainChartCellEditTerminal: null,
                progressStatusBarTerminals: terminals));
            object content = window.Content;
            window.Content = null;
            var host = new Window { Width = 1100, Height = 700, Resources = window.Resources, Content = content, DataContext = fixture.Owner };
            StartupBackgroundTaskSchedulerOwner scheduler = fixture.Scheduler;
            var maintenanceEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var maintenanceRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void HoldMaintenance(StartupBackgroundTaskProgressSnapshot status)
            {
                if (status.Name != "installable_maintenance" || !status.IsRunning) { return; }
                // 本番の購読先がUIへ開始を配送した後、導入保守のworkerだけを保持する。
                maintenanceEntered.TrySetResult();
                maintenanceRelease.Task.GetAwaiter().GetResult();
            }
            scheduler.ProgressChanged += HoldMaintenance;
            try
            {
                scope.ShowAndWaitForContentRendered(host);
                fixture.OptionalRelease.TrySetResult();
                Task<bool> initialization = fixture.Start();
                TestUiDispatcherHost.AwaitTaskOnDispatcher(initialization, "binding-real-startup");
                Assert.IsTrue(initialization.GetAwaiter().GetResult());
                TestUiDispatcherHost.AwaitTaskOnDispatcher(TestUiDispatcherHost.AwaitNotificationAsync(
                    maintenanceEntered.Task, scheduler.WaitForFullyIdleAsync(), "導入保守の開始"), "導入保守の開始");
                Assert.IsTrue(fixture.OptionalStartedAfterCompletion);
                StartupAdditionalProgressSnapshot active = scheduler.CaptureAdditionalProgressSnapshot();
                Assert.AreNotEqual(0L, active.OperationToken);
                Assert.AreEqual(scheduler.CurrentGeneration, active.Generation);
                Assert.IsGreaterThan(active.Terminated, active.Total);
                StatusBar statusBar = GetNamedElement<StatusBar>(window, "progressStatusBar");
                ProgressRowsItemsControl rows = GetNamedElement<ProgressRowsItemsControl>(window, "progressRows");
                const string parentKey = "startup_background";
                const string maintenanceKeyPrefix = "background:installable_maintenance:";
                static bool IsMaintenanceRow(OperationProgressRow row) => row.Key.StartsWith(maintenanceKeyPrefix, StringComparison.Ordinal);
                void AwaitBoundRows(Func<IEnumerable<OperationProgressRow>, bool> matches, string phase)
                {
                    bool MatchesCurrentRows() => rows.Rows is { } current && matches(current);
                    var bound = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    var source = DependencyPropertyDescriptor.FromProperty(ProgressRowsItemsControl.RowsProperty, typeof(ProgressRowsItemsControl));
                    EventHandler changed = (_, _) => { if (MatchesCurrentRows()) { bound.TrySetResult(); } };
                    source.AddValueChanged(rows, changed);
                    try
                    {
                        if (!MatchesCurrentRows()) { TestUiDispatcherHost.AwaitPresentationOnDispatcher(bound.Task, phase); }
                    }
                    finally { source.RemoveValueChanged(rows, changed); }
                }
                AwaitBoundRows(current => current.Any(row => row.Key == parentKey && row.Value < row.Maximum)
                    && current.Any(IsMaintenanceRow), "導入保守と追加処理の集計の画面反映");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsTrue(fixture.Owner.ProgressHub.IsStartupBackgroundInitializationActive);
                Assert.IsTrue(statusBar.IsVisible);
                static string ReadLabel(TextBlock label) => string.Concat(label.Inlines.OfType<Run>().Select(run => run.Text)).TrimEnd();
                (TextBlock Label, Grid Grid, ProgressBar Gauge) GetRenderedRow(string name, Func<OperationProgressRow, bool> match)
                {
                    TextBlock[] labels = [.. FindVisualChildren<TextBlock>(rows).Where(text =>
                        text.Inlines.Count > 0 && text.DataContext is OperationProgressRow row && match(row))];
                    Assert.HasCount(1, labels, $"{name}の表示行。Rows: {string.Join(", ", rows.Rows.Select(row => row.Key))}");
                    var grid = (Grid)VisualTreeHelper.GetParent(labels[0]);
                    return (labels[0], grid, grid.Children.OfType<ProgressBar>().Single());
                }
                (TextBlock Label, Grid Grid, ProgressBar Gauge) parent = GetRenderedRow("起動の追加処理", row => row.Key == parentKey);
                Assert.IsTrue(parent.Label.IsVisible && parent.Gauge.IsVisible);
                Assert.IsFalse(parent.Gauge.IsIndeterminate);
                // 他の追加処理は並行して終わるので、実際にバインドされた行と照合する。
                var parentRow = (OperationProgressRow)parent.Label.DataContext;
                Assert.IsLessThan(parentRow.Maximum, parentRow.Value);
                Assert.AreEqual(parentRow.Value, parent.Gauge.Value);
                Assert.AreEqual(parentRow.Maximum, parent.Gauge.Maximum);
                Assert.AreEqual($"[{parentRow.Value}/{parentRow.Maximum}] {Resources.Statusbar_progress_startup_additional}", ReadLabel(parent.Label));
                (TextBlock Label, Grid Grid, ProgressBar Gauge) child = GetRenderedRow("導入保守", IsMaintenanceRow);
                var maintenanceRow = (OperationProgressRow)child.Label.DataContext;
                Assert.AreEqual(parentKey, maintenanceRow.ParentKey);
                Assert.IsTrue(child.Label.IsVisible && child.Gauge.IsVisible);
                Assert.IsTrue(child.Gauge.IsIndeterminate);
                Assert.AreEqual(Resources.Statusbar_progress_phase_installable_maintenance, ReadLabel(child.Label));
                Assert.AreEqual(20d, child.Grid.Margin.Left);

                maintenanceRelease.TrySetResult();
                TestUiDispatcherHost.AwaitTaskOnDispatcher(scheduler.WaitForFullyIdleAsync(), "起動後のスケジューラーの実終端");
                StartupAdditionalProgressSnapshot completed = scheduler.CaptureAdditionalProgressSnapshot();
                Assert.AreEqual(active.OperationToken, completed.OperationToken);
                Assert.AreEqual(active.Generation, completed.Generation);
                Assert.IsTrue(completed.IsComplete);
                // 全体idleの合図は、追加親の終端通知が画面に届くより先に成立し得ます。
                bool IsObservedRow(OperationProgressRow row) => row.Key == parentKey || row.Key == maintenanceRow.Key;
                AwaitBoundRows(current => !current.Any(IsObservedRow), "追加親と導入保守の画面からの消去");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsFalse(fixture.Owner.ProgressHub.IsStartupBackgroundInitializationActive);
                Assert.IsFalse(FindVisualChildren<ProgressBar>(rows).Any(bar => bar.DataContext is OperationProgressRow row && IsObservedRow(row)),
                    "実終端後も追加親または導入保守の子行が残っています。");
            }
            finally
            {
                maintenanceRelease.TrySetResult();
                scheduler.ProgressChanged -= HoldMaintenance;
                fixture.Ui.Release.TrySetResult();
                fixture.OptionalRelease.TrySetResult();
                host.Close();
            }
        });
    }

    /// <summary>導入工程の件数、末尾名と全文、経過、取消、言語、正常終端が同じcompiledステータス行へ反映されることを確認します。</summary>
    [TestMethod]
    public void InstallStages_UpdateActualGaugeAndKeepTheDisplayedBatch()
    {
        CultureInfo? previous = Resources.Culture;
        var cancelled = new List<Guid>();
        var terminals = new MainWindowProgressStatusBarTerminals(cancelled.Add, _ => { }, _ => { }, () => { }, _ => { }, _ => { });
        try
        {
            RunConstructorOnlyWithStatusBarTerminals(terminals, (viewModel, window, host) =>
            {
                ResourceService.Current.ChangeCulture("ja-JP");
                OperationProgressHubViewModel hub = viewModel.ProgressHub;
                ItemsControl rows = GetNamedElement<ItemsControl>(window, "progressRows");
                var batchId = Guid.NewGuid();
                const string source = @"C:\intake\folder\source.zip";
                const string target = @"C:\work\temporary\packed-folder\";
                const string destination = @"D:\bms\library\installed-folder\";
                Assert.IsFalse(hub.HasRows);

                void Layout()
                {
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    host.UpdateLayout();
                }
                void Show(PackageInstallProgressUpdate stage)
                {
                    hub.UpdateDropInstallStatus(new() { IsActive = true, Stage = stage, CanCancel = true, BatchId = batchId });
                    Layout();
                }
                ProgressBar InstallGauge() => FindVisualChildren<ProgressBar>(rows)
                    .Single(gauge => gauge.DataContext is OperationProgressRow { Key: "install" });
                TextBlock InstallText() => FindVisualChildren<TextBlock>(rows)
                    .Single(text => text.DataContext is OperationProgressRow { Key: "install" } && text.Inlines.Count > 0);
                string RenderedInstallText() => string.Concat(InstallText().Inlines.OfType<Run>().Select(run => run.Text));
                Button InstallCancel() => FindVisualChildren<Button>(rows)
                    .Single(button => button.IsVisible && button.DataContext is OperationProgressRow { Key: "install" });

                Show(PackageInstallProgressUpdate.ArchiveExtractStarted(source, 2, 3));
                Button cancel = InstallCancel();
                ProgressBar gauge = InstallGauge();
                Assert.AreEqual(1d, gauge.Value);
                Assert.AreEqual(3d, gauge.Maximum);
                Assert.IsFalse(gauge.IsIndeterminate);
                StringAssert.Contains(RenderedInstallText(), "source.zip");

                Show(new(PackageInstallProgressKind.Discover, "", 13, 0));
                Assert.AreSame(gauge, InstallGauge());
                Assert.AreSame(cancel, InstallCancel());
                Assert.IsTrue(gauge.IsIndeterminate);
                Assert.AreEqual(1d, gauge.Maximum);
                StringAssert.Contains(RenderedInstallText(), string.Format(Resources.Install_discovered_format, 13));
                Assert.IsFalse(RenderedInstallText().Contains("source.zip", StringComparison.Ordinal));

                Show(new(PackageInstallProgressKind.InstallEstimated, target, 2, 8, destination));
                Assert.IsFalse(gauge.IsIndeterminate);
                Assert.AreEqual(2d, gauge.Value);
                Assert.AreEqual(8d, gauge.Maximum);
                TextBlock placing = InstallText();
                string japanese = RenderedInstallText();
                StringAssert.Contains(japanese, Resources.Install_stage_InstallEstimated);
                StringAssert.Contains(japanese, "packed-folder → installed-folder");
                Assert.IsFalse(japanese.Contains(target, StringComparison.Ordinal));
                var row = (OperationProgressRow)placing.DataContext;
                Assert.IsTrue(row.ElapsedSuffix.Length > 0);
                Assert.AreEqual(row.Label + row.ElapsedSuffix + " " + row.Detail, japanese);
                var grid = (Grid)VisualTreeHelper.GetParent(placing);
                StringAssert.Contains((string)grid.ToolTip, target);
                StringAssert.Contains((string)grid.ToolTip, destination);

                ResourceService.Current.ChangeCulture("en-US");
                Layout();
                Assert.AreNotEqual(japanese, RenderedInstallText());
                StringAssert.Contains(RenderedInstallText(), Resources.Install_stage_InstallEstimated);
                StringAssert.Contains((string)grid.ToolTip, destination);
                Assert.AreSame(cancel, InstallCancel());
                cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, cancel));
                CollectionAssert.AreEqual(new[] { batchId }, cancelled);

                hub.UpdateInstallEstimationProgress(new() { IsActive = true, Source = InstallEstimationProgressSource.AutoInstall, TotalWorkCount = 2 });
                Assert.AreEqual(1, hub.Rows.Count);
                hub.UpdateInstallEstimationProgress(new()
                {
                    IsActive = true,
                    Source = InstallEstimationProgressSource.ManualReestimate,
                    Stage = new(PackageInstallProgressKind.Rescan, "pending.bms", 2, 17)
                });
                Layout();
                ProgressBar manual = FindVisualChildren<ProgressBar>(rows)
                    .Single(bar => bar.DataContext is OperationProgressRow { Key: "install_estimated" });
                Assert.AreEqual(17d, manual.Maximum);
                Assert.AreEqual(2d, manual.Value);
                Assert.AreSame(cancel, InstallCancel());

                hub.UpdateDropInstallStatus(new() { Completion = (3, 7) });
                Layout();
                Assert.IsFalse(InstallGauge().IsVisible);
                Assert.IsFalse(cancel.IsVisible);
                Assert.IsTrue(manual.IsVisible);
                StringAssert.Contains(RenderedInstallText(), string.Format(Resources.Install_completed_format, 3, 7));
                cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, cancel));
                CollectionAssert.AreEqual(new[] { batchId }, cancelled);
                hub.UpdateInstallEstimationProgress(new());
                Layout();
                Assert.IsFalse(manual.IsVisible);
            });
        }
        finally
        {
            TestUiDispatcherHost.Invoke(() =>
            {
                ResourceService.Current.ChangeCulture(previous?.Name ?? "ja-JP");
                Resources.Culture = previous;
            });
            TestUiDispatcherHost.ProcessQueuedBackground();
        }
    }

    /// <summary>起動・導入推定・詳細読込の同時進捗を実status barへ描画し、長文の全文tooltipと階層・可変幅・必要高さを保つことを確認し、行の重なりや固定幅による内容欠落を検出します。</summary>
    [TestMethod]
    public void ProgressStatusBar_RendersConcurrentRowsWithFlexibleLabelWidthAndMeasuredHeight()
    {
        var terminals = new MainWindowProgressStatusBarTerminals(_ => { }, _ => { }, _ => { }, () => { }, _ => { }, _ => { });
        RunConstructorOnlyWithStatusBarTerminals(terminals, (viewModel, window, host) =>
        {
            OperationProgressHubViewModel hub = viewModel.ProgressHub;
            StatusBar statusBar = GetNamedElement<StatusBar>(window, "progressStatusBar");
            Assert.AreSame(hub, statusBar.DataContext);
            Assert.AreEqual(Visibility.Collapsed, statusBar.Visibility);
            long token = hub.StartupProgress.StartStartupProgressOperation(StartupProgressOperationKind.Startup);
            var request = new OperationProgressRequest(1, token, "chart_info_hydration", 1);
            hub.StartupProgress.TrackStartupProgressChartInfoHydrationRequested(1, request);
            hub.StartupProgress.ApplyPresentation(true, new string('あ', 200), "phase", 2, 13);
            host.UpdateLayout();
            double oneRowHeight = statusBar.ActualHeight;
            hub.UpdateInstallEstimationProgress(new BeMusicSeeker.Models.InstallEstimationProgressSnapshot
            {
                IsActive = true,
                TotalWorkCount = 8,
                CompletedWorkCount = 3,
                CurrentDisplayName = new string('長', 200)
            });
            hub.BeginBackgroundProgressGeneration(1);
            hub.UpdateBackgroundTaskProgress(new("chart_info_hydration", 1, 1, false, true, request));
            statusBar.ApplyTemplate();
            host.UpdateLayout();
            Assert.AreEqual(Visibility.Visible, statusBar.Visibility);
            Assert.IsTrue(double.IsNaN(statusBar.Height));
            Assert.IsTrue(statusBar.ActualHeight >= oneRowHeight * 2);
            ProgressBar[] bars = FindVisualChildren<ProgressBar>(statusBar).ToArray();
            Assert.AreEqual(3, bars.Length);
            Assert.AreEqual(13d, bars.Single(bar => ((OperationProgressRow)bar.DataContext).Key == "startup").Maximum);
            TextBlock[] labels = FindVisualChildren<TextBlock>(statusBar)
                .Where(text => text.DataContext is OperationProgressRow && text.Inlines.Count > 0).ToArray();
            Assert.AreEqual(3, labels.Length);
            Assert.IsTrue(labels.All(text => text.ActualWidth > 200));
            TextBlock child = labels.Single(text => ((OperationProgressRow)text.DataContext).IsChild);
            var childGrid = (Grid)VisualTreeHelper.GetParent(child);
            Assert.IsTrue(childGrid.Margin.Left > 0d);
            StringAssert.Contains((string)childGrid.ToolTip, ((OperationProgressRow)child.DataContext).Label);
            TextBlock longLabel = labels.Single(text => ((OperationProgressRow)text.DataContext).Key == "startup");
            StringAssert.Contains((string)((Grid)VisualTreeHelper.GetParent(longLabel)).ToolTip, new string('あ', 200));
            double wideLabelWidth = labels[0].ActualWidth;
            host.Width = 800;
            host.UpdateLayout();
            Assert.IsTrue(labels[0].ActualWidth < wideLabelWidth);
            Assert.IsTrue(labels.All(text => text.ActualWidth > 0));
            Assert.IsTrue(window.MinHeight >= statusBar.ActualHeight);
        });
    }

    /// <summary>実行中の起動・プレイリスト・収集の親子行が言語変更だけで再表示され、件数と転送量を保ち、閉鎖後は更新を停止することを確認します。</summary>
    /// <remarks>ApplyPresentationを直接呼ばず、実状態でStartupProgressを開始します。入口は本番の <see cref="ResourceService.ChangeCulture"/> で、標準構成ではMainWindow構築でAttach・閉鎖でDetachされます。</remarks>
    [TestMethod]
    public void ProgressStatusBar_LanguageChangeUpdatesBoundRowsAndStopsAfterClose()
    {
        CultureInfo? previous = Resources.Culture;
        try
        {
            var terminals = new MainWindowProgressStatusBarTerminals(_ => { }, _ => { }, _ => { }, () => { }, _ => { }, _ => { });
            RunConstructorOnlyWithStatusBarTerminals(terminals, (viewModel, window, host) =>
            {
                ResourceService.Current.ChangeCulture("ja-JP");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                OperationProgressHubViewModel hub = viewModel.ProgressHub;
                ItemsControl rows = GetNamedElement<ItemsControl>(window, "progressRows");
                ItemsControl collectionRows = GetNamedElement<ItemsControl>(window, "collectionActivityRows");
                const long Mib = 1_048_576;
                hub.UpdatePlaylistUrlDownloadStatus(new(true, 9, 4, "", true, PlaylistUrlAcquisitionKind.ExternalPackageLookup,
                    [
                        new("lookup", PlaylistCollectionStage.Lookup, "", "chart.bms"),
                        new("known", PlaylistCollectionStage.Download, "mirror-A", "song.zip", 3 * Mib, 8 * Mib),
                        new("unknown", PlaylistCollectionStage.Download, "mirror-B", "diff.zip", 2 * Mib)
                    ]));
                viewModel.ProgressHub.StartupProgress.StartStartupProgressOperation(StartupProgressOperationKind.Startup);
                viewModel.PlaylistWorkspace.ReportPlaylistSyncProgress(new PlaylistSyncProgressSnapshot
                {
                    Source = "w6_import",
                    IsActive = true,
                    TotalTableCount = 3,
                    CompletedTableCount = 1,
                    CurrentTableName = "表A",
                    Kind = PlaylistSyncProgressKind.ExternalPlaylistImport,
                    ImportPhase = PlaylistImportProgressPhase.RegisterPlaylists
                });
                TestUiDispatcherHost.ProcessQueuedPresentation();
                host.UpdateLayout();

                void AssertBoundToHub(string stage)
                {
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    host.UpdateLayout();
                    OperationProgressRow[] expected = [.. hub.Rows];
                    Assert.IsTrue(expected.Length >= 2, stage);
                    TextBlock[] texts = [.. FindVisualChildren<TextBlock>(rows).Where(text => text.DataContext is OperationProgressRow && text.Inlines.Count > 0)];
                    Assert.AreEqual(expected.Length, texts.Length, stage);
                    foreach (OperationProgressRow row in expected)
                    {
                        TextBlock text = texts.Single(item => ((OperationProgressRow)item.DataContext).Key == row.Key);
                        Assert.AreEqual(row.Label + " " + row.Detail, string.Concat(text.Inlines.OfType<Run>().Select(run => run.Text)), stage + " " + row.Key);
                        Assert.AreEqual(row.FullText, (string)((Grid)VisualTreeHelper.GetParent(text)).ToolTip, stage + " " + row.Key);
                    }
                    Assert.AreEqual(string.Format(Resources.Playlist_import_progress_label_format, 1, 3), expected.Single(row => row.Key == "playlist:w6_import:0").Label, stage);
                    Assert.AreEqual(Resources.Playlist_import_progress_phase_register_playlists + ": 表A", expected.Single(row => row.Key == "playlist:w6_import:0").Detail, stage);
                    Assert.IsTrue(expected.Single(row => row.Key == "startup").Label.EndsWith(Resources.Statusbar_progress_startup, StringComparison.Ordinal), stage);
                    Assert.AreEqual(string.Format(Resources.Playlist_external_package_lookup_progress_label_format, 4, 9), expected.Single(row => row.Key == "url").Label);
                    TextBlock[] children = [.. FindVisualChildren<TextBlock>(collectionRows).Where(text => text.DataContext is OperationProgressRow && text.Inlines.Count > 0)];
                    CollectionAssert.AreEquivalent(new[]
                    {
                        Resources.Playlist_collection_lookup + " chart.bms",
                        string.Format(Resources.Playlist_collection_download_known, 3, 8) + " mirror-A · song.zip",
                        string.Format(Resources.Playlist_collection_download_unknown, 2) + " mirror-B · diff.zip"
                    }, children.Select(text => string.Concat(text.Inlines.OfType<Run>().Select(run => run.Text))).ToArray(), stage);
                    IReadOnlyList<ProgressBar> gauges = FindVisualChildren<ProgressBar>(collectionRows);
                    ProgressBar known = gauges.Single(gauge => !gauge.IsIndeterminate);
                    Assert.AreEqual(3d * Mib, known.Value, stage);
                    Assert.AreEqual(8d * Mib, known.Maximum, stage);
                    Assert.AreEqual(2, gauges.Count(gauge => gauge.IsIndeterminate), stage);
                }
                AssertBoundToHub("ja-JP");
                string japanese = string.Join("|", hub.Rows.Select(row => row.FullText));
                ResourceService.Current.ChangeCulture("en-US");
                AssertBoundToHub("en-US");
                Assert.AreNotEqual(japanese, string.Join("|", hub.Rows.Select(row => row.FullText)));
                ResourceService.Current.ChangeCulture("ja-JP");
                AssertBoundToHub("ja-JP again");
                Assert.AreEqual(japanese, string.Join("|", hub.Rows.Select(row => row.FullText)));

                // 窓を実際に閉じた後は、言語変更でHub・StartupProgressの通知を出しません。
                var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                window.Closed += (_, _) => closed.TrySetResult();
                window.Close();
                TestUiDispatcherHost.AwaitTaskOnDispatcher(window.CloseCompletion, "progress-language.close-completion");
                if (!closed.Task.IsCompleted) { window.Close(); }
                TestUiDispatcherHost.AwaitPresentationOnDispatcher(closed.Task, "progress-language.closed");
                var notifications = new List<string>();
                hub.PropertyChanged += (_, args) => notifications.Add("hub:" + args.PropertyName);
                hub.StartupProgress.PropertyChanged += (_, args) => notifications.Add("startup:" + args.PropertyName);
                string labelAfterClose = hub.StartupProgress.Label;
                ResourceService.Current.ChangeCulture("en-US");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                CollectionAssert.DoesNotContain(notifications, "hub:" + nameof(OperationProgressHubViewModel.Rows));
                CollectionAssert.DoesNotContain(notifications, "hub:" + nameof(OperationProgressHubViewModel.PlaylistCollectionRows));
                CollectionAssert.DoesNotContain(notifications, "hub:" + nameof(OperationProgressHubViewModel.HasRows));
                CollectionAssert.DoesNotContain(notifications, "startup:" + nameof(StartupProgressWorkflowOwner.Label));
                CollectionAssert.DoesNotContain(notifications, "startup:" + nameof(StartupProgressWorkflowOwner.SubLabel));
                CollectionAssert.DoesNotContain(notifications, "startup:" + nameof(StartupProgressWorkflowOwner.IsActive));
                Assert.AreEqual(labelAfterClose, hub.StartupProgress.Label);
            });
        }
        finally
        {
            ResourceService.Current.ChangeCulture(previous?.Name ?? "en-US");
            Resources.Culture = previous;
            TestUiDispatcherHost.ProcessQueuedPresentation();
        }
    }

    /// <summary>各進捗行のボタンから対応する中断・取消の入口を一回呼ぶことを確認し、compiled行テンプレートで別作業を取り消す誤りを検出します。</summary>
    [TestMethod]
    public void ProgressStatusBarButtons_InvokeEachRowsOwnerExactlyOnce()
    {
        var calls = new List<string>();
        var terminals = new MainWindowProgressStatusBarTerminals(
            id => calls.Add($"install:{id}"), id => calls.Add($"maintenance:{id}"),
            id => calls.Add($"url:{id}"), () => calls.Add("update"), id => calls.Add($"score_viewer:{id}"),
            id => calls.Add($"chart_deletion:{id}"));
        var batchId = Guid.NewGuid();
        RunConstructorOnlyWithStatusBarTerminals(terminals, (viewModel, window, host) =>
        {
            viewModel.ProgressHub.StartupProgress.ApplyPresentation(true, "startup", "", 1, 13);
            ProgressRowsItemsControl rows = GetNamedElement<ProgressRowsItemsControl>(window, "progressRows");
            rows.Rows =
            [
                new("install", "install", "", Action: OperationProgressAction.CancelInstall) { InstallBatchId = batchId },
                new("url", "url", "", Action: OperationProgressAction.CancelUrlDownload) { ExecutionId = 11 },
                new("maintenance", "maintenance", "", Action: OperationProgressAction.CancelMaintenance) { ExecutionId = 23 },
                new("update", "update", "", Action: OperationProgressAction.CancelStartupUpdate),
                new("score_viewer", "score_viewer", "", Action: OperationProgressAction.CancelScoreViewerRegistration) { ExecutionId = 37 },
                new("chart_deletion", "chart_deletion", "", Action: OperationProgressAction.CancelChartDeletion) { ExecutionId = 41 }
            ];
            rows.ApplyTemplate();
            host.UpdateLayout();
            foreach (Button button in FindVisualChildren<Button>(rows).Where(button => button.Visibility == Visibility.Visible))
            {
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
            }
        });
        CollectionAssert.AreEqual(new[] { $"install:{batchId}", "url:11", "maintenance:23", "update", "score_viewer:37", "chart_deletion:41" }, calls);
    }

    /// <summary>
    /// 標準構成の右クリック登録ではコピー・照会・送信の件数を実ステータスバーの一行で示す。
    /// 一覧から別画面へ切り替えてその行で中断すると、開始済み送信の結果を通知して行が消え、次の送信と別作業の取消は行わない。
    /// </summary>
    [TestMethod]
    public void ScoreViewerRegistrationFromContextMenu_RendersStagesAndCancelsAfterNavigation()
    {
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
            ChartFile first = ScoreViewerRegistrationShellTestFixture.CreateChart(workspace.RootDirectory, "first");
            ChartFile second = ScoreViewerRegistrationShellTestFixture.CreateChart(workspace.RootDirectory, "second");
            var fixture = new ScoreViewerRegistrationShellTestFixture { HeldQueryNumber = 2 };
            fixture.Run(scope, (viewModel, window, _) =>
            {
                const string registrationKey = "score_viewer_registration";
                ProgressRowsItemsControl progressRows = GetNamedElement<ProgressRowsItemsControl>(window, "progressRows");
                var copyEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var copyRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                ScoreViewerRegistrationWorkflowOwner registration = viewModel.ScoreViewerRegistration;
                void HoldCopy()
                {
                    if (registration.Progress is { Phase: ScoreViewerRegistrationPhase.Copy, Processed: 0 })
                    {
                        copyEntered.TrySetResult();
                        copyRelease.Task.GetAwaiter().GetResult();
                    }
                }

                int unrelatedCancelRequests = 0;
                void CountUnrelatedCancel() => unrelatedCancelRequests++;
                registration.ProgressChanged += HoldCopy;
                viewModel.PackageInstallWorkflow.CancelAllRequested += CountUnrelatedCancel;
                viewModel.MaintenanceRescanWorkflow.CancellationRequested += CountUnrelatedCancel;
                Task? menuWork = null;
                try
                {
                    CustomTableView table = GetNamedElement<CustomTableView>(window, "customTableView");
                    LibraryChartRow[] rows = [LibraryChartRow.FromChartFile(first), LibraryChartRow.FromChartFile(second)];
                    table.ItemsSource = rows;
                    table.SelectRowsByPredicate(_ => true);
                    viewModel.MainChartList.SetOperationContext(MainViewUpdateMode.FolderFilterSelected);
                    var menu = (ContextMenu)window.FindResource("tableContextMenu");
                    menu.PlacementTarget = new FrameworkElement { DataContext = rows[0] };
                    menu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent, menu));
                    MenuItem register = menu.Items.OfType<MenuItem>().Single(item => item.Name == "tableContextMenuItemRegisterScore");
                    Assert.AreEqual(Resources.Register_chart_with_viewer, register.Header);
                    Assert.IsTrue(register.IsEnabled);
                    var click = new RoutedEventArgs(MenuItem.ClickEvent, register);
                    menuWork = MainWindowEventCompletion.CaptureAsyncEventCompletion(() => register.RaiseEvent(click));
                    Assert.IsTrue(click.Handled);
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(
                        TestUiDispatcherHost.AwaitNotificationAsync(copyEntered.Task, menuWork, "登録コピーの開始"), "登録コピーの開始");
                    AssertRenderedRow(Resources.Statusbar_progress_score_viewer_registration_copy_format, 0, 2, canCancel: true);

                    copyRelease.TrySetResult();
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(
                        TestUiDispatcherHost.AwaitNotificationAsync(fixture.QueryEntered.Task, menuWork, "登録照会の2件目"), "登録照会の2件目");
                    AssertRenderedRow(Resources.Statusbar_progress_score_viewer_registration_query_format, 1, 2, canCancel: true);

                    fixture.ReleaseQuery();
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(
                        TestUiDispatcherHost.AwaitNotificationAsync(fixture.UploadEntered.Task, menuWork, "登録送信の開始"), "登録送信の開始");
                    AssertRenderedRow(Resources.Statusbar_progress_score_viewer_registration_upload_format, 0, 2, canCancel: true);

                    // 送信を止めたまま実ツリー選択を変え、別画面に移ってから同じ表示行で中断します。
                    CustomTableView summary = GetNamedElement<CustomTableView>(window, "customTablePlaylistSummary");
                    Assert.IsFalse(summary.IsVisible);
                    AwaitSummarySelection();
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    Assert.IsTrue(summary.IsVisible);
                    Assert.IsFalse(table.IsVisible);
                    viewModel.ProgressHub.UpdateInstallEstimationProgress(
                        new() { IsActive = true, TotalWorkCount = 2, CurrentDisplayName = "independent.bms" });
                    Button cancel = AssertRenderedRow(Resources.Statusbar_progress_score_viewer_registration_upload_format, 0, 2, canCancel: true);
                    cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, cancel));
                    AssertRenderedRow(Resources.Statusbar_progress_score_viewer_registration_upload_format, 0, 2, canCancel: false);
                    Assert.IsFalse(menuWork.IsCompleted);
                    Assert.IsTrue(File.Exists(fixture.UploadEntered.Task.Result));

                    fixture.ReleaseUpload();
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(menuWork, "右クリック登録の実終端");
                    TestUiDispatcherHost.ProcessQueuedBackground();
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    Assert.HasCount(1, fixture.UploadedPaths, "中断後の送信はありません。");
                    CollectionAssert.AreEquivalent(new[] { first.Md5, second.Md5 }, fixture.QueriedHashes.ToArray());
                    Assert.HasCount(1, fixture.Dialogs.ConfirmationRequests);
                    CollectionAssert.AreEqual(new[] { Resources.Msg_success_register_chart },
                        fixture.Dialogs.MessageRequests.Select(request => request.MessageBoxText).ToArray());
                    Assert.IsEmpty(fixture.ShellRequests);
                    Assert.IsFalse(File.Exists(fixture.UploadedPaths[0]));
                    Assert.IsFalse(progressRows.Rows.Any(row => row.Key == registrationKey));
                    Assert.IsTrue(FindVisualChildren<ProgressBar>(progressRows).Any(bar =>
                        bar.IsVisible && bar.DataContext is OperationProgressRow { Key: "estimate" }));
                    Assert.AreEqual(0, unrelatedCancelRequests);
                }
                finally
                {
                    copyRelease.TrySetResult();
                    fixture.ReleaseQuery();
                    fixture.ReleaseUpload();
                    registration.ProgressChanged -= HoldCopy;
                    viewModel.PackageInstallWorkflow.CancelAllRequested -= CountUnrelatedCancel;
                    viewModel.MaintenanceRescanWorkflow.CancellationRequested -= CountUnrelatedCancel;
                    if (menuWork != null) { TestUiDispatcherHost.AwaitTaskOnDispatcher(menuWork, "右クリック登録の後片付け"); }
                }

                Button AssertRenderedRow(string labelFormat, int processed, int total, bool canCancel)
                {
                    TestUiDispatcherHost.ProcessQueuedBackground();
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    OperationProgressRow row = progressRows.Rows.Single(row => row.Key == registrationKey);
                    ProgressBar bar = FindVisualChildren<ProgressBar>(progressRows).Single(bar => Equals(bar.DataContext, row));
                    TextBlock label = FindVisualChildren<TextBlock>(progressRows)
                        .Single(text => Equals(text.DataContext, row) && text.Inlines.Count > 0);
                    var rowGrid = (Grid)VisualTreeHelper.GetParent(label);
                    Button button = FindVisualChildren<Button>(rowGrid).Single();
                    Assert.IsTrue(bar.IsVisible && label.IsVisible);
                    Assert.IsFalse(bar.IsIndeterminate);
                    Assert.AreEqual((double)processed, bar.Value);
                    Assert.AreEqual((double)total, bar.Maximum);
                    Assert.AreEqual(string.Format(labelFormat, processed, total),
                        string.Concat(label.Inlines.OfType<Run>().Select(run => run.Text)).TrimEnd());
                    Assert.AreEqual(canCancel, button.IsVisible);
                    if (canCancel) { Assert.IsTrue(button.IsEnabled); }
                    return button;
                }

                void AwaitSummarySelection()
                {
                    Task? build = null;
                    void CaptureBuild(long generation, Task work) => build = work;
                    viewModel.PlaylistWorkspace.PlaylistSummaryBuildStarted += CaptureBuild;
                    try
                    {
                        GetNamedElement<TreeViewItem>(window, "treeViewItemPlaylist").IsSelected = true;
                        TestUiDispatcherHost.ProcessQueuedBackground();
                        Assert.IsNotNull(build, "プレイリストのツリー選択からサマリー集計を開始します。");
                        TestUiDispatcherHost.AwaitTaskOnDispatcher(build, "プレイリストサマリーの画面採用");
                    }
                    finally
                    {
                        viewModel.PlaylistWorkspace.PlaylistSummaryBuildStarted -= CaptureBuild;
                    }
                }
            });
        });
    }

    /// <summary>
    /// 標準構成の右クリックから「完全に削除」を承認すると、実ステータスバーの一行に件数と取消を示します。
    /// 行の取消で、処理中の一件だけを終えて止まり、残りの譜面を残し、別の警告を出さずに行が消えます。確認中に行を出す誤りも検出します。
    /// </summary>
    [TestMethod]
    public void ChartDeletionFromContextMenu_RendersCountAndCancelsRemaining()
    {
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
            string root = workspace.RootDirectory;
            ChartFile[] charts = [ScoreViewerRegistrationShellTestFixture.CreateChart(root, "first"), ScoreViewerRegistrationShellTestFixture.CreateChart(root, "second")];
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var deletedPaths = new List<string>();
            var filesystem = new OwnedChartCollectionTestSupport.TestFileMutationService
            {
                BeforeFileDelete = path =>
                {
                    deletedPaths.Add(path);
                    entered.TrySetResult();
                    release.Task.GetAwaiter().GetResult();
                }
            };
            MainWindowViewModel? shell = null;
            var dialogs = new AcceptedChartDeletionWindowDialogs(() =>
                Assert.IsFalse(shell!.ProgressHub.Rows.Any(row => row.Key == "chart_deletion"), "確認中は進捗行を出しません。"));
            new ScoreViewerRegistrationShellTestFixture().Run(scope, (viewModel, window, _) =>
            {
                ProgressRowsItemsControl progressRows = GetNamedElement<ProgressRowsItemsControl>(window, "progressRows");
                CustomTableView table = GetNamedElement<CustomTableView>(window, "customTableView");
                LibraryChartRow[] rows = [.. charts.Select(chart => LibraryChartRow.FromChartFile(chart))];
                table.ItemsSource = rows;
                table.SelectRowsByPredicate(_ => true);
                viewModel.MainChartList.SetOperationContext(MainViewUpdateMode.FolderFilterSelected);
                var menu = (ContextMenu)window.FindResource("tableContextMenu");
                menu.PlacementTarget = new FrameworkElement { DataContext = rows[0] };
                MenuItem delete = menu.Items.OfType<MenuItem>().Single(item => item.Name == "tableContextMenuItemDeleteFile")
                    .Items.OfType<MenuItem>().Single(item => item.Name == "tableContextMenuItemDeletePermanently");
                Task? work = null;
                try
                {
                    work = MainWindowEventCompletion.CaptureAsyncEventCompletion(() => delete.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, delete)));
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(
                        TestUiDispatcherHost.AwaitNotificationAsync(entered.Task, work, "譜面削除の1件目"), "譜面削除の1件目");
                    Button cancel = AssertRow(canCancel: true);
                    cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, cancel));
                    AssertRow(canCancel: false);
                    Assert.IsFalse(work.IsCompleted);

                    release.TrySetResult();
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(work, "譜面削除の終端");
                    TestUiDispatcherHost.ProcessQueuedBackground();
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    Assert.IsFalse(progressRows.Rows.Any(row => row.Key == "chart_deletion"));
                    Assert.HasCount(1, deletedPaths);
                    CollectionAssert.AreEqual(charts.Where(chart => chart.Path != deletedPaths[0]).Select(chart => chart.Path).ToArray(),
                        charts.Where(chart => File.Exists(chart.Path)).Select(chart => chart.Path).ToArray());
                    CollectionAssert.AreEqual(new[] { Microsoft.VisualBasic.FileIO.RecycleOption.DeletePermanently }, filesystem.FileRecycleOptions);
                    Assert.AreEqual(1, dialogs.Confirmations);
                }
                finally
                {
                    release.TrySetResult();
                    if (work != null) { TestUiDispatcherHost.AwaitTaskOnDispatcher(work, "譜面削除の後片付け"); }
                }

                Button AssertRow(bool canCancel)
                {
                    TestUiDispatcherHost.ProcessQueuedBackground();
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    OperationProgressRow row = progressRows.Rows.Single(row => row.Key == "chart_deletion");
                    TextBlock label = FindVisualChildren<TextBlock>(progressRows)
                        .Single(text => Equals(text.DataContext, row) && text.Inlines.Count > 0);
                    StringAssert.StartsWith(string.Concat(label.Inlines.OfType<Run>().Select(run => run.Text)),
                        string.Format(Resources.Statusbar_progress_chart_deletion_format, 0, 2));
                    Button button = FindVisualChildren<Button>((Grid)VisualTreeHelper.GetParent(label)).Single();
                    Assert.AreEqual(canCancel, button.IsVisible);
                    return button;
                }
            },
            beforeShow: (viewModel, settings) =>
            {
                shell = viewModel;
                ApplicationComposition composition = MainWindowViewModelTestFactory.GetComposition(viewModel);
                string songDb = PlaylistTestFixture.CreateTempSongDbPath(composition.DatabaseScope, root);
                var library = new TestBmsLibrary(composition.DatabaseScope, songDb, null, null, filesystem, new UnexpectedBmsLibraryDialogService(),
                    new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher), () => BmsLibraryOptionsSnapshot.CreateCurrent(settings),
                    operationAdmission: composition.OperationAdmission, playlistOperationAdmission: composition.PlaylistOperationAdmission, settings: settings)
                { BmsCharts = charts, BmsonCharts = [] };
                new BmsLibraryDbGateway(composition.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), songDb).UpsertSongs(charts);
                TestBmsPlaylist playlist = MainWindowViewModelTestFactory.CreatePlaylist(composition.DatabaseScope, songDb, settings, library: library);
                IStartupLibraryApplicationPort application = viewModel;
                application.AttachStartupLibrary(library);
                application.AttachStartupServices(new StartupLibraryServices(
                    StartupLibraryConstructionTestSupport.CreateProfile(root, songDb), library, playlist));
                viewModel.MaintenanceTree.AttachLibrary(library);
            },
            dialogService: dialogs);
        });
    }

    /// <summary>削除の一括確認だけを画面を表示せずに承認し、ほかの通知・確認は予期しない要求として扱います。</summary>
    private sealed class AcceptedChartDeletionWindowDialogs(Action observeConfirmation) : IUiDialogService
    {
        private readonly IUiDialogService undeclared = UndeclaredDialogs.Create();

        internal int Confirmations { get; private set; }

        public Task<UiWindowDialogResult<TResult>> ShowWindowAsync<TWindow, TResult>(UiWindowDialogRequest<TWindow, TResult> request, CancellationToken cancellationToken = default)
            where TWindow : Window
        {
            if (typeof(TWindow) != typeof(ChartDeleteConfirmDialog)) { return undeclared.ShowWindowAsync(request, cancellationToken); }
            Confirmations++;
            observeConfirmation();
            return Task.FromResult(new UiWindowDialogResult<TResult>(UiDialogStatus.Accepted, (TResult)(object)false, true));
        }

        public Task<UiDialogResult> ShowMessageAsync(UiMessageRequest request, CancellationToken cancellationToken = default) => undeclared.ShowMessageAsync(request, cancellationToken);
        public Task<UiDialogResult> ConfirmAsync(UiConfirmationRequest request, CancellationToken cancellationToken = default) => undeclared.ConfirmAsync(request, cancellationToken);
        public Task<UiFilePickerResult> PickFileAsync(UiFilePickerRequest request, CancellationToken cancellationToken = default) => undeclared.PickFileAsync(request, cancellationToken);
        public Task<UiFolderPickerResult> PickFolderAsync(UiFolderPickerRequest request, CancellationToken cancellationToken = default) => undeclared.PickFolderAsync(request, cancellationToken);
        public Task<UiSaveFilePickerResult> PickSaveFileAsync(UiSaveFilePickerRequest request, CancellationToken cancellationToken = default) => undeclared.PickSaveFileAsync(request, cancellationToken);
        public Task<UiProgressResult> RunWithProgressAsync(UiProgressRequest request, Func<UiProgressContext, Task> operation, CancellationToken cancellationToken = default) => undeclared.RunWithProgressAsync(request, operation, cancellationToken);
    }

    /// <summary>標準構成で実行中の導入の取消を一回だけ受け付け、併存するURL取得には影響しないことを確認します。URL取得を交代させ、古い行の取消を拒否し、現在の行の取消だけで実通信を切断します。</summary>
    [TestMethod]
    public async Task DefaultFactory_RejectsRetiredUrlExecutionAndKeepsCancellationIndependent()
    {
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        operation.CancelAfter(TimeSpan.FromSeconds(30));
        var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var servers = new List<SingleRequestHttpServer>();
        var startedTasks = new List<Task>();
        var installStarted = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseInstall = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        MainWindowViewModel? owner = null;
        PlaylistWorkspaceTestPorts.OwnedPlaylistStore? store = null;
        Exception? primaryFailure = null;
        try
        {
            Settings settings = TestSettingsFactory.OpenSettings(Path.Combine(files.RootDirectory, "user.config"));
            settings.OperationModeLR2DB = false;
            var composition = new ApplicationComposition(
                runtimeOptions: MainWindowViewModelTestFactory.CreateRuntimeOptions(),
                settingsEditSession: new NoOpSettingsEditSession(settings),
                playlistWorkspaceDialogService: new AcceptedStatusBarTestDialogService(),
                uiScheduler: new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher),
                applicationLifetime: TestApplicationContext.CreateLifetime(),
                cultureCatalog: TestApplicationContext.CreateCultureCatalog(),
                packageInstallMutationPort: new DelegatePackageInstallMutationPort((_, _, token, _) =>
                {
                    installStarted.TrySetResult(token);
                    releaseInstall.Task.GetAwaiter().GetResult();
                    token.ThrowIfCancellationRequested();
                    return new PackageInstallCommandResult([], null);
                }),
                dialogService: UndeclaredDialogs.Create());
            store = PlaylistWorkspaceTestPorts.CreateOwnedPlaylistStore(composition.DatabaseScope);
            MainWindowViewModel viewModel = composition.CreateMainWindowViewModelForTest();
            owner = viewModel;
            TestBmsLibrary library = MainWindowViewModelTestFactory.CreateLibrary(composition.DatabaseScope, store.SongDbPath, settings, viewModel);
            IStartupLibraryApplicationPort applicationPort = viewModel;
            applicationPort.AttachStartupLibrary(library);
            applicationPort.AttachStartupServices(new StartupLibraryServices(
                StartupLibraryConstructionTestSupport.CreateProfile(Path.GetDirectoryName(store.SongDbPath)!, store.SongDbPath), library, store.Store));
            var terminals = MainWindowProgressStatusBarTerminals.Create(viewModel);
            OperationProgressHubViewModel hub = viewModel.ProgressHub;
            PlaylistWorkspaceViewModel workspace = viewModel.PlaylistWorkspace;
            int packageCancelRequests = 0;
            int maintenanceCancelRequests = 0;
            int playlistCanceledSnapshots = 0;
            viewModel.PackageInstallWorkflow.CancelAllRequested += () => Interlocked.Increment(ref packageCancelRequests);
            viewModel.MaintenanceRescanWorkflow.CancellationRequested += () => Interlocked.Increment(ref maintenanceCancelRequests);
            workspace.PlaylistUrlDownloadStatusChanged += (_, snapshot) =>
            {
                if (snapshot.IsActive && !snapshot.CanCancel) { Interlocked.Increment(ref playlistCanceledSnapshots); }
            };
            void InvokeCancellation(OperationProgressRow row) => TestUiDispatcherHost.Invoke(() => terminals.Invoke(row));

            Assert.IsFalse(workspace.IsPlaylistUrlDownloadRunning);
            OperationProgressRow? retired = null;
            for (int count = 1; count <= 2; count++)
            {
                var server = new SingleRequestHttpServer(operation.Token, [1, 2], holdBody: true,
                    additionalResponseHeaders: "Content-Disposition: attachment; filename=status-bar-owner.zip\r\n");
                servers.Add(server);
                var url = new Uri(server.Address, "status-bar-owner.zip");
                var urlRowPublished = new TaskCompletionSource<OperationProgressRow>(TaskCreationOptions.RunContinuationsAsynchronously);
                var installRowPublished = new TaskCompletionSource<OperationProgressRow>(TaskCreationOptions.RunContinuationsAsynchronously);
                void ObserveRows(object? sender, PropertyChangedEventArgs args)
                {
                    if (args.PropertyName != nameof(OperationProgressHubViewModel.Rows)) { return; }
                    foreach (OperationProgressRow row in hub.Rows)
                    {
                        if (row is { Key: "url", CanCancel: true } && row.Detail == url.AbsoluteUri) { urlRowPublished.TrySetResult(row); }
                        if (row is { Key: "install", CanCancel: true }) { installRowPublished.TrySetResult(row); }
                    }
                }
                hub.PropertyChanged += ObserveRows;
                try
                {
                    Task download = workspace.RunPlaylistUrlBatchAsync([url], isDiffUrl: false);
                    startedTasks.Add(download);
                    await server.WaitForPhaseAsync(server.BodyPrefixSent.Task, "URL取得の本文待機", download);
                    await server.WaitForPhaseAsync(urlRowPublished.Task, "URL取得行の反映", download);
                    OperationProgressRow row = await urlRowPublished.Task;
                    Assert.AreNotEqual(0L, row.ExecutionId);
                    Assert.IsTrue(workspace.IsPlaylistUrlDownloadRunning);
                    Assert.IsFalse(download.IsCompleted);
                    if (retired != null)
                    {
                        Assert.AreNotEqual(retired.ExecutionId, row.ExecutionId);
                        InvokeCancellation(retired);
                    }

                    if (count == 1)
                    {
                        string input = Path.Combine(files.RootDirectory, "install.zip");
                        File.WriteAllBytes(input, [1]);
                        var batch = new DroppedInstallBatchRequest([input]);
                        Assert.IsTrue(viewModel.PackageInstallWorkflow.TryEnqueue(batch));
                        Task installIdle = viewModel.PackageInstallWorkflow.WaitForIdleAsync();
                        startedTasks.Add(installIdle);
                        await server.WaitForPhaseAsync(installStarted.Task, "導入処理の開始", installIdle, download);
                        await server.WaitForPhaseAsync(installRowPublished.Task, "導入行の反映", installIdle, download);
                        OperationProgressRow installRow = await installRowPublished.Task;
                        Assert.AreEqual(batch.BatchId, installRow.InstallBatchId);
                        CancellationToken installToken = await installStarted.Task;
                        Assert.IsFalse(installIdle.IsCompleted);
                        Assert.IsFalse(installToken.IsCancellationRequested);
                        InvokeCancellation(installRow with { InstallBatchId = Guid.NewGuid() });
                        Assert.AreEqual(0, Volatile.Read(ref packageCancelRequests));
                        Assert.IsFalse(installToken.IsCancellationRequested);
                        InvokeCancellation(installRow);
                        InvokeCancellation(installRow);
                        Assert.AreEqual(1, Volatile.Read(ref packageCancelRequests));
                        Assert.IsTrue(installToken.IsCancellationRequested);
                        releaseInstall.TrySetResult();
                        await installIdle.WaitAsync(operation.Token);
                    }
                    InvokeCancellation(new("maintenance", "", "", Action: OperationProgressAction.CancelMaintenance) { ExecutionId = row.ExecutionId });
                    Assert.AreEqual(1, Volatile.Read(ref packageCancelRequests));
                    Assert.AreEqual(0, Volatile.Read(ref maintenanceCancelRequests));
                    Assert.AreEqual(count - 1, Volatile.Read(ref playlistCanceledSnapshots));
                    Assert.IsFalse(download.IsCompleted);
                    Assert.IsFalse(server.ClientDisconnected.Task.IsCompleted);

                    InvokeCancellation(row);
                    await server.WaitForPhaseAsync(server.ClientDisconnected.Task, "URL取消による相手側の切断", download);
                    await download.WaitAsync(operation.Token);
                    await server.Completion.WaitAsync(operation.Token);
                    InvokeCancellation(row);
                    Assert.IsFalse(workspace.IsPlaylistUrlDownloadRunning);
                    Assert.AreEqual(count, Volatile.Read(ref playlistCanceledSnapshots));
                    retired = row;
                }
                finally { hub.PropertyChanged -= ObserveRows; }
            }
        }
        catch (Exception failure) { primaryFailure = failure; throw; }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var cleanupFailures = new List<Exception>();
            try { owner?.PlaylistWorkspace.RequestPlaylistUrlShutdown(); }
            catch (Exception failure) { cleanupFailures.Add(failure); }
            operation.Cancel();
            releaseInstall.TrySetResult();
            try { await SingleRequestHttpServer.CompleteCleanupAsync(cleanup.Token, null, startedTasks, [.. servers]); }
            catch (Exception failure) { cleanupFailures.Add(failure); }
            if (startedTasks.All(task => task.IsCompleted) && servers.All(server => server.Completion.IsCompleted))
            {
                try { owner?.SettingDialog.Dispose(); }
                catch (Exception failure) { cleanupFailures.Add(failure); }
                try { store?.Dispose(); }
                catch (Exception failure) { cleanupFailures.Add(failure); }
                try { files.Dispose(); }
                catch (Exception failure) { cleanupFailures.Add(failure); }
            }
            if (cleanupFailures.Count != 0)
            {
                if (primaryFailure != null) { cleanupFailures.Insert(0, primaryFailure); }
                throw new AggregateException(cleanupFailures);
            }
        }
    }

    /// <summary>
    /// 標準構成で、右クリックの選択の再スキャンの端末から開始した実行の進捗が、全譜面と同じ共有の進捗行（同じ行名・表示名の書式・対象数の総数・取消の操作）に現れ、
    /// 行の取消操作がその実行の取消へ届いて結果が取消になり、取消後は取消の操作が外れ、終端で行が消えて共通受付Lが解放される。
    /// 選択の入口が共有の進捗の所有者へ接続されていない構成の誤りと、取消の接続漏れ、終端後の行の残留、受付の残存を検出する。
    /// </summary>
    [TestMethod]
    public void SelectedRescanFromContextMenuUsesSharedProgressRowAndCancel()
    {
        const int Count = 400;
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            using var chartWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
            Settings settings = TestSettingsFactory.CreateIsolatedSettings(values => { values.OperationModeLR2DB = false; });
            var composition = new ApplicationComposition(
                runtimeOptions: MainWindowViewModelTestFactory.CreateRuntimeOptions(),
                settingsEditSession: new NoOpSettingsEditSession(settings),
                playlistWorkspaceDialogService: new AcceptedStatusBarTestDialogService(),
                uiScheduler: new WorkerWaitsForDeliveryUiScheduler(new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher)),
                applicationLifetime: TestApplicationContext.CreateLifetime(),
                cultureCatalog: TestApplicationContext.CreateCultureCatalog(),
                dialogService: UndeclaredDialogs.Create());
            using PlaylistWorkspaceTestPorts.OwnedPlaylistStore ownedPlaylistStore =
                PlaylistWorkspaceTestPorts.CreateOwnedPlaylistStore(composition.DatabaseScope);
            MainWindowViewModel viewModel = composition.CreateMainWindowViewModelForTest();
            TestBmsLibrary library = MainWindowViewModelTestFactory.CreateLibrary(composition.DatabaseScope,
                ownedPlaylistStore.SongDbPath, settings, viewModel);
            ChartFile[] charts = [.. Enumerable.Range(0, Count).Select(index =>
            {
                string file = Path.Combine(chartWorkspace.RootDirectory, "selected-" + index.ToString("D4") + ".bms");
                File.WriteAllText(file, "#PLAYER 1\r\n#TITLE Selected " + index.ToString("D4") + "\r\n#WAV01 missing.wav\r\n#00111:01\r\n");
                return BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(file));
            })];
            new BmsLibraryDbGateway(composition.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), ownedPlaylistStore.SongDbPath).UpsertSongs(charts);
            library.BmsCharts = charts;
            // 標準構成の共有の再スキャン所有者へだけ接続し、起動後の背景処理（詳細情報の捕捉など）を始めない。
            viewModel.MaintenanceRescanWorkflow.AttachLibrary(library);
            var statusBar = MainWindowProgressStatusBarTerminals.Create(viewModel);
            var contextMenu = MainWindowSelectedChartContextMenuTerminals.Create(viewModel);
            OperationProgressRow? runningRow = null;
            OperationProgressRow? rowAfterCancel = null;
            int total = 0;
            bool cancelRequested = false;
            viewModel.MaintenanceRescanWorkflow.ProgressChanged += progress =>
            {
                if (cancelRequested && progress.IsCanceled && !progress.IsCompleted)
                {
                    rowAfterCancel ??= viewModel.ProgressHub.Rows.SingleOrDefault(row => row.Key == "maintenance");
                }
                if (cancelRequested || progress.IsCompleted || progress.ProcessedCount == 0) { return; }
                cancelRequested = true;
                total = progress.TotalCount;
                runningRow = viewModel.ProgressHub.Rows.SingleOrDefault(row => row.Key == "maintenance");
                if (runningRow != null) { statusBar.Invoke(runningRow); }

            };

            Task<SelectedChartResourceHealthWorkflowResult>? rescan = null;
            try
            {
                Assert.IsTrue(ChartResourceHealthRequest.TryCreate(
                    [.. library.BmsCharts.Select(chart => new ChartOperationTarget(
                        chart, null, ChartOperationSourceScope.Library, true, false, false, ChartOperationCapabilities.RunResourceHealthCheck))],
                    out ChartResourceHealthRequest? request));
                rescan = contextMenu.SelectedChartResourceHealth.RescanAsync(request!);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(rescan, "selected-rescan-from-context-menu");
                SelectedChartResourceHealthWorkflowResult result = rescan.Result;
                TestUiDispatcherHost.AwaitTaskOnDispatcher(viewModel.MaintenanceRescanWorkflow.WaitForIdleAsync(), "selected-rescan-idle");
                TestUiDispatcherHost.ProcessQueuedPresentation();

                Assert.IsTrue(cancelRequested, "共有の進捗の通知が届く。");
                Assert.IsNotNull(runningRow, "実行中に共有の進捗行（maintenance）が現れる。");
                Assert.AreEqual(OperationProgressAction.CancelMaintenance, runningRow.Action, "取消の操作がある。");
                Assert.AreEqual(Count, total, "総数は選択した対象数。");
                Assert.AreEqual(string.Format(Resources.Maintenance_rescan_progress_label_format, (int)runningRow.Value, Count), runningRow.Label, "全譜面と同じ表示名の書式。");
                Assert.AreEqual(Count, runningRow.Maximum);
                Assert.IsNotNull(rowAfterCancel, "取消の表示へ切り替わる。");
                Assert.AreEqual(OperationProgressAction.None, rowAfterCancel.Action, "取消後は取消の操作が外れる。");
                Assert.IsTrue(result.Canceled, "行の取消は実行の取消として結果へ届く。");
                Assert.IsNull(result.Failure);
                Assert.IsNull(viewModel.ProgressHub.Rows.SingleOrDefault(row => row.Key == "maintenance"), "終端で行が消える。");
                Assert.IsTrue(library.OperationAdmission.TryEnter(out IDisposable? lease), "共通受付Lは解放済み。");
                lease.Dispose();
            }
            finally
            {
                if (rescan != null) { TestUiDispatcherHost.AwaitTaskOnDispatcher(rescan, "selected-rescan-cleanup"); }
                TestUiDispatcherHost.AwaitTaskOnDispatcher(viewModel.MaintenanceRescanWorkflow.WaitForIdleAsync(), "selected-rescan-idle-cleanup");
                library.RequestShutdown("selected-rescan-status-bar-test");
                viewModel.SettingDialog.Dispose();
            }
        });
    }

    /// <summary>
    /// 標準構成で、右クリックの文字コード操作（文字コード再判定）の端末から開始した実行の進捗が、再スキャンと同じ共有の進捗行（同じ行名・対象数の総数・取消の操作）に、文字コード操作の表示名の書式で現れ、
    /// 行の取消操作がその実行の取消へ届いて結果が取消になり、取消後は取消の操作が外れ、終端で行が消えて共通受付Lが解放される。
    /// 文字コード操作の入口が共有の進捗の所有者へ接続されていない構成の誤りと、再スキャンの表示名の流用、取消の接続漏れ、終端後の行の残留、受付の残存を検出する。
    /// </summary>
    [TestMethod]
    public void EncodingOperationFromContextMenuUsesSharedProgressRowAndCancel()
    {
        const int Count = 400;
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            using var chartWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
            Settings settings = TestSettingsFactory.CreateIsolatedSettings(values => { values.OperationModeLR2DB = false; });
            var composition = new ApplicationComposition(
                runtimeOptions: MainWindowViewModelTestFactory.CreateRuntimeOptions(),
                settingsEditSession: new NoOpSettingsEditSession(settings),
                playlistWorkspaceDialogService: new AcceptedStatusBarTestDialogService(),
                uiScheduler: new WorkerWaitsForDeliveryUiScheduler(new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher)),
                applicationLifetime: TestApplicationContext.CreateLifetime(),
                cultureCatalog: TestApplicationContext.CreateCultureCatalog(),
                dialogService: UndeclaredDialogs.Create());
            using PlaylistWorkspaceTestPorts.OwnedPlaylistStore ownedPlaylistStore =
                PlaylistWorkspaceTestPorts.CreateOwnedPlaylistStore(composition.DatabaseScope);
            MainWindowViewModel viewModel = composition.CreateMainWindowViewModelForTest();
            TestBmsLibrary library = MainWindowViewModelTestFactory.CreateLibrary(composition.DatabaseScope,
                ownedPlaylistStore.SongDbPath, settings, viewModel);
            ChartFile[] charts = [.. Enumerable.Range(0, Count).Select(index =>
            {
                string file = Path.Combine(chartWorkspace.RootDirectory, "selected-" + index.ToString("D4") + ".bms");
                File.WriteAllText(file, "#PLAYER 1\r\n#TITLE Selected " + index.ToString("D4") + "\r\n#WAV01 missing.wav\r\n#00111:01\r\n");
                return BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(file));
            })];
            new BmsLibraryDbGateway(composition.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), ownedPlaylistStore.SongDbPath).UpsertSongs(charts);
            library.BmsCharts = charts;
            // 標準構成の共有の再スキャン所有者へだけ接続し、起動後の背景処理（詳細情報の捕捉など）を始めない。
            viewModel.MaintenanceRescanWorkflow.AttachLibrary(library);
            var statusBar = MainWindowProgressStatusBarTerminals.Create(viewModel);
            var contextMenu = MainWindowSelectedChartContextMenuTerminals.Create(viewModel);
            OperationProgressRow? runningRow = null;
            OperationProgressRow? rowAfterCancel = null;
            int total = 0;
            bool cancelRequested = false;
            viewModel.MaintenanceRescanWorkflow.ProgressChanged += progress =>
            {
                if (cancelRequested && progress.IsCanceled && !progress.IsCompleted)
                {
                    rowAfterCancel ??= viewModel.ProgressHub.Rows.SingleOrDefault(row => row.Key == "maintenance");
                }
                if (cancelRequested || progress.IsCompleted || progress.ProcessedCount == 0) { return; }
                cancelRequested = true;
                total = progress.TotalCount;
                runningRow = viewModel.ProgressHub.Rows.SingleOrDefault(row => row.Key == "maintenance");
                if (runningRow != null) { statusBar.Invoke(runningRow); }

            };

            Task<SelectedChartResourceHealthWorkflowResult>? rescan = null;
            try
            {
                var request = new SelectedChartEncodingRequest(
                    [.. library.BmsCharts.Select(chart => new ChartOperationTarget(
                        chart, null, ChartOperationSourceScope.Library, true, false, false, ChartOperationCapabilities.RunBmsEncodingFix))],
                    string.Empty, redetect: true);
                Assert.IsTrue(request.HasTargets);
                rescan = contextMenu.SelectedChartEncoding.ApplyAsync(request);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(rescan, "encoding-operation-from-context-menu");
                SelectedChartResourceHealthWorkflowResult result = rescan.Result;
                TestUiDispatcherHost.AwaitTaskOnDispatcher(viewModel.MaintenanceRescanWorkflow.WaitForIdleAsync(), "encoding-operation-idle");
                TestUiDispatcherHost.ProcessQueuedPresentation();

                Assert.IsTrue(cancelRequested, "共有の進捗の通知が届く。");
                Assert.IsNotNull(runningRow, "実行中に共有の進捗行（maintenance）が現れる。");
                Assert.AreEqual(OperationProgressAction.CancelMaintenance, runningRow.Action, "取消の操作がある。");
                Assert.AreEqual(Count, total, "総数は選択した対象数。");
                Assert.AreEqual(string.Format(Resources.Maintenance_encoding_progress_label_format, (int)runningRow.Value, Count), runningRow.Label, "文字コード操作の表示名の書式。");
                Assert.AreNotEqual(string.Format(Resources.Maintenance_rescan_progress_label_format, (int)runningRow.Value, Count), runningRow.Label, "再スキャンの表示名と区別できる。");
                Assert.AreEqual(Count, runningRow.Maximum);
                Assert.IsNotNull(rowAfterCancel, "取消の表示へ切り替わる。");
                Assert.AreEqual(OperationProgressAction.None, rowAfterCancel.Action, "取消後は取消の操作が外れる。");
                Assert.IsTrue(result.Canceled, "行の取消は実行の取消として結果へ届く。");
                Assert.IsNull(result.Failure);
                Assert.IsNull(viewModel.ProgressHub.Rows.SingleOrDefault(row => row.Key == "maintenance"), "終端で行が消える。");
                Assert.IsTrue(library.OperationAdmission.TryEnter(out IDisposable? lease), "共通受付Lは解放済み。");
                lease.Dispose();
            }
            finally
            {
                if (rescan != null) { TestUiDispatcherHost.AwaitTaskOnDispatcher(rescan, "encoding-operation-cleanup"); }
                TestUiDispatcherHost.AwaitTaskOnDispatcher(viewModel.MaintenanceRescanWorkflow.WaitForIdleAsync(), "encoding-operation-idle-cleanup");
                library.RequestShutdown("encoding-operation-status-bar-test");
                viewModel.SettingDialog.Dispose();
            }
        });
    }

    /// <summary>
    /// 実際の構成と実際の取得サービスで、更新ダイアログの選択の直後に始まった転送を状態表示バーの取消行から取り消す。
    /// ローカルのHTTPサーバーがZIPの本文を一部だけ送って止めるため、取消行が現れ、状態表示バーの取消先を呼ぶと取消の終端になり、
    /// 一時ファイルも検証済みZIPも残らず、宣言した更新ダイアログ以外のダイアログも更新ツールの準備もないことで、構成上の接続漏れや後始末漏れを検出する。
    /// </summary>
    /// <remarks>受信量の値は表明しません。アプリの場所はケース専有の一時領域です。</remarks>
    [TestMethod]
    public void StartupUpdateTransfer_IsCancelledThroughTheStatusBarTerminalAndLeavesNoPackage()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string appRoot = Path.Combine(workspace.RootDirectory, "update-app");
        Directory.CreateDirectory(appRoot);
        var server = new UpdatePackageServer();
        try
        {
            var dialogs = new UpdateSelectionDialogService(server.CreateAsset());
            var updater = new RecordingUpdaterProcessGateway();
            TestUiDispatcherHost.RunWindowTest(scope =>
            {
                var lifetime = new MainWindowPresentationTestHarness.PresentationApplicationLifetime();
                MainWindowViewModel viewModel = new ApplicationComposition(
                    runtimeOptions: MainWindowViewModelTestFactory.CreateRuntimeOptions(
                        ApplicationPathSnapshot.FromExecutablePath(Path.Combine(appRoot, "BeMusicSeeker.exe")),
                        server.ManifestUri.ToString()),
                    settingsEditSession: new NoOpSettingsEditSession(TestSettingsFactory.CreateIsolatedSettings()),
                    uiScheduler: new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher),
                    applicationLifetime: lifetime,
                    cultureCatalog: TestApplicationContext.CreateCultureCatalog(),
                    dialogService: dialogs,
                    updaterProcessGateway: updater)
                    .CreateMainWindowViewModelForTest();
                var progressRow = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var terminal = new TaskCompletionSource<StartupUpdateWorkflowCompletionReceipt>(TaskCreationOptions.RunContinuationsAsynchronously);
                viewModel.StartupUpdateWorkflow.ProgressChanged += snapshot =>
                {
                    if (snapshot.IsActive && snapshot.CanCancel)
                    {
                        progressRow.TrySetResult(true);
                    }
                };
                viewModel.StartupUpdateWorkflow.TerminalPublished += receipt => terminal.TrySetResult(receipt);
                var ownership = new MainWindowTestLifetime(viewModel, lifetime.ShutdownRequested.Task);
                ownership.Run(() =>
                {
                    // 窓の構築が、更新確認と、ダイアログの選択の直後の取得を開始する。初期化は始めないため、取得は初期化と並行したまま待つ。
                    MainWindow window = ownership.CreateWindow(() => new MainWindow(
                        viewModel,
                        settingsWindowCreated: null,
                        libraryReloadMenuTerminal: null,
                        regularLibraryTreeTerminal: null,
                        maintenanceTreeTerminal: null,
                        installTreeTerminal: null,
                        zeroNoteRecheckTerminal: null,
                        folderAutoRenameTerminal: null,
                        duplicateMaintenanceTerminal: null,
                        maintenanceRescanTerminal: null,
                        packageCatalogTerminal: null,
                        pendingInstallEstimationTerminal: null,
                        pendingInstallationTerminal: null,
                        installedLocationRepairTerminal: null,
                        pendingBulkMaintenanceTerminal: null,
                        mainChartCellEditTerminal: null));
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(server.PartialBodySent.Task, "update-partial-body");
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(progressRow.Task, "update-progress-row");

                    OperationProgressRow row = viewModel.ProgressHub.Rows.Single(candidate => candidate.Key == "update");
                    Assert.AreEqual(OperationProgressAction.CancelStartupUpdate, row.Action);
                    Assert.IsTrue(row.CanCancel);
                    Assert.IsFalse(terminal.Task.IsCompleted, "取得を保持している間に終端してはいけません。");

                    MainWindowProgressStatusBarTerminals.Create(viewModel).Invoke(row);
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(terminal.Task, "update-cancelled-terminal");
                    TestUiDispatcherHost.ProcessQueuedPresentation();

                    Assert.AreEqual(StartupUpdateWorkflowOutcome.Cancelled, terminal.Task.Result.Outcome);
                    Assert.IsFalse(viewModel.ProgressHub.Rows.Any(candidate => candidate.Key == "update"), "終端の後に行が残ってはいけません。");
                    string downloads = Path.Combine(appRoot, "update_work", "downloads");
                    Assert.IsFalse(Directory.Exists(downloads) && Directory.EnumerateFileSystemEntries(downloads).Any(),
                        "一時ファイルも検証済みZIPも残してはいけません。");
                    Assert.AreEqual(1, dialogs.UpdateDialogCount);
                    Assert.AreEqual(0, dialogs.OtherDialogCount, "宣言した更新ダイアログ以外のダイアログを表示してはいけません。");
                    Assert.IsNull(updater.Request, "更新ツールの準備を呼んではいけません。");
                });
            });
        }
        finally
        {
            server.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    /// <summary>
    /// 作業スレッドからの通常優先度の予約を、UIスレッドが実行し終えるまで作業スレッドを待たせて届ける窓口です。UIスレッドからの呼出しと他の優先度は元の窓口のままです。
    /// </summary>
    /// <remarks>
    /// 保守の進捗は、より新しい公開や終端の開始で古い通知を捨てて束ねます。通常の窓口では、処理が速いと途中経過の通知が一度も届かないまま完了することがあり、
    /// 「処理件数が1以上の通知を受けたら取消す」テストが取消を要求せずに終わります。
    /// この窓口では、各公開元が自分の通知の配信を待ってから進むため、実行の終了より前に途中経過が少なくとも一度届き、その通知の中の取消が実行の終了より先に反映されます。
    /// 評価スレッドが複数ある場合、別の公開が先に版を進めた通知は従来どおり捨てられるので、最初の一件が届くことまでは保証しません。
    /// 製品の経路（標準構成、右クリックの入口、共有の進捗の所有者）はそのまま通し、通知の時機だけを決定的にします。
    /// </remarks>
    private sealed class WorkerWaitsForDeliveryUiScheduler(IUiScheduler inner) : ForwardingUiScheduler(inner)
    {
        public override IUiScheduledOperation Schedule(Action action, UiSchedulePriority priority = UiSchedulePriority.Normal)
        {
            if (priority != UiSchedulePriority.Normal || Inner.CheckAccess() || !Inner.IsAvailable)
            {
                return Inner.Schedule(action, priority);
            }
            Inner.Invoke(action, priority);
            return CompletedUiScheduledOperation.Instance;
        }
    }

    /// <summary>更新ダイアログだけを宣言し、テストが選択結果を与える窓口です。それ以外の要求は数えて、失敗として表明します。</summary>
    private sealed class UpdateSelectionDialogService(UpdateAssetInfo selection) : IUiDialogService
    {
        private int updateDialogCount;
        private int otherDialogCount;

        internal int UpdateDialogCount => Volatile.Read(ref updateDialogCount);

        internal int OtherDialogCount => Volatile.Read(ref otherDialogCount);

        public Task<UiDialogResult> ShowMessageAsync(UiMessageRequest request, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref otherDialogCount);
            return Task.FromResult(UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK));
        }

        public Task<UiDialogResult> ConfirmAsync(UiConfirmationRequest request, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref otherDialogCount);
            return Task.FromResult(UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK));
        }

        public Task<UiWindowDialogResult<TResult>> ShowWindowAsync<TWindow, TResult>(
            UiWindowDialogRequest<TWindow, TResult> request,
            CancellationToken cancellationToken = default)
            where TWindow : Window
        {
            if (typeof(TWindow) == typeof(UpdateAvailableDialog) && selection is TResult value)
            {
                Interlocked.Increment(ref updateDialogCount);
                return Task.FromResult(new UiWindowDialogResult<TResult>(UiDialogStatus.Accepted, value));
            }
            Interlocked.Increment(ref otherDialogCount);
            throw new NotSupportedException("Only the update dialog is declared.");
        }

        public Task<UiFilePickerResult> PickFileAsync(UiFilePickerRequest request, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref otherDialogCount);
            throw new NotSupportedException();
        }

        public Task<UiFolderPickerResult> PickFolderAsync(UiFolderPickerRequest request, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref otherDialogCount);
            throw new NotSupportedException();
        }

        public Task<UiSaveFilePickerResult> PickSaveFileAsync(UiSaveFilePickerRequest request, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref otherDialogCount);
            throw new NotSupportedException();
        }

        public Task<UiProgressResult> RunWithProgressAsync(
            UiProgressRequest request,
            Func<UiProgressContext, Task> operation,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref otherDialogCount);
            throw new NotSupportedException();
        }
    }

    /// <summary>更新情報を返し、ZIPの本文はヘッダーと一部だけ送って、破棄まで止めるローカルのHTTPサーバーです。</summary>
    private sealed class UpdatePackageServer : IAsyncDisposable
    {
        private const long PackageBytes = 1_048_576;
        private const string PackageFileName = "BeMusicSeeker-status-bar-test.zip";
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource lifetime = new();
        private readonly List<Task> connections = [];
        private readonly Task acceptLoop;
        private readonly int port;

        internal UpdatePackageServer()
        {
            listener.Start();
            port = ((IPEndPoint)listener.LocalEndpoint).Port;
            acceptLoop = AcceptAsync();
        }

        internal Uri ManifestUri => new($"http://127.0.0.1:{port}/update.json");

        internal TaskCompletionSource<bool> PartialBodySent { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>更新情報の先頭の資産と同じ内容の資産を作ります。</summary>
        internal UpdateAssetInfo CreateAsset() => new()
        {
            FileName = PackageFileName,
            Url = $"http://127.0.0.1:{port}/package.zip",
            Sha256 = new string('a', 64),
            SizeBytes = PackageBytes,
            IncludesChartInfoMetadata = false
        };

        public async ValueTask DisposeAsync()
        {
            lifetime.Cancel();
            listener.Stop();
            Task[] pending;
            lock (connections)
            {
                pending = [.. connections];
            }
            foreach (Task task in pending.Append(acceptLoop))
            {
                try { await task.ConfigureAwait(false); }
                catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException or SocketException or IOException) { }
            }
            lifetime.Dispose();
        }

        private async Task AcceptAsync()
        {
            while (!lifetime.IsCancellationRequested)
            {
                TcpClient client = await listener.AcceptTcpClientAsync(lifetime.Token).ConfigureAwait(false);
                Task connection = HandleAsync(client);
                lock (connections)
                {
                    connections.Add(connection);
                }
            }
        }

        private async Task HandleAsync(TcpClient client)
        {
            using (client)
            {
                NetworkStream stream = client.GetStream();
                string request = await ReadRequestHeadAsync(stream).ConfigureAwait(false);
                if (request.StartsWith("GET /update.json", StringComparison.Ordinal))
                {
                    UpdateAssetInfo asset = CreateAsset();
                    string manifest = "{\"version\":\"9999.0.0.0\",\"releasePageUrl\":\"http://127.0.0.1:" + port + "/release\","
                        + "\"assets\":[{\"fileName\":\"" + asset.FileName + "\",\"url\":\"" + asset.Url + "\",\"sha256\":\"" + asset.Sha256
                        + "\",\"sizeBytes\":" + asset.SizeBytes + ",\"includesChartInfoMetadata\":false}]}";
                    byte[] body = Encoding.UTF8.GetBytes(manifest);
                    await WriteAsync(stream, "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n").ConfigureAwait(false);
                    await stream.WriteAsync(body, lifetime.Token).ConfigureAwait(false);
                    await stream.FlushAsync(lifetime.Token).ConfigureAwait(false);
                    return;
                }

                await WriteAsync(stream, "HTTP/1.1 200 OK\r\nContent-Type: application/zip\r\nContent-Length: " + PackageBytes + "\r\nConnection: close\r\n\r\n").ConfigureAwait(false);
                await stream.WriteAsync(new byte[4096], lifetime.Token).ConfigureAwait(false);
                await stream.FlushAsync(lifetime.Token).ConfigureAwait(false);
                PartialBodySent.TrySetResult(true);
                await Task.Delay(Timeout.InfiniteTimeSpan, lifetime.Token).ConfigureAwait(false);
            }
        }

        private async Task WriteAsync(NetworkStream stream, string text)
            => await stream.WriteAsync(Encoding.ASCII.GetBytes(text), lifetime.Token).ConfigureAwait(false);

        private async Task<string> ReadRequestHeadAsync(NetworkStream stream)
        {
            var head = new StringBuilder();
            byte[] buffer = new byte[1];
            while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
            {
                int read = await stream.ReadAsync(buffer, lifetime.Token).ConfigureAwait(false);
                if (read == 0)
                {
                    throw new IOException("The update client closed before sending a complete request.");
                }
                head.Append((char)buffer[0]);
            }
            return head.ToString();
        }
    }

    private static void RunConstructorOnlyWithStatusBarTerminals(
        MainWindowProgressStatusBarTerminals terminals,
        Action<MainWindowViewModel, MainWindow, Window> test,
        IUiScheduler? uiScheduler = null)
    {
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            var lifetime = new MainWindowPresentationTestHarness.PresentationApplicationLifetime();
            MainWindowViewModel viewModel = new ApplicationComposition(
                runtimeOptions: MainWindowViewModelTestFactory.CreateRuntimeOptions(),
                settingsEditSession: new NoOpSettingsEditSession(TestSettingsFactory.CreateIsolatedSettings()),
                uiScheduler: uiScheduler ?? new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher),
                applicationLifetime: lifetime,
                cultureCatalog: TestApplicationContext.CreateCultureCatalog(),
                dialogService: UndeclaredDialogs.Create())
                .CreateMainWindowViewModelForTest();
            var ownership = new MainWindowTestLifetime(viewModel, lifetime.ShutdownRequested.Task);
            ownership.Run(() =>
            {
                MainWindowPresentationTestHarness.PrepareConstructorOnlyShell(viewModel);
                viewModel.StartupUpdateWorkflow.NotifyClosing();
                viewModel.ProgressHub.StartupProgress.SetStartupUiInteractionBlocked(false);
                MainWindow window = ownership.CreateWindow(() => new MainWindow(
                    viewModel,
                    settingsWindowCreated: null,
                    libraryReloadMenuTerminal: null,
                    regularLibraryTreeTerminal: null,
                    maintenanceTreeTerminal: null,
                    installTreeTerminal: null,
                    zeroNoteRecheckTerminal: null,

                    folderAutoRenameTerminal: null,
                    duplicateMaintenanceTerminal: null,
                    maintenanceRescanTerminal: null,
                    packageCatalogTerminal: null,
                    pendingInstallEstimationTerminal: null,
                    pendingInstallationTerminal: null,
                    installedLocationRepairTerminal: null,
                    pendingBulkMaintenanceTerminal: null,
                    mainChartCellEditTerminal: null,
                    selectedChartContextMenuTerminals: null,
                    playbackTerminal: null,
                    playlistWorkspaceTerminals: null,
                    progressStatusBarTerminals: terminals));
                TestUiDispatcherHost.ProcessQueuedPresentation();
                object content = window.Content;
                window.Content = null;
                var host = new Window { Width = 1100, Height = 700, Resources = window.Resources, Content = content, DataContext = viewModel };
                try
                {
                    scope.ShowAndWaitForContentRendered(host);
                    test(viewModel, window, host);
                }
                finally { host.Close(); }
            });
        });
    }

    private static IReadOnlyList<T> FindVisualChildren<T>(DependencyObject root)
        where T : DependencyObject
    {
        var result = new List<T>();
        Visit(root, result, new HashSet<DependencyObject>());
        return result;
    }

    private static void Visit<T>(DependencyObject current, List<T> result, HashSet<DependencyObject> visited)
        where T : DependencyObject
    {
        if (current == null || !visited.Add(current))
        {
            return;
        }
        if (current is T match)
        {
            result.Add(match);
        }
        if (current is Visual || current is System.Windows.Media.Media3D.Visual3D)
        {
            for (int index = 0; index < VisualTreeHelper.GetChildrenCount(current); index++)
            {
                Visit(VisualTreeHelper.GetChild(current, index), result, visited);
            }
        }
        foreach (object childValue in LogicalTreeHelper.GetChildren(current))
        {
            if (childValue is DependencyObject child)
            {
                Visit(child, result, visited);
            }
        }
    }

    private static T GetNamedElement<T>(MainWindow window, string name)
        where T : class
    {
        object? element = window.FindName(name);
        Assert.IsInstanceOfType(element, typeof(T), name);
        return (T)element!;
    }

    private sealed class AcceptedStatusBarTestDialogService : IUiDialogService
    {
        public Task<UiDialogResult> ShowMessageAsync(
            UiMessageRequest request,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK));

        public Task<UiDialogResult> ConfirmAsync(
            UiConfirmationRequest request,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK));

        public Task<UiWindowDialogResult<TResult>> ShowWindowAsync<TWindow, TResult>(
            UiWindowDialogRequest<TWindow, TResult> request,
            CancellationToken cancellationToken = default)
            where TWindow : Window => throw new NotSupportedException();

        public Task<UiFilePickerResult> PickFileAsync(
            UiFilePickerRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<UiFolderPickerResult> PickFolderAsync(
            UiFolderPickerRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<UiSaveFilePickerResult> PickSaveFileAsync(
            UiSaveFilePickerRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<UiProgressResult> RunWithProgressAsync(
            UiProgressRequest request,
            Func<UiProgressContext, Task> operation,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

}
