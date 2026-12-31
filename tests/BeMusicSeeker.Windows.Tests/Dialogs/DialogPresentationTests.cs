using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using BeMusicSeeker.Models.Update;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views;
using BeMusicSeeker.Views.Dialogs;
using BeMusicSeeker.Views.Settings;
using Parago.Windows;

namespace BeMusicSeeker.Tests;

[TestClass]
[DoNotParallelize]
public sealed class DialogPresentationTests
{
    /// <summary>6言語それぞれで実ボタンの4役割が現在の言語資源を表示し、固定英語や役割の取り違えを検出します。</summary>
    /// <remarks>実Contentへの接続を2つの代表構成で確認し、辞書とgetterの整合はLocalizationResourceParityTestsへ分担します。</remarks>
    [TestMethod]
    [DataRow("en-US")]
    [DataRow("fr-FR")]
    [DataRow("ja-JP")]
    [DataRow("ko-KR")]
    [DataRow("zh-CN")]
    [DataRow("zh-TW")]
    public void ThemedMessageBox_CurrentLanguageReachesEveryButtonRole(string cultureName)
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            CultureInfo previousCulture = Resources.Culture;
            try
            {
                Resources.Culture = CultureInfo.GetCultureInfo(cultureName);
                var owner = new Window { Width = 240, Height = 80, Content = new Border() };
                windowTest.ShowAndWaitForContentRendered(owner);
                AssertLocalizedMessageBoxResponse(windowTest, owner, MessageBoxButton.OKCancel, MessageBoxResult.OK, "click");
                AssertLocalizedMessageBoxResponse(windowTest, owner, MessageBoxButton.YesNoCancel, MessageBoxResult.Yes, "click");
            }
            finally { Resources.Culture = previousCulture; }
        });
    }

    /// <summary>表示を閉じて言語を変更した後の次の確認で新しい資源を表示し、初回言語の文言を保持する誤りを検出します。</summary>
    /// <remarks>同じownerの実モーダルを順に開き、表示中の言語変更は保証対象に含めません。</remarks>
    [TestMethod]
    public void ThemedMessageBox_NextPresentationUsesChangedLanguage()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            CultureInfo previousCulture = Resources.Culture;
            try
            {
                var owner = new Window { Width = 240, Height = 80, Content = new Border() };
                windowTest.ShowAndWaitForContentRendered(owner);
                Resources.Culture = CultureInfo.GetCultureInfo("ja-JP");
                AssertLocalizedMessageBoxResponse(windowTest, owner, MessageBoxButton.YesNoCancel, MessageBoxResult.Yes, "click");
                Resources.Culture = CultureInfo.GetCultureInfo("fr-FR");
                AssertLocalizedMessageBoxResponse(windowTest, owner, MessageBoxButton.YesNoCancel, MessageBoxResult.Yes, "click");
            }
            finally { Resources.Culture = previousCulture; }
        });
    }

    /// <summary>翻訳済みの4構成で明示応答とEnter・Escが実ボタンを通り、文言変更で応答の意味を変えないことを確認します。</summary>
    /// <remarks>公開AccessKeyManagerからキーを配送します。純粋な既定値規則と全体削除の取消分岐は既存の専用テストへ分担します。</remarks>
    [TestMethod]
    [DataRow(MessageBoxButton.OK, MessageBoxResult.OK, "enter")]
    [DataRow(MessageBoxButton.OKCancel, MessageBoxResult.OK, "click")]
    [DataRow(MessageBoxButton.OKCancel, MessageBoxResult.Cancel, "click")]
    [DataRow(MessageBoxButton.YesNo, MessageBoxResult.Yes, "click")]
    [DataRow(MessageBoxButton.YesNo, MessageBoxResult.No, "escape")]
    [DataRow(MessageBoxButton.YesNoCancel, MessageBoxResult.No, "click")]
    [DataRow(MessageBoxButton.YesNoCancel, MessageBoxResult.Yes, "enter")]
    [DataRow(MessageBoxButton.YesNoCancel, MessageBoxResult.Cancel, "escape")]
    public void ThemedMessageBox_LocalizedButtonsPreserveExplicitAndKeyboardResponses(
        MessageBoxButton buttons, MessageBoxResult response, string operationKind)
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            CultureInfo previousCulture = Resources.Culture;
            try
            {
                Resources.Culture = CultureInfo.GetCultureInfo("ja-JP");
                var owner = new Window { Width = 240, Height = 80, Content = new Border() };
                windowTest.ShowAndWaitForContentRendered(owner);
                AssertLocalizedMessageBoxResponse(windowTest, owner, buttons, response, operationKind);
            }
            finally { Resources.Culture = previousCulture; }
        });
    }

    private static void AssertLocalizedMessageBoxResponse(
        TestWindowPresentationScope windowTest, Window owner, MessageBoxButton buttons,
        MessageBoxResult response, string operationKind)
    {
        var labels = new Dictionary<MessageBoxResult, string>
        {
            [MessageBoxResult.OK] = Resources.DialogButtonOk,
            [MessageBoxResult.Yes] = Resources.DialogButtonYes,
            [MessageBoxResult.No] = Resources.DialogButtonNo,
            [MessageBoxResult.Cancel] = Resources.Cancel,
        };
        var rendered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var operated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Window? dialog = null;
        bool scheduled = false;
        int selectedClicks = 0;
        Task<ThemedMessageBoxResponse> operation = owner.Dispatcher.InvokeAsync(() => ThemedMessageBox.ShowWithStatus(
            owner, "Localized confirmation", "Confirmation", buttons, MessageBoxImage.Question, response,
            modalScopeFactory: window =>
            {
                dialog = window;
                windowTest.PrepareForOwnedPresentation(window);
                window.Closed += (_, _) => closed.TrySetResult();
                window.ContentRendered += (_, _) =>
                {
                    rendered.TrySetResult();
                    if (scheduled) { return; }
                    scheduled = true;
                    window.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                    {
                        Exception? operationFailure = null;
                        try
                        {
                            Assert.AreSame(owner, window.Owner);
                            Button[] actualButtons = FindVisualDescendants<Button>(window).ToArray();
                            MessageBoxResult[] roles = buttons switch
                            {
                                MessageBoxButton.OK => [MessageBoxResult.OK],
                                MessageBoxButton.OKCancel => [MessageBoxResult.OK, MessageBoxResult.Cancel],
                                MessageBoxButton.YesNo => [MessageBoxResult.Yes, MessageBoxResult.No],
                                MessageBoxButton.YesNoCancel => [MessageBoxResult.Yes, MessageBoxResult.No, MessageBoxResult.Cancel],
                                _ => throw new ArgumentOutOfRangeException(nameof(buttons)),
                            };
                            Assert.AreEqual(roles.Length, actualButtons.Length);
                            foreach (MessageBoxResult role in roles)
                            {
                                Button actual = actualButtons.Single(candidate =>
                                    AutomationProperties.GetAutomationId(candidate) == $"ThemedMessageBox{role}");
                                Assert.AreEqual(labels[role], actual.Content, $"{Resources.Culture.Name}: {role}");
                            }
                            Button selected = actualButtons.Single(candidate =>
                                AutomationProperties.GetAutomationId(candidate) == $"ThemedMessageBox{response}");
                            selected.Click += (_, _) => selectedClicks++;
                            if (operationKind == "click") { selected.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }
                            else
                            {
                                PresentationSource source = PresentationSource.FromVisual(window)
                                    ?? throw new InvalidOperationException("確認画面のPresentationSourceがありません。");
                                string key = operationKind switch
                                {
                                    "enter" => "\r",
                                    "escape" => "\u001B",
                                    _ => throw new ArgumentOutOfRangeException(nameof(operationKind)),
                                };
                                AccessKeyManager.ProcessKey(source, key, false);
                            }
                            Assert.AreEqual(1, selectedClicks, "応答は対応する実ボタンのClickを一度通る必要があります。");
                        }
                        catch (Exception failure) { operationFailure = failure; }
                        finally
                        {
                            if (window.IsVisible)
                            {
                                operationFailure ??= new InvalidOperationException("応答後も確認画面が閉鎖されませんでした。");
                                try { window.Close(); }
                                catch (Exception) { }
                            }
                        }
                        if (operationFailure != null) { operated.TrySetException(operationFailure); }
                        else { operated.TrySetResult(); }
                    }));
                };
                return UiDialogOwnerResolver.PushActiveModal(window);
            })).Task;
        Exception? primaryFailure = null;
        try
        {
            TestUiDispatcherHost.AwaitPresentationOnDispatcher(
                TestUiDispatcherHost.AwaitNotificationAsync(rendered.Task, operation, "localized message render"),
                "localized message render or failure");
            TestUiDispatcherHost.AwaitTaskOnDispatcher(operated.Task, "localized message UI operation");
            TestUiDispatcherHost.AwaitPresentationOnDispatcher(closed.Task, "localized message Closed");
            TestUiDispatcherHost.AwaitTaskOnDispatcher(operation, "localized message response");
            ThemedMessageBoxResponse actual = operation.GetAwaiter().GetResult();
            Assert.AreEqual(response, actual.MessageBoxResult);
            Assert.IsFalse(actual.ClosedWithoutSelection);
        }
        catch (Exception failure) { primaryFailure = failure; throw; }
        finally
        {
            try
            {
                if (dialog?.IsVisible == true) { dialog.Close(); }
                TestUiDispatcherHost.AwaitTaskOnDispatcher(operation, "localized message cleanup");
            }
            catch (Exception) when (primaryFailure != null) { }
        }
    }

    /// <summary>本文の後に警告色の太字段落を追加し、空・空白・nullの警告が余分な段落を残さないことを確認します。</summary>
    [TestMethod]
    public void ThemedMessageBox_ShowsNonBlankWarningTextInWarningBrushAndOmitsEmptyOrNull()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            string[] shown = ["警告の一行目" + Environment.NewLine + "警告の二行目"];
            foreach ((string? warning, bool expected) in new (string?, bool)[]
            {
                (shown[0], true),
                (string.Empty, false),
                ("   ", false),
                (null, false)
            })
            {
                Window dialog = ThemedMessageBox.BuildDialogForPresentation(
                    owner: null,
                    messageBoxText: "Presentation contract message",
                    caption: "Presentation",
                    button: MessageBoxButton.OKCancel,
                    icon: MessageBoxImage.Information,
                    initialResult: MessageBoxResult.Cancel,
                    warningMessageBoxText: warning,
                    setResult: _ => { });
                try
                {
                    windowTest.ShowAndWaitForContentRendered(dialog);
                    dialog.UpdateLayout();
                    object warningBrush = dialog.FindResource("App.WarningTextBrush");
                    FlowDocumentScrollViewer viewer = FindVisualDescendants<FlowDocumentScrollViewer>(dialog).Single();
                    Assert.IsTrue(viewer.ActualHeight < viewer.MaxHeight, "短い通知は本文に応じた高さで表示します。");
                    FlowDocument document = viewer.Document;
                    Assert.AreEqual(expected ? 2 : 1, document.Blocks.Count);
                    Block body = document.Blocks.FirstBlock;
                    Assert.AreEqual("Presentation contract message", new TextRange(body.ContentStart, body.ContentEnd).Text);
                    Assert.AreSame(dialog.FindResource("App.TextBrush"), body.Foreground);
                    if (expected)
                    {
                        Block extra = document.Blocks.LastBlock;
                        Assert.AreEqual(warning, new TextRange(extra.ContentStart, extra.ContentEnd).Text);
                        Assert.AreSame(warningBrush, extra.Foreground);
                        Assert.AreEqual(FontWeights.SemiBold, extra.FontWeight);
                    }
                }
                finally
                {
                    if (dialog.IsVisible) { dialog.Close(); }
                }
            }
        });
    }

    /// <summary>長いパスを折り返しても選択文字列を変えず、警告をまたぐ選択・標準のコピーと全選択・スクロール後の本文末尾とボタンへの到達を保ちます。</summary>
    [TestMethod]
    public void ThemedMessageBox_SelectsOriginalTextAcrossWrappedPathAndWarning()
    {
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            string path = @"C:\music\" + new string('m', 180) + ".bms";
            string body = path + "\r\n\r\n" + string.Concat(Enumerable.Repeat("原因\r\n", 35)) + "本文末尾";
            const string warning = "追加警告";
            Window dialog = ThemedMessageBox.BuildDialogForPresentation(null, body, "読込みエラー", MessageBoxButton.OK,
                MessageBoxImage.Error, MessageBoxResult.OK, warning, _ => { });
            try
            {
                scope.ShowAndWaitForContentRendered(dialog);
                FlowDocumentScrollViewer viewer = FindVisualDescendants<FlowDocumentScrollViewer>(dialog).Single();
                Assert.AreEqual("読込みエラー", dialog.Title);
                Assert.IsTrue(viewer.IsSelectionEnabled && viewer.Focusable);
                Assert.IsFalse(viewer.IsToolBarVisible);
                TextPointer start = FindFirstTextPointer(viewer.Document);
                TextPointer pathEnd = start.GetPositionAtOffset(path.Length);
                Assert.IsTrue(pathEnd.GetCharacterRect(LogicalDirection.Backward).Top > start.GetCharacterRect(LogicalDirection.Forward).Top);
                viewer.Selection.Select(start, pathEnd);
                Assert.AreEqual(path, viewer.Selection.Text);
                Assert.IsTrue(ApplicationCommands.Copy.CanExecute(null, viewer));
                Block last = viewer.Document.Blocks.LastBlock;
                TextPointer warningStart = last.ContentStart.GetNextInsertionPosition(LogicalDirection.Forward);
                viewer.Selection.Select(start.GetPositionAtOffset(body.Length - 2), warningStart.GetPositionAtOffset(2));
                Assert.AreEqual("末尾\n追加", viewer.Selection.Text.ReplaceLineEndings("\n"));
                ApplicationCommands.SelectAll.Execute(null, viewer);
                Assert.AreEqual((body + "\r\n" + warning).ReplaceLineEndings("\n"), viewer.Selection.Text.ReplaceLineEndings("\n").TrimEnd('\n'));

                ScrollViewer scroll = FindVisualDescendants<ScrollViewer>(viewer).Single(host => host.Name == "PART_ContentHost");
                Assert.IsTrue(scroll.ScrollableHeight > 0);
                scroll.ScrollToEnd();
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual(scroll.ScrollableHeight, scroll.VerticalOffset, 0.25);
                AssertVisualBoundsInside((FrameworkElement)dialog.Content,
                    FindVisualDescendants<Button>(dialog).Single(button => AutomationProperties.GetAutomationId(button) == "ThemedMessageBoxOK"));
            }
            finally { dialog.Close(); }
        });
    }

    /// <summary>
    /// 削除の一括確認で、対象の区分・削除方法・フォルダの有無に応じて、件数・警告・チェックの有無と初期値・一覧・既定ボタンが変わることを確認します。
    /// 確定では表示中のチェックの値を返し、EscキーのIsCancelを含む取消では確定しません。
    /// </summary>
    [TestMethod]
    [DataRow(false, true, 2, 0)]
    [DataRow(false, false, 2, 0)]
    [DataRow(false, true, 0, 0)]
    [DataRow(false, false, 0, 1)]
    [DataRow(true, true, 0, 0)]
    [DataRow(true, false, 0, 0)]
    public void ChartDeleteConfirmDialog_ShowsScopeAndReturnsVisibleChoice(bool pending, bool recycle, int deletableCount, int protectedCount)
    {
        string[] deletable = [.. Enumerable.Range(1, deletableCount).Select(index => @"C:\Songs\Folder" + index)];
        string[] protectedFolders = [.. Enumerable.Range(1, protectedCount).Select(index => @"C:\Protected" + index)];
        bool offersFolders = pending || deletableCount + protectedCount > 0;
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            var owner = new Window { Width = 240, Height = 90, Content = new Border() };
            windowTest.ShowAndWaitForContentRendered(owner);
            var coordinator = new UiDialogCoordinator(new UiDialogOwnerResolver(), window =>
            {
                windowTest.PrepareForOwnedPresentation(window);
                return UiDialogOwnerResolver.PushActiveModal(window);
            });
            foreach (bool accept in new[] { true, false })
            {
                var operated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var request = new UiWindowDialogRequest<ChartDeleteConfirmDialog, bool>(() =>
                {
                    var created = new ChartDeleteConfirmDialog(new ChartDeleteConfirmationRequest(pending, recycle, 12, deletable, protectedFolders));
                    created.ContentRendered += (_, _) => created.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                    {
                        try
                        {
                            Button target = AssertContentAndGetButton(created, accept);
                            ((IInvokeProvider)new ButtonAutomationPeer(target).GetPattern(PatternInterface.Invoke)!).Invoke();
                            operated.TrySetResult();
                        }
                        catch (Exception failure) { operated.TrySetException(failure); if (created.IsVisible) { created.Close(); } }
                    }));
                    return created;
                }, created => created.DeletesWholeFolders, owner);
                Task<UiWindowDialogResult<bool>> operation = owner.Dispatcher.InvokeAsync(() => coordinator.ShowWindowAsync(request)).Task.Unwrap();
                TestUiDispatcherHost.AwaitTaskOnDispatcher(operation, "chart-delete-confirmation");
                operated.Task.GetAwaiter().GetResult();
                UiWindowDialogResult<bool> result = operation.GetAwaiter().GetResult();
                Assert.AreEqual(accept, result.IsAccepted);
                Assert.AreEqual(accept && offersFolders && !recycle, result.Value);
            }
        });

        Button AssertContentAndGetButton(ChartDeleteConfirmDialog dialog, bool accept)
        {
            string[] texts = [.. FindVisualDescendants<TextBlock>(dialog).Where(text => text.IsVisible).Select(text => text.Text)];
            CollectionAssert.Contains(texts, string.Format(
                recycle ? Resources.ChartDelete_confirm_recycle_format : Resources.ChartDelete_confirm_permanent_format, 12));
            Assert.AreEqual(!recycle, texts.Contains(Resources.ChartDelete_confirm_permanent_warning));
            var check = (CheckBox)dialog.FindName("wholeFolderCheckBox");
            Assert.AreEqual(offersFolders, check.IsVisible);
            Assert.AreEqual(offersFolders && recycle, check.IsChecked);
            AssertFolderList("deletableFolderList", deletable);
            AssertFolderList("protectedFolderList", protectedFolders);
            var ok = (Button)dialog.FindName("acceptButton");
            var cancel = (Button)dialog.FindName("cancelButton");
            Assert.AreEqual(pending && recycle, ok.IsDefault);
            Assert.AreEqual(!(pending && recycle), cancel.IsDefault);
            Assert.IsTrue(cancel.IsCancel, "Escはキャンセルのボタンです。");
            // 初期値ではなく、確定時に表示しているチェックの値を返すことを観測します。
            if (offersFolders) { check.IsChecked = !check.IsChecked; }
            return accept ? ok : cancel;

            void AssertFolderList(string name, string[] paths)
            {
                var list = (TextBox)dialog.FindName(name);
                Assert.AreEqual(paths.Length > 0, list.IsVisible);
                Assert.IsTrue(list.IsReadOnly);
                Assert.AreEqual(string.Join(Environment.NewLine, paths), list.Text);
            }
        }
    }

    /// <summary>各dialogの実表示で役割別styleと外部sentinel・Applicationへの非波及を確認します。設定の環境カードと通常ラジオを区別し、BMS/BMT・選択recordの確定はPrimary、取消とroot/scoreの再試行はQuietとして確認します。</summary>
    [TestMethod]
    [DataRow("SettingsWindow")]
    [DataRow("ReleaseNotesWindow")]
    [DataRow("UpdateAvailableDialog")]
    [DataRow("ChartDeleteConfirmDialog")]
    [DataRow("PlayHistoryFolderDisplayPresetEditDialog")]
    [DataRow("Lr2PlayHistorySchemaUninstallDialog")]
    [DataRow("ProgressDialog")]
    [DataRow("ThemedMessageBox")]
    [DataRow("InitialSetupLanguageDialog")]
    [DataRow("PlaylistImportDialog")]
    [DataRow("PlaylistPropertyDialog")]
    [DataRow("PlaylistSummaryBulkEditDialog")]
    [DataRow("GitHubStarPromptDialog")]
    public void CustomDialogScope_UsesAppliedCanonicalRolesAndKeepsOuterSentinelIsolated(string dialogName)
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            PresentationFixture fixture = CreateFixture(dialogName);
            SentinelHost sentinelHost = CreateSentinelHost(fixture);
            try
            {
                AssertSentinelStyle(sentinelHost.SentinelButton, sentinelHost.SentinelStyle);
                windowTest.ShowAndWaitForContentRendered(fixture.HostWindow);
                fixture.HostWindow.UpdateLayout();
                if (fixture.HostWindow is SettingsWindow)
                {
                    foreach (Expander details in FindVisualDescendants<Expander>(fixture.HostWindow).ToArray()) { details.IsExpanded = true; }
                    fixture.HostWindow.UpdateLayout();
                }
                AssertSentinelStyle(sentinelHost.SentinelButton, sentinelHost.SentinelStyle);
                TabControl? importTabs = fixture.HostWindow is PlaylistImportDialog importDialog ? (TabControl)importDialog.FindName("importNavigation") : null;
                if (importTabs != null)
                {
                    // 入力元のタブは選択中のページだけが視覚木にあるため、全操作が並ぶURL・ファイルのタブで操作の一覧を照合する。
                    importTabs.SelectedIndex = 2;
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    fixture.HostWindow.UpdateLayout();
                }
                AssertCanonicalPresentation(fixture);
                if (importTabs != null)
                {
                    foreach (int page in new[] { 0, 1 })
                    {
                        importTabs.SelectedIndex = page;
                        TestUiDispatcherHost.ProcessQueuedPresentation();
                        fixture.HostWindow.UpdateLayout();
                        AssertCanonicalControlRole<TextBox>(fixture.PresentationRoot, "TextBox", "App.Canonical.TextBoxStyle");
                        AssertCanonicalControlRole<CheckBox>(fixture.PresentationRoot, "CheckBox", "App.Canonical.CheckBoxStyle");
                    }
                }
                if (fixture.HostWindow is SettingsWindow settings)
                {
                    // 同じ外側sentinelの下で、環境カード以外の通常ラジオにも共通の描画が適用される。
                    ((TabControl)settings.FindName("settingsNavigation")).SelectedItem = settings.FindName("navigationPlayback");
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    settings.UpdateLayout();
                    Assert.IsTrue(FindVisualDescendants<RadioButton>(settings).Any(radio => radio.TemplatedParent == null));
                    AssertCanonicalRadioButtonRoles(fixture);
                    ((TabControl)settings.FindName("settingsNavigation")).SelectedItem = settings.FindName("navigationPlayerIntegration");
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    settings.UpdateLayout();
                    AssertCanonicalRadioButtonRoles(fixture);
                    foreach (ButtonExpectation expectation in new[]
                    {
                        ButtonWithAutomationId("SettingsResyncLr2SongDb", DialogButtonRole.Neutral, "settings resync song database"),
                        ButtonWithAutomationId("SettingsInstallOrRepairLr2PlayHistorySchema", DialogButtonRole.Neutral, "settings install or repair schema"),
                        ButtonWithAutomationId("SettingsImportBeatorajaTableUrls", DialogButtonRole.Quiet, "settings import table URLs"),
                        ButtonWithAutomationId("SettingsConfirmbmt", DialogButtonRole.Primary, "settings confirm BMT output"),
                        ButtonWithAutomationId("SettingsCancelbmt", DialogButtonRole.Quiet, "settings discard BMT candidates"),
                    })
                    {
                        Button button = FindVisualDescendants<Button>(settings).Single(candidate =>
                            AutomationProperties.GetAutomationId(candidate) == expectation.AutomationId);
                        AssertCanonicalButtonRole(fixture, button, expectation);
                    }
                    ((TabControl)settings.FindName("settingsNavigation")).SelectedItem = settings.FindName("navigationRightClick");
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    settings.UpdateLayout();
                    foreach (ButtonExpectation expectation in new[]
                    {
                        ButtonWithAutomationId("SettingsConfirmweb", DialogButtonRole.Primary, "settings confirm Web record"),
                        ButtonWithAutomationId("SettingsCancelweb", DialogButtonRole.Quiet, "settings discard Web record candidate"),
                        ButtonWithAutomationId("SettingsConfirmprogram", DialogButtonRole.Primary, "settings confirm program record"),
                        ButtonWithAutomationId("SettingsCancelprogram", DialogButtonRole.Quiet, "settings discard program record candidate"),
                    })
                    {
                        Button button = FindVisualDescendants<Button>(settings).Single(candidate =>
                            AutomationProperties.GetAutomationId(candidate) == expectation.AutomationId);
                        AssertCanonicalButtonRole(fixture, button, expectation);
                    }
                    AssertSentinelStyle(sentinelHost.SentinelButton, sentinelHost.SentinelStyle);
                }
                AssertApplicationResourcesDoNotImplicitlyAdoptCanonicalStyle(fixture, windowTest);
            }
            finally
            {
                if (fixture.HostWindow.IsVisible)
                {
                    if (fixture.HostWindow is SettingsWindow settingsWindow)
                    {
                        settingsWindow.CloseForOwnerShutdown();
                    }
                    else
                    {
                        fixture.HostWindow.Close();
                    }
                }
                if (sentinelHost.Window != fixture.HostWindow && sentinelHost.Window.IsVisible)
                {
                    sentinelHost.Window.Close();
                }
                fixture.Cleanup();
            }
        });
    }

    /// <summary>実更新buttonのshell失敗では正確なURLを一度だけ要求し、通知失敗でも成功で閉じず実イベント終端を待ちます。</summary>
    [TestMethod]
    [DataRow(true, 0)] // 適用button、Failed通知。
    [DataRow(true, 1)] // 適用button、待機後に通知Taskが失敗。
    [DataRow(true, 2)] // 適用button、通知呼出しが同期失敗。
    [DataRow(false, 0)] // 配布ページbutton、Failed通知。
    [DataRow(false, 1)] // 配布ページbutton、待機後に通知Taskが失敗。
    [DataRow(false, 2)] // 配布ページbutton、通知呼出しが同期失敗。
    public void UpdateLinkLaunchFailureKeepsWindowAndDrainsCompiledEvent(bool applyButton, int notificationFailureKind)
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            const string releaseUrl = "https://example.test/releases/v2.2.0.0";
            var shell = new FailingUpdateShellGateway();
            var noticeStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseNotice = new TaskCompletionSource<UiDialogResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var dialogs = new FileDbReportRecordingDialogs
            {
                MessageHandler = _ =>
                {
                    noticeStarted.TrySetResult();
                    if (notificationFailureKind == 2) { throw new IOException("update notice synchronous failure"); }
                    return releaseNotice.Task;
                }
            };
            PresentationFixture fixture = CreateUpdateAvailableFixture(
                UpdateCheckResult.Available(new Version(2, 2, 0, 0), "2.1.0.0", "2.2.0.0",
                    [new UpdateAssetInfo
                    {
                        FileName = "app.zip", Url = "https://example.test/app.zip",
                        Sha256 = new string('a', 64), SizeBytes = 1
                    }], releaseUrl), shell, dialogs);
            Task? terminal = null;
            try
            {
                windowTest.ShowAndWaitForContentRendered(fixture.HostWindow);
                Button button = FindVisualDescendants<Button>(fixture.HostWindow).Single(candidate =>
                    AutomationProperties.GetAutomationId(candidate) == (applyButton ? "UpdateApply" : "UpdateOpenReleasePage"));
                terminal = MainWindowEventCompletion.CaptureAsyncEventCompletion(
                    () => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button)));
                TestUiDispatcherHost.AwaitTaskOnDispatcher(
                    TestUiDispatcherHost.AwaitNotificationAsync(noticeStarted.Task, terminal, "update link failure notice"),
                    "update notice-or-event");
                Assert.AreEqual(1, shell.Requests.Count);
                Assert.AreEqual(ExternalShellRequestKind.Url, shell.Requests.Single().Kind);
                Assert.AreEqual(releaseUrl, shell.Requests.Single().Target);
                Assert.AreEqual(1, dialogs.Messages.Count);
                Assert.AreSame(fixture.HostWindow, dialogs.Messages.Single().Owner);
                StringAssert.Contains(dialogs.Messages.Single().MessageBoxText, shell.Failure.Message);
                Assert.IsTrue(fixture.HostWindow.IsVisible);
                if (notificationFailureKind != 2) { Assert.IsFalse(terminal.IsCompleted); }
                if (notificationFailureKind == 1) { releaseNotice.TrySetException(new IOException("update notice awaited failure")); }
                else { releaseNotice.TrySetResult(UiDialogResult.NotShown(UiDialogStatus.Failed)); }
                TestUiDispatcherHost.AwaitTaskOnDispatcher(terminal, "update actual event terminal");
                Assert.IsTrue(fixture.HostWindow.IsVisible);
                Assert.IsFalse(fixture.HostWindow.DialogResult == true);
                Assert.AreEqual(1, dialogs.Messages.Count);
            }
            finally
            {
                releaseNotice.TrySetResult(UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK));
                if (terminal != null) { TestUiDispatcherHost.AwaitTaskOnDispatcher(terminal, "update actual event finally"); }
                if (fixture.HostWindow.IsVisible) { fixture.HostWindow.Close(); }
                fixture.Cleanup();
            }
        });
    }

    /// <summary>リリースノートとschema削除画面を実表示し、内容と意味を持つ操作をclient内に保って切り取りを防ぎます。</summary>
    [TestMethod]
    [DataRow("ReleaseNotesWindow")]
    [DataRow("Lr2PlayHistorySchemaUninstallDialog")]
    [DataRow("GitHubStarPromptDialog")]
    public void NonExceptionNativeWindows_KeepSemanticContentInsideClientBounds(string dialogName)
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            PresentationFixture fixture = CreateFixture(dialogName);
            try
            {
                windowTest.ShowAndWaitForContentRendered(fixture.HostWindow);
                fixture.HostWindow.UpdateLayout();
                AssertNativeSemanticContentReachable(fixture, dialogName);
            }
            finally
            {
                if (fixture.HostWindow.IsVisible)
                {
                    fixture.HostWindow.Close();
                }

                fixture.Cleanup();
            }
        });
    }

    /// <summary>通常native画面の実本文を測り、本文余白の一回適用とviewerのclient端への到達を確認します。</summary>
    [TestMethod]
    [DataRow("ReleaseNotesWindow")]
    [DataRow("Lr2PlayHistorySchemaUninstallDialog")]
    public void OrdinaryNativeWindows_BodyViewportReachesClientEdgeAndOwnsSingleInset(string dialogName)
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            PresentationFixture fixture = CreateFixture(dialogName);
            try
            {
                windowTest.ShowAndWaitForContentRendered(fixture.HostWindow);
                fixture.HostWindow.UpdateLayout();

                var client = (FrameworkElement)fixture.HostWindow.Content;
                if (dialogName == "ReleaseNotesWindow")
                {
                    var document = (FlowDocumentScrollViewer)client;
                    Assert.AreEqual(new Thickness(16), document.Document.PagePadding);
                    ScrollViewer documentHost = FindVisualDescendants<ScrollViewer>(document).Single(viewer => viewer.Name == "PART_ContentHost");
                    Assert.AreEqual(client.ActualWidth, GetVisualBounds(client, documentHost).Right, 0.25d);
                }
                else
                {
                    ScrollViewer body = FindVisualDescendants<ScrollViewer>(client)
                        .Single(viewer => viewer.Content is StackPanel);
                    var presenter = (ScrollContentPresenter)body.Template.FindName("PART_ScrollContentPresenter", body);
                    var content = (FrameworkElement)body.Content;
                    Assert.AreEqual(0d, GetVisualBounds(client, body).Left, 0.25d);
                    Assert.AreEqual(client.ActualWidth, GetVisualBounds(client, body).Right, 0.25d);
                    Assert.AreEqual(new Thickness(16), body.Padding);
                    Assert.AreEqual(16d, GetVisualBounds(body, presenter).Left, 0.25d);
                    Assert.AreEqual(0d, GetVisualBounds(presenter, content).Left, 0.25d);
                    Assert.AreEqual(presenter.ActualWidth, content.ActualWidth, 0.25d);
                }
            }
            finally
            {
                if (fixture.HostWindow.IsVisible)
                {
                    fixture.HostWindow.Close();
                }

                fixture.Cleanup();
            }
        });
    }

    /// <summary>多数playlistのpresetで末尾までscrollして選択でき、resize後もviewportと保存・取消操作が表示範囲内で使えます。</summary>
    [TestMethod]
    public void PlayHistoryPresetDialog_UsesBoundedResizablePlaylistViewport()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            MainWindowViewModel owner = MainWindowViewModelTestFactory.Create();
            PlayHistoryFolderDisplayPresetEditSession session = new(
                sourcePreset: null,
                name: "Viewport preset",
                playlistOptions: Enumerable.Range(1, 48)
                    .Select(index => new PlayHistoryFolderPresetPlaylistOption(
                        new PlaylistTablePresentationSnapshot(
                            index,
                            "Playlist " + index,
                            "Playlist " + index,
                            "P" + index,
                            "P" + index,
                            isRootFolder: false,
                            outputDirectory: string.Empty,
                            customFolderOutputBaseName: string.Empty),
                        isSelected: false,
                        selectionChanged: null)));
            var dialog = new PlayHistoryFolderDisplayPresetEditDialog(owner.SettingDialog, session, UndeclaredDialogs.Create())
            {
                Height = 360d,
                Width = 560d
            };

            try
            {
                windowTest.ShowAndWaitForContentRendered(dialog);
                dialog.UpdateLayout();

                var playlistList = (ListBox)dialog.FindName("PlaylistOptionsList")!;
                ScrollViewer playlistViewport = FindVisualDescendants<ScrollViewer>(playlistList).Single();
                Button saveButton = FindVisualDescendants<Button>(dialog)
                    .Single(button => AutomationProperties.GetAutomationId(button) == "PlayHistoryPresetSave");
                Button cancelButton = FindVisualDescendants<Button>(dialog)
                    .Single(button => AutomationProperties.GetAutomationId(button) == "PlayHistoryPresetCancel");

                Assert.IsTrue(playlistViewport.ViewportHeight > 0d);
                AssertVisualBoundsInside(dialog, playlistList);
                Assert.IsTrue(
                    playlistViewport.ScrollableHeight > 0d,
                    $"The playlist viewport must expose a positive scroll extent (viewport={playlistViewport.ViewportHeight}, extent={playlistViewport.ScrollableHeight}, list={playlistList.ActualHeight}, dialog={dialog.ActualHeight}, content={((FrameworkElement)dialog.Content).ActualHeight}, items={playlistList.Items.Count}).");
                Assert.IsTrue(saveButton.IsDefault, "The affirmative action must be the dialog default.");
                Assert.IsTrue(cancelButton.IsCancel, "The quiet action must be the dialog cancel route.");
                AssertVisualBoundsInside(dialog, saveButton);
                AssertVisualBoundsInside(dialog, cancelButton);

                PlayHistoryFolderPresetPlaylistOption lastOption = session.PlaylistOptions[^1];
                Assert.IsNull(
                    playlistList.ItemContainerGenerator.ContainerFromItem(lastOption),
                    "The final playlist must remain unrealized before the virtualized viewport reaches it.");
                playlistList.ScrollIntoView(lastOption);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                dialog.UpdateLayout();
                ListBoxItem lastContainer = FindVisualDescendants<ListBoxItem>(playlistList)
                    .Single(item => ReferenceEquals(item.DataContext, lastOption));
                CheckBox lastCheckBox = FindVisualDescendants<CheckBox>(lastContainer).Single();
                AutomationPeer checkBoxPeer = UIElementAutomationPeer.CreatePeerForElement(lastCheckBox)
                    ?? throw new AssertFailedException("The last playlist checkbox must expose UI automation.");
                IToggleProvider toggleProvider = checkBoxPeer.GetPattern(PatternInterface.Toggle) as IToggleProvider
                    ?? throw new AssertFailedException("The last playlist checkbox must expose Toggle automation.");
                toggleProvider.Toggle();
                Assert.IsTrue(lastOption.IsSelected, "The last playlist must be selectable after scrolling it into view.");

                double compactViewportHeight = playlistViewport.ViewportHeight;
                double requestedExpandedHeight = 760d;
                dialog.Height = requestedExpandedHeight;
                dialog.UpdateLayout();
                Assert.AreEqual(
                    requestedExpandedHeight,
                    dialog.ActualHeight,
                    1d,
                    "The dialog must honor a larger user resize instead of applying a hidden fixed maximum.");
                Assert.IsTrue(
                    playlistViewport.ViewportHeight > compactViewportHeight,
                    $"Expanding the dialog must grow the playlist viewport (before={compactViewportHeight}, after={playlistViewport.ViewportHeight}, list={playlistList.ActualHeight}, presenter={FindVisualDescendants<ScrollContentPresenter>(playlistViewport).Single().ActualHeight}, panel={((IScrollInfo)FindVisualDescendants<VirtualizingStackPanel>(playlistViewport).Single()).ViewportHeight}).");
                AssertVisualBoundsInside(dialog, playlistList);

                dialog.Height = Math.Max(dialog.MinHeight, 360d);
                dialog.UpdateLayout();
                Assert.IsTrue(saveButton.IsEnabled);
                Assert.IsTrue(cancelButton.IsEnabled);
                AssertVisualBoundsInside(dialog, saveButton);
                AssertVisualBoundsInside(dialog, cancelButton);
            }
            finally
            {
                if (dialog.IsVisible)
                {
                    dialog.Close();
                }

                owner.SettingDialog.Dispose();
            }
        });
    }

    /// <summary>リリースノートを実表示し、実文書hostのoverlayと100→150→100のzoomで選択・末尾到達・枠内2 DIPを保持します。</summary>
    [TestMethod]
    public void ReleaseNotes_PreservesReadOnlySelectionAndScrollViewport()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            var window = new ReleaseNotesWindow(UndeclaredDialogs.Create());
            try
            {
                windowTest.ShowAndWaitForContentRendered(window);
                window.UpdateLayout();

                FlowDocumentScrollViewer viewer = FindVisualDescendants<FlowDocumentScrollViewer>(window)
                    .Single(item => item.Visibility == Visibility.Visible);
                Assert.IsTrue(viewer.IsSelectionEnabled, "Release Notes must remain selection-enabled.");
                Assert.IsFalse(viewer.IsToolBarVisible, "Release Notes must not expose an editing toolbar.");
                Assert.AreEqual(ScrollBarVisibility.Auto, viewer.VerticalScrollBarVisibility);
                Assert.AreEqual(ScrollBarVisibility.Disabled, viewer.HorizontalScrollBarVisibility);
                ScrollViewer contentHost = FindVisualDescendants<ScrollViewer>(viewer).Single(host => host.Name == "PART_ContentHost");
                Assert.AreSame(viewer.FindResource("App.Canonical.ScrollViewerTemplate"), contentHost.Template);
                TextPointer start = FindFirstTextPointer(viewer.Document);
                viewer.Selection.Select(start, start.GetPositionAtOffset(1, LogicalDirection.Forward));
                double? rightEdge = null;
                foreach (double zoom in new[] { 100d, 150d, 100d })
                {
                    viewer.Zoom = zoom;
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    window.UpdateLayout();
                    Assert.AreEqual(new Thickness(16), viewer.Document.PagePadding, "PagePaddingの基準値はzoomで書き換えない。");
                    Assert.IsFalse(viewer.Selection.IsEmpty, "zoom後も文書選択を保持する。");
                    Assert.IsTrue(contentHost.ScrollableHeight > 0d);
                    contentHost.ScrollToEnd();
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    Assert.AreEqual(contentHost.ScrollableHeight, contentHost.VerticalOffset, 0.25d);
                    double chromeRight = AssertVerticalThumbInset(contentHost, contentHost.ActualWidth);
                    if (rightEdge.HasValue)
                    {
                        Assert.AreEqual(rightEdge.Value, chromeRight, 0.25d, "文書のzoomはバーの枠基準を移動しない。");
                    }
                    rightEdge = chromeRight;
                }
            }
            finally
            {
                if (window.IsVisible)
                {
                    window.Close();
                }
            }
        });
    }

    /// <summary>実テキスト選択後の標準menuがCopy/SelectAllを提供し、独自menuやCut/Pasteの編集操作へ置換しません。</summary>
    [TestMethod]
    public void ReleaseNotes_UsesFrameworkOwnedSelectionMenuRoles()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            var window = new ReleaseNotesWindow(UndeclaredDialogs.Create());
            try
            {
                windowTest.ShowAndWaitForContentRendered(window);
                window.UpdateLayout();

                FlowDocumentScrollViewer viewer = FindVisualDescendants<FlowDocumentScrollViewer>(window)
                    .Single(item => item.Visibility == Visibility.Visible);
                FlowDocument document = viewer.Document;
                Assert.IsTrue(viewer.IsSelectionEnabled, "Release Notes must remain selection-enabled.");
                Assert.AreEqual(
                    DependencyProperty.UnsetValue,
                    viewer.ReadLocalValue(FrameworkElement.ContextMenuProperty),
                    "Release Notes must not define a local custom ContextMenu.");
                TextPointer selectionStart = FindFirstTextPointer(document);
                TextPointer selectionEnd = selectionStart.GetPositionAtOffset(1, LogicalDirection.Forward);
                viewer.Selection.Select(selectionStart, selectionEnd);
                Assert.IsFalse(viewer.Selection.IsEmpty, "The framework menu role check must use a nonempty document selection.");
                ContextMenu menu = GetFrameworkContextMenu(viewer);
                try
                {
                    MenuItem[] commandItems = menu.Items
                        .OfType<MenuItem>()
                        .Where(item => item.Command != null)
                        .ToArray();
                    Assert.AreEqual(
                        2,
                        commandItems.Length,
                        "The framework-owned Release Notes menu must expose its two command roles.");
                    CollectionAssert.AreEqual(
                        new[] { ApplicationCommands.Copy, ApplicationCommands.SelectAll },
                        commandItems.Select(item => item.Command).ToArray(),
                        "The framework-owned Release Notes menu must expose Copy and Select All commands.");
                    Assert.IsFalse(
                        commandItems.Any(item => item.Command is RoutedCommand command
                            && (command == ApplicationCommands.Cut || command == ApplicationCommands.Paste)),
                        "Release Notes must not expose editing commands that the framework viewer does not own.");
                }
                finally
                {
                    menu.IsOpen = false;
                }
            }
            finally
            {
                if (window.IsVisible)
                {
                    window.Close();
                }
            }
        });
    }

    /// <summary>長い補足を持つ進捗画面を実表示し、本文・補足・progress・取消をclient内へ配置して重なりを防ぎます。</summary>
    [TestMethod]
    public void ProgressDialog_WithSubLabelAndCancel_RendersContentInsideItsClientBounds()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            var dialog = new ProgressDialog(new ProgressDialogSettings(
                showSubLabel: true,
                showCancelButton: true,
                showProgressBarIndeterminate: true))
            {
                Label = "Loading a long-running operation",
                SubLabel = string.Join(" ", Enumerable.Repeat(
                    "Preparing the selected files before the operation starts.",
                    8))
            };

            windowTest.ShowAndWaitForContentRendered(dialog);
            dialog.UpdateLayout();

            var content = (FrameworkElement)dialog.Content;
            var progressBar = (ProgressBar)dialog.FindName("ProgressBar")!;
            var cancelButton = (Button)dialog.FindName("CancelButton")!;
            var textLabel = (TextBlock)dialog.FindName("TextLabel")!;
            var subTextLabel = (TextBlock)dialog.FindName("SubTextLabel")!;

            Assert.IsTrue(content.ActualWidth > 0 && content.ActualHeight > 0);
            Assert.IsTrue(dialog.ActualHeight + 0.5 >= dialog.MinHeight);
            Assert.IsTrue(progressBar.ActualWidth > 0 && progressBar.ActualHeight > 0);
            Assert.IsTrue(cancelButton.ActualWidth > 0 && cancelButton.ActualHeight > 0);
            Assert.IsTrue(cancelButton.IsEnabled);
            Assert.IsTrue(cancelButton.IsHitTestVisible);
            Assert.IsTrue(textLabel.ActualWidth > 0 && textLabel.ActualHeight > 0);
            Assert.IsTrue(subTextLabel.ActualWidth > 0 && subTextLabel.ActualHeight > 0);

            AssertVisualBoundsInside(content, textLabel);
            AssertVisualBoundsInside(content, subTextLabel);
            AssertVisualBoundsInside(content, progressBar);
            AssertVisualBoundsInside(content, cancelButton);
            Assert.IsTrue(
                GetVisualBounds(content, progressBar).Top >= GetVisualBounds(content, subTextLabel).Bottom - 0.5,
                "The progress row must follow the rendered sub-label instead of overlapping it.");
        });
    }

    /// <summary>初期言語カードの長い実本文はカード内でscrollし、言語選択と継続操作は同じ位置へ残ることを確認します。</summary>
    [TestMethod]
    public void InitialSetupLanguageDialog_OverflowScrollsInsideCardAndKeepsActionsFixed()
    {
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            var dialog = new InitialSetupLanguageDialog();
            PresentationFixture fixture = CreateOverlayFixture(dialog, 720, 520,
                [ButtonWithAutomationId("InitialSetupLanguageContinue", DialogButtonRole.Primary, "continue")]);
            scope.ShowAndWaitForContentRendered(fixture.HostWindow);
            ScrollViewer body = FindVisualDescendants<ScrollViewer>(dialog).Single(viewer => viewer.Content is TextBlock);
            var text = (TextBlock)body.Content;
            text.Text = string.Join(" ", Enumerable.Repeat("Long language setup instructions for the selected application environment.", 100));
            fixture.HostWindow.UpdateLayout();
            Border card = FindVisualDescendants<Border>(dialog).Single(border =>
                StyleChainContains(border.Style, (Style)border.FindResource("App.Canonical.DialogSurfaceStyle")));
            ComboBox language = FindVisualDescendants<ComboBox>(dialog).Single();
            var action = (Button)dialog.FindName("buttonContinue");
            Rect languageBefore = GetVisualBounds(card, language);
            Rect actionBefore = GetVisualBounds(card, action);
            Assert.IsTrue(body.ScrollableHeight > 0d);
            Assert.AreEqual(card.ActualWidth - card.BorderThickness.Right, GetVisualBounds(card, body).Right, 0.25d);
            AssertVerticalThumbInset(body, body.ActualWidth);
            body.ScrollToEnd();
            TestUiDispatcherHost.ProcessQueuedPresentation();
            Assert.AreEqual(body.ScrollableHeight, body.VerticalOffset, 0.25d);
            Assert.AreEqual(languageBefore, GetVisualBounds(card, language));
            Assert.AreEqual(actionBefore, GetVisualBounds(card, action));
            Assert.IsTrue(GetVisualBounds(fixture.PresentationRoot, card).Right < fixture.PresentationRoot.ActualWidth,
                "所属枠をホスト端と区別できるfixtureで確認する。");
        });
    }

    private static double AssertVerticalThumbInset(ScrollViewer viewer, double innerRight)
    {
        var bar = (ScrollBar)viewer.Template.FindName("PART_VerticalScrollBar", viewer);
        Assert.AreEqual(Visibility.Visible, bar.Visibility);
        bar.ApplyTemplate();
        var track = (Track)bar.Template.FindName("PART_Track", bar);
        track.Thumb.ApplyTemplate();
        var chrome = (Border)track.Thumb.Template.FindName("ThumbChrome", track.Thumb);
        Rect chromeBounds = GetVisualBounds(viewer, chrome);
        Assert.AreEqual(2d, innerRight - chromeBounds.Right, 0.25d, "つまみは所属枠内縁から2 DIPに配置する。");
        return chromeBounds.Right;
    }

    /// <summary>同梱6言語それぞれへ切り替えた後に新しく開く表プロパティと進捗の取消ボタンが現在の言語資源を表示し、進捗の取消が従来どおり処理側へ届き CancelledByUser で閉じることを確認します。</summary>
    /// <remarks>実ダイアログの Binding と取消経路を観測します。英語以外では固定の英語名と異なることも確認し、表プロパティの取消・Esc・draft は既存ケースへ分担します。言語変更は共通資源のため、文化圏を必ず復元します。</remarks>
    [TestMethod]
    [DataRow("en-US")]
    [DataRow("fr-FR")]
    [DataRow("ja-JP")]
    [DataRow("ko-KR")]
    [DataRow("zh-CN")]
    [DataRow("zh-TW")]
    public void CancelButtons_NewDialogsUseCurrentLanguageAndKeepCancellation(string cultureName)
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            object? observedContent = null;
            Exception? observationFailure = null;
            bool cancellationObserved = false;
            using var clicked = new ManualResetEventSlim();
            CultureInfo? previousCulture = Resources.Culture;
            try
            {
                ResourceService.Current.ChangeCulture(cultureName);
                string expected = Resources.Cancel;
                if (cultureName != "en-US")
                {
                    Assert.AreNotEqual("Cancel", expected, "英語以外では固定の英語名と異なる辞書値を前提にします。");
                }

                var propertyDialog = new PlaylistPropertyDialog(UndeclaredDialogs.Create());
                Assert.AreEqual(expected, FindButton(propertyDialog, "PlaylistPropertyCancel").Content);

                var owner = new Window { Width = 240, Height = 80, ShowInTaskbar = false, Content = new Border() };
                windowTest.ShowAndWaitForContentRendered(owner);
                var coordinator = new UiDialogCoordinator(
                    new UiDialogOwnerResolver(),
                    window =>
                    {
                        windowTest.PrepareForOwnedPresentation(window);
                        window.ContentRendered += (_, _) => window.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                        {
                            try
                            {
                                Button cancel = FindButton(window, "ProgressDialogCancel");
                                observedContent = cancel.Content;
                                cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            }
                            catch (Exception failure) { observationFailure = failure; }
                            finally { clicked.Set(); }
                        }));
                        return UiDialogOwnerResolver.PushActiveModal(window);
                    },
                    (messageOwner, request) => throw new InvalidOperationException("実OSの確認ダイアログは使用しません。"));

                UiProgressResult result = coordinator.RunWithProgressAsync(
                    new UiProgressRequest("Progress", "Working", new ProgressDialogSettings(
                        showSubLabel: false,
                        showCancelButton: true,
                        showProgressBarIndeterminate: true), owner),
                    context =>
                    {
                        // 取消ボタンの Click は UI スレッドで配送されるため、処理側は待機側で取消要求を観測する。
                        if (!clicked.Wait(TimeSpan.FromSeconds(30))) { throw new TimeoutException("進捗ダイアログの取消操作が配送されませんでした。"); }
                        cancellationObserved = context.CheckCancellationPending();
                        context.ThrowIfCancellationPending();
                        return System.Threading.Tasks.Task.CompletedTask;
                    }).GetAwaiter().GetResult();

                if (observationFailure != null) { throw new AssertFailedException("進捗ダイアログの観測に失敗しました。", observationFailure); }
                Assert.AreEqual(expected, observedContent);
                Assert.IsTrue(cancellationObserved, "処理側が取消要求を観測します。");
                Assert.AreEqual(UiDialogStatus.CancelledByUser, result.Status);
            }
            finally
            {
                ResourceService.Current.ChangeCulture(previousCulture?.Name ?? "en-US");
                Resources.Culture = previousCulture;
            }
        });

        static Button FindButton(DependencyObject root, string automationId)
        {
            return EnumerateDescendants(root).OfType<Button>().Single(button => AutomationProperties.GetAutomationId(button) == automationId);
        }

        static IEnumerable<DependencyObject> EnumerateDescendants(DependencyObject parent)
        {
            foreach (DependencyObject child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
            {
                yield return child;
                foreach (DependencyObject descendant in EnumerateDescendants(child)) { yield return descendant; }
            }
        }
    }

    private static PresentationFixture CreateFixture(string dialogName)
    {
        return dialogName switch
        {
            "SettingsWindow" => CreateSettingsWindowFixture(),
            "ReleaseNotesWindow" => CreateNativeFixture(new ReleaseNotesWindow(UndeclaredDialogs.Create()), []),
            "UpdateAvailableDialog" => CreateUpdateAvailableFixture(),
            "ChartDeleteConfirmDialog" => CreateNativeFixture(
                new ChartDeleteConfirmDialog(new ChartDeleteConfirmationRequest(false, true, 2, [@"C:\Songs\Folder"], [@"C:\Install"])),
                [
                    ButtonWithAutomationId("ChartDeleteConfirm", DialogButtonRole.Primary, "chart-delete affirmative"),
                    ButtonWithAutomationId("ChartDeleteCancel", DialogButtonRole.Quiet, "chart-delete cancel"),
                ]),
            "PlayHistoryFolderDisplayPresetEditDialog" => CreatePlayHistoryPresetFixture(),
            "GitHubStarPromptDialog" => CreateNativeFixture(
                new GitHubStarPromptDialog(new FailingUpdateShellGateway(), UndeclaredDialogs.Create()),
                [
                    ButtonWithAutomationId("GitHubStarPromptStar", DialogButtonRole.Primary, "star prompt open repository"),
                    ButtonWithAutomationId("GitHubStarPromptLater", DialogButtonRole.Neutral, "star prompt later"),
                    ButtonWithAutomationId("GitHubStarPromptNever", DialogButtonRole.Neutral, "star prompt never show again"),
                ]),
            "Lr2PlayHistorySchemaUninstallDialog" => CreateNativeFixture(
                new Lr2PlayHistorySchemaUninstallDialog("score.db"),
                [
                    ButtonWithAutomationId("Lr2PlayHistorySchemaUninstall", DialogButtonRole.Danger, "schema uninstall destructive action"),
                    ButtonWithAutomationId("Lr2PlayHistorySchemaCancel", DialogButtonRole.Quiet, "schema uninstall cancel"),
                ]),
            "ProgressDialog" => CreateNativeFixture(
                new ProgressDialog(new ProgressDialogSettings(
                    showSubLabel: true,
                    showCancelButton: true,
                    showProgressBarIndeterminate: true)),
                [ButtonWithAutomationId("ProgressDialogCancel", DialogButtonRole.Quiet, "progress cancel")]),
            "ThemedMessageBox" => CreateNativeFixture(
                ThemedMessageBox.BuildDialogForPresentation(
                    owner: null,
                    messageBoxText: "Presentation contract message",
                    caption: "Presentation",
                    button: MessageBoxButton.OKCancel,
                    icon: MessageBoxImage.Information,
                    initialResult: MessageBoxResult.Cancel,
                    warningMessageBoxText: null,
                    setResult: _ => { }),
                [
                    ButtonWithAutomationId("ThemedMessageBoxOK", DialogButtonRole.Primary, "message box affirmative"),
                    ButtonWithAutomationId("ThemedMessageBoxCancel", DialogButtonRole.Quiet, "message box cancel"),
                ]),
            "InitialSetupLanguageDialog" => CreateOverlayFixture(
                new InitialSetupLanguageDialog(),
                720,
                520,
                [ButtonWithAutomationId("InitialSetupLanguageContinue", DialogButtonRole.Primary, "initial setup continue")]),
            "PlaylistImportDialog" => CreateNativeFixture(
                new PlaylistImportDialog(new PlaylistImportDialogViewModel(_ => new(PlaylistImportStartStatus.Busy)), UndeclaredDialogs.Create()),
                [
                    ButtonWithAutomationId("PlaylistImportClear", DialogButtonRole.Quiet, "playlist import clear selection"),
                    ButtonWithAutomationId("PlaylistImportOpenFile", DialogButtonRole.Quiet, "playlist import JSON picker"),
                    ButtonWithAutomationId("PlaylistImportAddUri", DialogButtonRole.Neutral, "playlist import add URI"),
                    ButtonWithAutomationId("PlaylistImportStart", DialogButtonRole.Primary, "playlist import start"),
                    ButtonWithAutomationId("PlaylistImportCancel", DialogButtonRole.Quiet, "playlist import cancel"),
                ]),
            "PlaylistPropertyDialog" => CreateNativeFixture(
                new PlaylistPropertyDialog(UndeclaredDialogs.Create()),
                [
                    ButtonWithAutomationId("PlaylistPropertyAccept", DialogButtonRole.Primary, "playlist property affirmative"),
                    ButtonWithAutomationId("PlaylistPropertyCancel", DialogButtonRole.Quiet, "playlist property cancel"),
                ]),
            "PlaylistSummaryBulkEditDialog" => CreateNativeFixture(
                new PlaylistSummaryBulkEditDialog(UndeclaredDialogs.Create()),
                [
                    ButtonWithAutomationId("PlaylistSummaryClose", DialogButtonRole.Quiet, "playlist summary close"),
                    ButtonWithAutomationId("PlaylistSummaryApplyCustomFolderOutput", DialogButtonRole.Neutral, "playlist summary custom folder apply"),
                    ButtonWithAutomationId("PlaylistSummaryApplyOutputBase", DialogButtonRole.Neutral, "playlist summary output base apply"),
                    ButtonWithAutomationId("PlaylistSummaryApplyExternalPropertyInitialization", DialogButtonRole.Neutral, "playlist summary external property apply"),
                    ButtonWithAutomationId("PlaylistSummaryApplyRootFolder", DialogButtonRole.Neutral, "playlist summary root folder apply"),
                    ButtonWithAutomationId("PlaylistSummaryApplyExternalSync", DialogButtonRole.Neutral, "playlist summary external sync apply"),
                    ButtonWithAutomationId("PlaylistSummaryApplyBmtOutput", DialogButtonRole.Neutral, "playlist summary BMT apply"),
                ]),
            _ => throw new ArgumentOutOfRangeException(nameof(dialogName), dialogName, "Unknown dialog fixture."),
        };
    }

    private static PresentationFixture CreateNativeFixture(
        Window window,
        IReadOnlyList<ButtonExpectation> buttonExpectations,
        bool allowsSettingsControlAliases = false,
        Action? cleanup = null)
    {
        FrameworkElement presentationRoot = window.Content as FrameworkElement
            ?? throw new InvalidOperationException("Native dialog content must be a FrameworkElement.");
        return new PresentationFixture(
            window,
            presentationRoot,
            allowsSettingsControlAliases,
            requiresOverlayRole: false,
            buttonExpectations: buttonExpectations,
            cleanup: cleanup ?? (() => { }));
    }

    private static PresentationFixture CreateOverlayFixture(
        FrameworkElement presentationRoot,
        double width,
        double height,
        IReadOnlyList<ButtonExpectation> buttonExpectations)
    {
        var host = new Window
        {
            Width = width,
            Height = height,
            ShowInTaskbar = false,
            Content = presentationRoot,
        };
        return new PresentationFixture(
            host,
            presentationRoot,
            allowsSettingsControlAliases: false,
            requiresOverlayRole: true,
            buttonExpectations: buttonExpectations,
            cleanup: () => { });
    }

    private static PresentationFixture CreateSettingsWindowFixture()
    {
        MainWindowViewModel owner = MainWindowViewModelTestFactory.Create();
        var window = new SettingsWindow(UndeclaredDialogs.Create()) { DataContext = owner.SettingDialog };
        return CreateNativeFixture(
            window,
            [
                ButtonWithAutomationId("SettingsStartEnvironment", DialogButtonRole.Primary, "settings start confirmed environment"),
                ButtonWithAutomationId("SettingsClose", DialogButtonRole.Quiet, "settings close"),
                ButtonWithAutomationId("SettingsSaveRetry", DialogButtonRole.Neutral, "settings retry deferred save"),
                ButtonWithAutomationId("SettingsConfirmenvironment", DialogButtonRole.Primary, "settings confirm environment"),
                ButtonWithAutomationId("SettingsCancelenvironment", DialogButtonRole.Quiet, "settings discard environment candidate"),
                ButtonWithAutomationId("SettingsAddBmsSearchRoot", DialogButtonRole.Neutral, "settings add BMS root"),
                ButtonWithAutomationId("SettingsRemoveBmsSearchRoot", DialogButtonRole.Quiet, "settings remove BMS root"),
                ButtonWithAutomationId("SettingsConfirmbms", DialogButtonRole.Primary, "settings confirm BMS roots"),
                ButtonWithAutomationId("SettingsCancelbms", DialogButtonRole.Quiet, "settings discard BMS root candidates"),
            ],
            allowsSettingsControlAliases: true,
            cleanup: owner.SettingDialog.Dispose);
    }

    private static PresentationFixture CreateUpdateAvailableFixture(
        UpdateCheckResult? result = null,
        IExternalShellGateway? shell = null,
        IUiDialogService? dialogs = null)
    {
        var dialog = new UpdateAvailableDialog(
            result ?? UpdateCheckResult.NoUpdate("1.0.0.0"),
            shell ?? ExternalShellGatewayPolicy.Current,
            dialogs ?? UndeclaredDialogs.Create());
        return CreateNativeFixture(
            dialog,
            [
                ButtonWithAutomationId("UpdateApply", DialogButtonRole.Primary, "update affirmative"),
                ButtonWithAutomationId("UpdateOpenReleasePage", DialogButtonRole.Quiet, "release page secondary action"),
                ButtonWithAutomationId("UpdateClose", DialogButtonRole.Quiet, "update close"),
            ]);
    }

    private static PresentationFixture CreatePlayHistoryPresetFixture()
    {
        MainWindowViewModel owner = MainWindowViewModelTestFactory.Create();
        PlayHistoryFolderDisplayPresetEditSession session = owner.SettingDialog
            .CreatePlayHistoryFolderDisplayPresetEditSession(null);
        var dialog = new PlayHistoryFolderDisplayPresetEditDialog(owner.SettingDialog, session, UndeclaredDialogs.Create());
        return CreateNativeFixture(
            dialog,
            [
                ButtonWithAutomationId("PlayHistoryPresetSave", DialogButtonRole.Primary, "play-history preset affirmative"),
                ButtonWithAutomationId("PlayHistoryPresetCancel", DialogButtonRole.Quiet, "play-history preset cancel"),
            ],
            cleanup: owner.SettingDialog.Dispose);
    }

    private static SentinelHost CreateSentinelHost(PresentationFixture fixture)
    {
        var sentinelStyle = new Style(typeof(Button));
        sentinelStyle.Setters.Add(new Setter(FrameworkElement.TagProperty, "outer-sentinel"));
        var outerRoot = new Grid();
        outerRoot.Resources.Add(typeof(Button), sentinelStyle);
        var sentinelButton = new Button { Content = "sentinel" };

        fixture.HostWindow.Content = null;
        outerRoot.Children.Add(fixture.PresentationRoot);
        outerRoot.Children.Add(sentinelButton);
        fixture.HostWindow.Content = outerRoot;
        return new SentinelHost(fixture.HostWindow, sentinelButton, sentinelStyle);
    }

    private static void AssertSentinelStyle(Button sentinelButton, Style sentinelStyle)
    {
        Assert.AreSame(sentinelStyle, sentinelButton.Style, "The outer sentinel style must remain local.");
        Assert.AreEqual("outer-sentinel", sentinelButton.Tag, "The outer sentinel must retain its style semantics.");
    }

    private static void AssertCanonicalPresentation(PresentationFixture fixture)
    {
        FrameworkElement presentationRoot = fixture.PresentationRoot;
        presentationRoot.ApplyTemplate();
        presentationRoot.UpdateLayout();

        IEnumerable<Border> contentBorderCandidates = presentationRoot is Border contentRoot
            ? new[] { contentRoot }.Concat(FindVisualDescendants<Border>(presentationRoot))
            : FindVisualDescendants<Border>(presentationRoot);
        if (fixture.RequiresOverlayRole)
        {
            Border[] contentBorders = contentBorderCandidates
                .Where(border =>
                {
                    var contentStyle = border.TryFindResource("App.Canonical.DialogSurfaceStyle") as Style;
                    return contentStyle != null && StyleChainContains(border.Style, contentStyle);
                })
                .ToArray();
            Assert.IsTrue(contentBorders.Length > 0, "The overlay dialog must apply the canonical card surface.");
        }

        Button[] buttons = FindVisualDescendants<Button>(presentationRoot)
            .Where(item => item.TemplatedParent == null)
            .ToArray();
        ButtonExpectation[] expectations = fixture.ButtonExpectations.ToArray();
        string[] expectedAutomationIds = expectations
            .Select(expectation => expectation.AutomationId)
            .ToArray();
        Assert.IsFalse(
            expectedAutomationIds.Any(string.IsNullOrWhiteSpace),
            "Every dialog button expectation must declare a nonempty semantic identifier.");
        Assert.AreEqual(
            expectedAutomationIds.Length,
            expectedAutomationIds.Distinct(StringComparer.Ordinal).Count(),
            "Fixture metadata must assign a unique semantic identifier to every expected dialog button.");
        Assert.AreEqual(
            expectations.Length,
            buttons.Length,
            $"Fixture metadata must identify every production dialog button (expected={expectations.Length}, actual={buttons.Length}).");

        string[] actualAutomationIds = buttons
            .Select(button => AutomationProperties.GetAutomationId(button))
            .ToArray();
        Assert.IsFalse(
            actualAutomationIds.Any(string.IsNullOrWhiteSpace),
            "Every production dialog button must expose a nonempty stable semantic identifier.");
        Assert.AreEqual(
            actualAutomationIds.Length,
            actualAutomationIds.Distinct(StringComparer.Ordinal).Count(),
            "Production dialog buttons must expose unique semantic identifiers.");

        foreach (ButtonExpectation expectation in expectations)
        {
            Button[] matches = buttons
                .Where(button => string.Equals(
                    AutomationProperties.GetAutomationId(button),
                    expectation.AutomationId,
                    StringComparison.Ordinal))
                .ToArray();
            Assert.AreEqual(
                1,
                matches.Length,
                $"Fixture metadata '{expectation.Description}' must identify exactly one production dialog button with AutomationId '{expectation.AutomationId}'.");
        }

        foreach (Button button in buttons)
        {
            ButtonExpectation[] matches = expectations
                .Where(expectation => string.Equals(
                    AutomationProperties.GetAutomationId(button),
                    expectation.AutomationId,
                    StringComparison.Ordinal))
                .ToArray();
            Assert.AreEqual(
                1,
                matches.Length,
                $"Production dialog button with AutomationId '{AutomationProperties.GetAutomationId(button)}' must have exactly one authority-owned semantic expectation.");
            AssertCanonicalButtonRole(fixture, button, matches[0]);
        }

        AssertCanonicalControlRole<TextBox>(presentationRoot, "TextBox", "App.Canonical.TextBoxStyle");
        AssertCanonicalControlRole<ComboBox>(presentationRoot, "ComboBox", "App.Canonical.ComboBoxStyle");
        AssertCanonicalControlRole<CheckBox>(presentationRoot, "CheckBox", "App.Canonical.CheckBoxStyle");
        AssertCanonicalRadioButtonRoles(fixture);
        AssertCanonicalListBoxRoles(presentationRoot);
        AssertCanonicalControlRole<GroupBox>(presentationRoot, "GroupBox", "App.Canonical.GroupBoxStyle");
        AssertCanonicalControlRole<Label>(presentationRoot, "Label", "App.Canonical.LabelStyle");

        if (fixture.HostWindow is PlaylistSummaryBulkEditDialog)
        {
            AssertCanonicalDialogScrollViewer(presentationRoot);
        }

        if (fixture.RequiresOverlayRole)
        {
            AssertCanonicalOverlaySurface(presentationRoot);
        }
    }

    private static void AssertNativeSemanticContentReachable(
        PresentationFixture fixture,
        string dialogName)
    {
        FrameworkElement root = fixture.PresentationRoot;
        IEnumerable<FlowDocumentScrollViewer> documents = root is FlowDocumentScrollViewer rootDocument
            ? [rootDocument]
            : FindVisualDescendants<FlowDocumentScrollViewer>(root);
        FrameworkElement[] semanticElements = dialogName switch
        {
            "ReleaseNotesWindow" => documents
                .Cast<FrameworkElement>()
                .ToArray(),
            "Lr2PlayHistorySchemaUninstallDialog" or "GitHubStarPromptDialog" => FindVisualDescendants<FrameworkElement>(root)
                .Where(element => element.Visibility == Visibility.Visible
                    && element.ActualWidth > 0
                    && element.ActualHeight > 0
                    && element.TemplatedParent == null
                    && element is TextBlock or TextBox or GroupBox or RadioButton or Button or ScrollViewer)
                .ToArray(),
            _ => throw new ArgumentOutOfRangeException(nameof(dialogName), dialogName, "Unknown reachability fixture."),
        };
        Assert.IsTrue(
            semanticElements.Length > 0,
            $"{dialogName} must expose rendered semantic content for the containment contract.");

        foreach (FrameworkElement semanticElement in semanticElements)
        {
            AssertVisualBoundsInside(root, semanticElement);
        }

        if (dialogName == "Lr2PlayHistorySchemaUninstallDialog")
        {
            Button[] buttons = FindVisualDescendants<Button>(root)
                .Where(button => button.TemplatedParent == null)
                .ToArray();
            Assert.AreEqual(2, buttons.Length, "LR2 uninstall must render both terminal actions.");
            foreach (Button button in buttons)
            {
                AssertVisualBoundsInside(root, button);
            }
        }

        if (dialogName == "ReleaseNotesWindow")
        {
            FlowDocumentScrollViewer[] releaseNotesViewers = documents
                .Where(viewer => viewer.Visibility == Visibility.Visible)
                .ToArray();
            Assert.AreEqual(1, releaseNotesViewers.Length, "Release Notes must expose one bounded document viewport.");
            Assert.AreEqual(
                ScrollBarVisibility.Auto,
                releaseNotesViewers[0].VerticalScrollBarVisibility,
                "Release Notes must keep a reachable vertical viewport for localized document content.");
        }

    }

    private static void AssertCanonicalOverlaySurface(FrameworkElement presentationRoot)
    {
        const string overlayStyleKey = "App.Canonical.DialogOverlayStyle";
        Rectangle[] overlaySurfaces = FindVisualDescendants<Rectangle>(presentationRoot)
            .Where(item => item.TemplatedParent == null)
            .ToArray();
        Assert.IsTrue(
            overlaySurfaces.Length > 0,
            "An overlay dialog fixture must contain at least one untemplated Rectangle surface.");
        Style overlayStyle = RequireStyle(overlaySurfaces[0], overlayStyleKey);

        Rectangle[] canonicalOverlays = overlaySurfaces
            .Where(overlay => overlay.Style != null && StyleChainContains(overlay.Style, overlayStyle))
            .ToArray();
        Assert.IsTrue(
            canonicalOverlays.Length > 0,
            "An overlay dialog fixture must contain at least one descendant with the same-host canonical overlay role.");

        foreach (Rectangle overlay in canonicalOverlays)
        {
            Assert.AreSame(
                overlayStyle,
                RequireStyle(overlay, overlayStyleKey),
                "The overlay surface must resolve the canonical role from its presentation host.");
        }
    }

    private static void AssertApplicationResourcesDoNotImplicitlyAdoptCanonicalStyle(
        PresentationFixture fixture,
        TestWindowPresentationScope windowTest)
    {
        var probeButton = new Button { Content = "unadopted application probe" };
        var probeWindow = new Window
        {
            Width = 240,
            Height = 80,
            ShowInTaskbar = false,
            Content = probeButton,
        };
        Style canonicalButtonStyle = RequireStyleFromPresentationHost(
            fixture.PresentationRoot,
            "App.Canonical.ButtonStyle");
        try
        {
            // This window has no local resource dictionary or sentinel. It proves that the
            // application resource boundary does not implicitly adopt the dialog control system.
            windowTest.ShowAndWaitForContentRendered(probeWindow);
            probeWindow.UpdateLayout();
            probeButton.ApplyTemplate();

            Assert.IsFalse(
                StyleChainContains(probeButton.Style, canonicalButtonStyle),
                "An unadopted application control must not inherit the canonical Button role implicitly.");
            Assert.IsNotNull(probeButton.Template, "The unadopted probe Button must still materialize a runtime template.");

            ControlTemplate? canonicalTemplate = GetEffectiveStyleValue<ControlTemplate>(
                canonicalButtonStyle,
                Control.TemplateProperty);
            ControlTemplate? actualTemplate = GetEffectiveStyleValue<ControlTemplate>(
                probeButton.Style,
                Control.TemplateProperty);
            Assert.IsNotNull(canonicalTemplate, "The canonical Button role must define an effective template.");
            Assert.AreNotSame(
                canonicalTemplate,
                actualTemplate,
                "An unadopted application control must not implicitly use the canonical Button template.");
        }
        finally
        {
            if (probeWindow.IsVisible)
            {
                probeWindow.Close();
            }
        }
    }

    private static void AssertCanonicalButtonRole(
        PresentationFixture fixture,
        Button button,
        ButtonExpectation expectation)
    {
        Assert.IsNotNull(button.Style, "Every dialog Button must have an explicit canonical action role.");
        DialogButtonRole actualRole = ResolveMostSpecificButtonRole(button);
        Assert.AreEqual(
            expectation.Role,
            actualRole,
            $"Dialog Button '{expectation.Description}' must resolve to its exact authority-owned role family (AutomationId='{expectation.AutomationId}').");
        string roleKey = GetDialogRoleStyleKey(expectation.Role);
        string baseRoleKey = GetCanonicalBaseRoleStyleKey(expectation.Role);
        Style roleStyle = RequireStyle(button, roleKey);
        Style baseRoleStyle = RequireStyle(button, baseRoleKey);
        bool directRole = StyleChainContains(button.Style, roleStyle);
        bool settingsAliasRole = fixture.AllowsSettingsControlAliases
            && StyleChainContains(button.Style, baseRoleStyle);
        Assert.IsTrue(
            directRole || settingsAliasRole,
            $"Dialog Button '{expectation.Description}' must resolve to its authority-owned '{roleKey}' role (name='{button.Name}', target='{button.Style?.TargetType}', basedOn='{button.Style?.BasedOn?.TargetType}').");

        ControlTemplate? expectedTemplate = GetEffectiveStyleValue<ControlTemplate>(
            directRole ? roleStyle : baseRoleStyle,
            Control.TemplateProperty);
        ControlTemplate? actualTemplate = GetEffectiveStyleValue<ControlTemplate>(button.Style, Control.TemplateProperty);
        Assert.IsNotNull(expectedTemplate, "Canonical Button action roles must define an effective template.");
        Assert.AreSame(expectedTemplate, actualTemplate, "The Button must use the canonical effective template.");
    }

    private static DialogButtonRole ResolveMostSpecificButtonRole(Button button)
    {
        if (StyleChainContains(button.Style, RequireStyle(button, "App.Canonical.DangerButtonStyle")))
        {
            return DialogButtonRole.Danger;
        }

        if (StyleChainContains(button.Style, RequireStyle(button, "App.Canonical.PrimaryButtonStyle")))
        {
            return DialogButtonRole.Primary;
        }

        if (StyleChainContains(button.Style, RequireStyle(button, "App.Canonical.QuietButtonStyle")))
        {
            return DialogButtonRole.Quiet;
        }

        if (StyleChainContains(button.Style, RequireStyle(button, "App.Canonical.ButtonStyle")))
        {
            return DialogButtonRole.Neutral;
        }

        Assert.Fail(
            $"Dialog Button with AutomationId '{AutomationProperties.GetAutomationId(button)}' does not resolve to a canonical semantic role family.");
        return DialogButtonRole.Neutral;
    }

    private static void AssertCanonicalControlRole<T>(
        FrameworkElement presentationRoot,
        string controlName,
        string canonicalStyleKey)
        where T : Control
    {
        foreach (T control in FindVisualDescendants<T>(presentationRoot).Where(item => item.TemplatedParent == null))
        {
            Style resolvedStyle = RequireStyle(control, canonicalStyleKey);
            AssertCanonicalControlRole(control, controlName, canonicalStyleKey, resolvedStyle);
        }
    }

    private static void AssertCanonicalRadioButtonRoles(PresentationFixture fixture)
    {
        foreach (RadioButton radio in FindVisualDescendants<RadioButton>(fixture.PresentationRoot).Where(radio => radio.TemplatedParent == null))
        {
            // 実際に採用されたStyleから期待を決めず、選択対象のBindingで環境カードの役割を特定する。
            string? selectedPath = radio.GetBindingExpression(ToggleButton.IsCheckedProperty)?.ParentBinding.Path?.Path;
            bool environmentCard = fixture.HostWindow is SettingsWindow
                && selectedPath is nameof(SettingsDialogViewModel.IsStandaloneOperationMode) or nameof(SettingsDialogViewModel.OperationModeLR2DB);
            string roleKey = environmentCard ? "SettingsEnvironmentRadioStyle" : "App.Canonical.RadioButtonStyle";
            Style roleStyle = RequireStyle(radio, roleKey);
            if (environmentCard)
            {
                Assert.IsTrue(StyleChainContains(roleStyle, RequireStyle(radio, "App.Canonical.RadioButtonStyle")),
                    "環境カードの役割も共通RadioButtonのスタイル系列に接続します。");
            }
            AssertCanonicalControlRole(radio, environmentCard ? "環境カードRadioButton" : "RadioButton", roleKey, roleStyle);
        }
    }

    private static void AssertCanonicalListBoxRoles(FrameworkElement presentationRoot)
    {
        const string listBoxStyleKey = "App.Canonical.ListBoxStyle";
        ListBox[] listBoxes = FindVisualDescendants<ListBox>(presentationRoot)
            .Where(item => item.TemplatedParent == null)
            .ToArray();
        foreach (ListBox listBox in listBoxes)
        {
            Style resolvedStyle = RequireStyle(listBox, listBoxStyleKey);
            AssertCanonicalControlRole(listBox, "ListBox", listBoxStyleKey, resolvedStyle);
        }

        // 画面の切替は ListBox ではなく標準の TabControl / TabItem の共通スタイルへ接続する。
        foreach (TabControl tabs in FindVisualDescendants<TabControl>(presentationRoot).Where(item => item.TemplatedParent == null))
        {
            // 取込は上部タブ、プロパティは本文のスクロール付きの上部タブ、設定は縦タブの共通スタイルを使う。
            bool vertical = tabs is SettingsTabControl;
            string tabStyleKey = vertical
                ? "SettingsTabControlStyle"
                : tabs is BeMusicSeeker.Views.ScrollingTabControl
                    ? "App.Canonical.TopTabScrollControlStyle"
                    : "App.Canonical.TopTabControlStyle";
            string itemStyleKey = vertical ? "SettingsTabItemStyle" : "App.Canonical.TopTabItemStyle";
            AssertCanonicalControlRole(tabs, "tab TabControl", tabStyleKey, RequireStyle(tabs, tabStyleKey));
            foreach (TabItem item in tabs.Items.OfType<TabItem>())
            {
                AssertCanonicalControlRole(item, "tab TabItem", itemStyleKey, RequireStyle(item, itemStyleKey));
            }
        }

        if (presentationRoot.FindName("propertyNavigation") is FrameworkElement)
        {
            AssertPropertyNavigationRole(presentationRoot);
        }
    }

    private static void AssertCanonicalDialogScrollViewer(FrameworkElement presentationRoot)
    {
        ScrollViewer viewer = FindVisualDescendants<ScrollViewer>(presentationRoot)
            .SingleOrDefault(candidate => candidate.Visibility == Visibility.Visible && candidate.ScrollableHeight > 0d)
            ?? throw new AssertFailedException("The canonical dialog must expose a visible overflowing ScrollViewer.");
        viewer.ApplyTemplate();
        viewer.UpdateLayout();
        ScrollBar verticalScrollBar = viewer.Template.FindName("PART_VerticalScrollBar", viewer) as ScrollBar
            ?? throw new AssertFailedException("The canonical dialog ScrollViewer must materialize a vertical scrollbar.");
        Assert.AreEqual(Visibility.Visible, verticalScrollBar.Visibility);
        Assert.IsTrue(verticalScrollBar.ActualWidth > 0d && verticalScrollBar.ActualHeight > 0d);
        Assert.AreEqual(Orientation.Vertical, verticalScrollBar.Orientation);
        verticalScrollBar.ApplyTemplate();
        Track track = verticalScrollBar.Template.FindName("PART_Track", verticalScrollBar) as Track
            ?? throw new AssertFailedException("The canonical dialog scrollbar must materialize PART_Track.");
        Assert.AreEqual(Orientation.Vertical, track.Orientation);
        FrameworkElement pageUp = FindScrollCommandAffordance(
            track,
            ScrollBar.PageUpCommand,
            "The canonical dialog scrollbar page-up");
        FrameworkElement pageDown = FindScrollCommandAffordance(
            track,
            ScrollBar.PageDownCommand,
            "The canonical dialog scrollbar page-down");
        Assert.AreEqual(viewer.ViewportHeight, verticalScrollBar.ViewportSize, 0.01d);
        Assert.AreEqual(viewer.ScrollableHeight, verticalScrollBar.Maximum, 0.01d);

        IScrollProvider scrollProvider = new ScrollViewerAutomationPeer(viewer).GetPattern(PatternInterface.Scroll) as IScrollProvider
            ?? throw new AssertFailedException("The canonical dialog ScrollViewer must expose Scroll automation.");
        Assert.IsTrue(scrollProvider.VerticallyScrollable);
        double initialOffset = viewer.VerticalOffset;
        scrollProvider.Scroll(ScrollAmount.NoAmount, ScrollAmount.SmallIncrement);
        TestUiDispatcherHost.ProcessQueuedPresentation();
        viewer.UpdateLayout();
        Assert.IsTrue(viewer.VerticalOffset > initialOffset, "The canonical dialog scrollbar must perform an actual offset transition.");
        Assert.AreEqual(viewer.VerticalOffset, verticalScrollBar.Value, 0.01d);

        double lineUpOffset = SetScrollOffsetToInterior(viewer);
        ScrollBar.LineUpCommand.Execute(null, verticalScrollBar);
        TestUiDispatcherHost.ProcessQueuedPresentation();
        viewer.UpdateLayout();
        Assert.IsTrue(
            viewer.VerticalOffset < lineUpOffset,
            "The canonical dialog line-up command must decrease the viewer offset.");

        double lineDownOffset = SetScrollOffsetToInterior(viewer);
        ScrollBar.LineDownCommand.Execute(null, verticalScrollBar);
        TestUiDispatcherHost.ProcessQueuedPresentation();
        viewer.UpdateLayout();
        Assert.IsTrue(
            viewer.VerticalOffset > lineDownOffset,
            "The canonical dialog line-down command must increase the viewer offset.");

        double pageUpOffset = SetScrollOffsetToInterior(viewer);
        InvokeScrollButton(pageUp, "The canonical dialog scrollbar page-up");
        TestUiDispatcherHost.ProcessQueuedPresentation();
        viewer.UpdateLayout();
        Assert.IsTrue(
            viewer.VerticalOffset < pageUpOffset,
            "The canonical dialog page-up command must decrease the viewer offset.");

        double pageDownOffset = SetScrollOffsetToInterior(viewer);
        InvokeScrollButton(pageDown, "The canonical dialog scrollbar page-down");
        TestUiDispatcherHost.ProcessQueuedPresentation();
        viewer.UpdateLayout();
        Assert.IsTrue(
            viewer.VerticalOffset > pageDownOffset,
            "The canonical dialog page-down command must increase the viewer offset.");
        Assert.AreEqual(viewer.VerticalOffset, verticalScrollBar.Value, 0.01d);
    }

    private static FrameworkElement FindScrollCommandAffordance(
        DependencyObject root,
        RoutedCommand command,
        string description)
    {
        FrameworkElement[] candidates = FindVisualDescendants<FrameworkElement>(root)
            .Where(element => element is ICommandSource source && ReferenceEquals(source.Command, command))
            .ToArray();
        Assert.AreEqual(
            1,
            candidates.Length,
            description + " must expose exactly one materialized command affordance.");
        FrameworkElement affordance = candidates[0];
        AutomationPeer peer = UIElementAutomationPeer.CreatePeerForElement(affordance)
            ?? throw new AssertFailedException(description + " command affordance must expose an Automation peer.");
        Assert.IsNotNull(
            peer.GetPattern(PatternInterface.Invoke),
            description + " command affordance must expose Invoke automation.");
        return affordance;
    }

    private static double SetScrollOffsetToInterior(ScrollViewer viewer)
    {
        double maximum = viewer.ScrollableHeight;
        Assert.IsTrue(maximum > 0d, "The canonical dialog scrollbar must expose a positive scroll extent.");
        viewer.ScrollToVerticalOffset(maximum / 2d);
        TestUiDispatcherHost.ProcessQueuedPresentation();
        viewer.UpdateLayout();
        Assert.IsTrue(
            viewer.VerticalOffset > 0d && viewer.VerticalOffset < maximum,
            "The canonical dialog scrollbar affordances must start from a non-boundary offset.");
        return viewer.VerticalOffset;
    }

    private static void InvokeScrollButton(FrameworkElement button, string description)
    {
        Assert.IsTrue(button.IsEnabled, description + " command affordance must be enabled at the interior offset.");
        AutomationPeer peer = UIElementAutomationPeer.CreatePeerForElement(button)
            ?? throw new AssertFailedException(description + " button must expose an Automation peer.");
        IInvokeProvider invokeProvider = peer.GetPattern(PatternInterface.Invoke) as IInvokeProvider
            ?? throw new AssertFailedException(description + " button must expose Invoke automation.");
        invokeProvider.Invoke();
    }

    private static void AssertPropertyNavigationRole(FrameworkElement presentationRoot)
    {
        var navigation = presentationRoot.FindName("propertyNavigation") as FrameworkElement;
        if (navigation == null)
        {
            return;
        }

        FrameworkElement contentHost = navigation;
        PropertyNavigationObservation navigationState = ObservePropertyNavigation(navigation, contentHost);
        AssertSelectedPropertyCategory(navigationState, PropertyNavigationCategory.General);
        Assert.AreSame(
            navigationState.ItemsByCategory[PropertyNavigationCategory.General],
            navigationState.InitiallySelectedItem,
            "The property dialog must capture its initial General provider before category navigation.");
        Assert.AreEqual(PropertyNavigationCategory.General, IdentifyVisiblePropertyCategory(contentHost));
        navigationState.ItemsByCategory[PropertyNavigationCategory.Folder].Provider.Select();
        TestUiDispatcherHost.ProcessQueuedPresentation();
        AssertSelectedPropertyCategory(navigationState, PropertyNavigationCategory.Folder);
        Assert.AreEqual(PropertyNavigationCategory.Folder, IdentifyVisiblePropertyCategory(contentHost));
        navigationState.ItemsByCategory[PropertyNavigationCategory.General].Provider.Select();
        TestUiDispatcherHost.ProcessQueuedPresentation();
        AssertSelectedPropertyCategory(navigationState, PropertyNavigationCategory.General);
    }

    private static PropertyNavigationObservation ObservePropertyNavigation(
        FrameworkElement navigation,
        FrameworkElement contentHost)
    {
        AutomationPeer navigationPeer = UIElementAutomationPeer.CreatePeerForElement(navigation)
            ?? throw new AssertFailedException("Playlist property navigation must expose a public Automation peer.");
        ISelectionProvider selectionProvider = navigationPeer.GetPattern(PatternInterface.Selection) as ISelectionProvider
            ?? throw new AssertFailedException("Playlist property navigation must expose Selection automation.");
        Assert.IsFalse(selectionProvider.CanSelectMultiple);
        AutomationPeer[] navigationItems = navigationPeer.GetChildren()?.ToArray()
            ?? throw new AssertFailedException("Playlist property navigation items must be exposed to Automation.");
        Assert.AreEqual(3, navigationItems.Length, "Playlist property navigation must expose three category peers.");
        PropertyNavigationItem[] selectionItems = navigationItems
            .Select(CreatePropertyNavigationItem)
            .ToArray();
        Assert.IsTrue(selectionItems.All(item => !string.IsNullOrWhiteSpace(item.Peer.GetName())));
        Assert.AreEqual(1, selectionItems.Count(item => item.Provider.IsSelected));
        Assert.AreEqual(1, selectionProvider.GetSelection().Length);

        PropertyNavigationItem initiallySelectedItem = selectionItems.Single(item => item.Provider.IsSelected);
        PropertyNavigationCategory initialCategory = IdentifyVisiblePropertyCategory(contentHost);

        var itemsByCategory = new Dictionary<PropertyNavigationCategory, PropertyNavigationItem>();
        Assert.IsTrue(
            itemsByCategory.TryAdd(initialCategory, initiallySelectedItem),
            "The initially selected property provider must map to one observable content role.");
        foreach (PropertyNavigationItem item in selectionItems)
        {
            if (ReferenceEquals(item, initiallySelectedItem))
            {
                continue;
            }

            PropertyNavigationCategory category;
            if (!item.Peer.IsEnabled())
            {
                AssertAuthorityDefinedCustomFolderAvailability(navigation, item.Peer);
                PropertyNavigationItem selectedBeforeAttempt = selectionItems.Single(candidate => candidate.Provider.IsSelected);
                bool rejected = false;
                try
                {
                    item.Provider.Select();
                }
                catch (ElementNotEnabledException)
                {
                    rejected = true;
                }
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsTrue(
                    rejected || !item.Provider.IsSelected,
                    "A disabled property navigation provider must reject Automation selection.");
                Assert.IsTrue(
                    selectedBeforeAttempt.Provider.IsSelected,
                    "A rejected disabled property navigation selection must leave the current category selected.");
                category = PropertyNavigationCategory.CustomFolder;
            }
            else
            {
                item.Provider.Select();
                TestUiDispatcherHost.ProcessQueuedPresentation();
                category = IdentifyVisiblePropertyCategory(contentHost);
            }

            Assert.IsTrue(
                itemsByCategory.TryAdd(category, item),
                $"Multiple navigation items expose the {category} property content.");
        }

        Assert.AreEqual(3, itemsByCategory.Count, "Property navigation categories must map to unique observable content roles.");
        Assert.AreEqual(
            PropertyNavigationCategory.General,
            initialCategory,
            "The SelectionItem provider captured before any mutation must map to the General content role.");
        Assert.AreSame(
            initiallySelectedItem,
            itemsByCategory[PropertyNavigationCategory.General],
            "The captured initial SelectionItem must be the provider mapped to General.");
        initiallySelectedItem.Provider.Select();
        TestUiDispatcherHost.ProcessQueuedPresentation();
        return new PropertyNavigationObservation(selectionProvider, itemsByCategory, initiallySelectedItem);
    }

    private static PropertyNavigationItem CreatePropertyNavigationItem(AutomationPeer peer)
        => new(
            peer,
            peer.GetPattern(PatternInterface.SelectionItem) as ISelectionItemProvider
                ?? throw new AssertFailedException("A property navigation item lacks SelectionItem automation."));

    private static void AssertSelectedPropertyCategory(
        PropertyNavigationObservation navigation,
        PropertyNavigationCategory expectedCategory,
        string? message = null)
    {
        string assertionMessage = message ?? $"Property navigation category {expectedCategory} must be selected.";
        Assert.AreEqual(1, navigation.SelectionProvider.GetSelection().Length, assertionMessage);
        Assert.AreEqual(1, navigation.ItemsByCategory.Values.Count(item => item.Provider.IsSelected), assertionMessage);
        Assert.IsTrue(navigation.ItemsByCategory[expectedCategory].Provider.IsSelected, assertionMessage);
    }

    private static PropertyNavigationCategory IdentifyVisiblePropertyCategory(FrameworkElement contentHost)
    {
        var visibleCategories = new List<PropertyNavigationCategory>();
        if (HasVisibleBinding(contentHost, nameof(PlaylistPropertyDialogViewModel.name)))
        {
            visibleCategories.Add(PropertyNavigationCategory.General);
        }

        if (HasVisibleBinding(contentHost, nameof(PlaylistPropertyDialogViewModel.folder_sort_key))
            || HasVisibleBinding(contentHost, nameof(PlaylistPropertyDialogViewModel.folder_order)))
        {
            visibleCategories.Add(PropertyNavigationCategory.Folder);
        }

        if (HasVisibleBinding(contentHost, nameof(PlaylistPropertyDialogViewModel.output_dir)))
        {
            visibleCategories.Add(PropertyNavigationCategory.CustomFolder);
        }

        Assert.AreEqual(
            1,
            visibleCategories.Count,
            "Exactly one authority-backed Property category content role must be visible.");
        return visibleCategories[0];
    }

    private static bool HasVisibleBinding(DependencyObject root, string path)
    {
        return FindVisualDescendants<FrameworkElement>(root)
            .Any(element => element.IsVisible
                && element.ActualWidth > 0d
                && element.ActualHeight > 0d
                && HasBindingPath(element, path));
    }

    private static bool HasBindingPath(FrameworkElement element, string path)
    {
        LocalValueEnumerator localValues = element.GetLocalValueEnumerator();
        while (localValues.MoveNext())
        {
            if (localValues.Current.Value is BindingExpressionBase expression
                && expression.ParentBindingBase is Binding binding
                && string.Equals(binding.Path?.Path, path, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static void AssertAuthorityDefinedCustomFolderAvailability(
        FrameworkElement navigation,
        AutomationPeer expectedProvider)
    {
        FrameworkElement[] availabilityHosts = FindVisualDescendants<FrameworkElement>(navigation)
            .Where(element => HasBindingPath(
                element,
                nameof(PlaylistPropertyDialogViewModel.OperationModeLR2DB)))
            .ToArray();
        Assert.AreEqual(
            1,
            availabilityHosts.Length,
            "The conditionally available property category must expose one authority-backed availability binding.");
        Assert.IsFalse(
            availabilityHosts[0].IsEnabled,
            "The authority-backed custom-folder availability binding must be disabled for a rejected provider.");
        AutomationPeer availabilityPeer = UIElementAutomationPeer.CreatePeerForElement(availabilityHosts[0])
            ?? throw new AssertFailedException(
                "The authority-backed custom-folder availability host must expose the disabled SelectionItem provider.");
        Assert.AreEqual(
            AutomationControlType.TabItem,
            expectedProvider.GetAutomationControlType(),
            "The disabled provider must retain the authority-backed custom-folder Automation role.");
        Assert.IsFalse(availabilityPeer.IsEnabled(), "The authority-backed availability host must be disabled.");
        Assert.AreEqual(
            expectedProvider.GetBoundingRectangle(),
            availabilityPeer.GetBoundingRectangle(),
            "The disabled provider must be the authority-backed custom-folder navigation role.");
    }

    private enum PropertyNavigationCategory
    {
        General,
        Folder,
        CustomFolder,
    }

    private sealed record PropertyNavigationItem(
        AutomationPeer Peer,
        ISelectionItemProvider Provider);

    private sealed record PropertyNavigationObservation(
        ISelectionProvider SelectionProvider,
        IReadOnlyDictionary<PropertyNavigationCategory, PropertyNavigationItem> ItemsByCategory,
        PropertyNavigationItem InitiallySelectedItem);

    private static void AssertCanonicalControlRole<T>(
        T control,
        string controlName,
        string canonicalStyleKey,
        Style resolvedStyle)
        where T : Control
    {
        Assert.IsNotNull(
            control.Style,
            $"Every {controlName} in the dialog must have an explicit canonical control role.");
        Assert.IsTrue(
            StyleChainContains(control.Style, resolvedStyle),
            $"{controlName} must derive from {canonicalStyleKey}.");
        ControlTemplate? expectedTemplate = GetEffectiveStyleValue<ControlTemplate>(resolvedStyle, Control.TemplateProperty);
        ControlTemplate? actualTemplate = GetEffectiveStyleValue<ControlTemplate>(control.Style, Control.TemplateProperty);
        Assert.IsNotNull(expectedTemplate, $"{canonicalStyleKey} must define an effective template.");
        Assert.AreSame(expectedTemplate, actualTemplate, $"{controlName} must use its canonical effective template.");
    }

    private static Style RequireStyle(FrameworkElement resourceOwner, string key)
    {
        object resource = resourceOwner.TryFindResource(key);
        Assert.IsInstanceOfType(resource, typeof(Style), $"Missing canonical style resource '{key}'.");
        return (Style)resource;
    }

    private static Style RequireStyleFromPresentationHost(FrameworkElement presentationRoot, string key)
    {
        if (presentationRoot.TryFindResource(key) is Style rootStyle)
        {
            return rootStyle;
        }

        foreach (FrameworkElement descendant in FindVisualDescendants<FrameworkElement>(presentationRoot))
        {
            if (descendant.TryFindResource(key) is Style descendantStyle)
            {
                return descendantStyle;
            }
        }

        Assert.Fail($"Missing canonical style resource '{key}' in the presentation host.");
        return null;
    }

    private static bool StyleChainContains(Style? actual, Style? expected)
    {
        for (Style? candidate = actual; candidate != null; candidate = candidate.BasedOn)
        {
            if (ReferenceEquals(candidate, expected))
            {
                return true;
            }
        }

        return false;
    }

    private static T? GetEffectiveStyleValue<T>(Style? style, DependencyProperty property)
        where T : class
    {
        for (Style? candidate = style; candidate != null; candidate = candidate.BasedOn)
        {
            Setter? setter = candidate.Setters.OfType<Setter>().FirstOrDefault(item => item.Property == property);
            if (setter?.Value is T value)
            {
                return value;
            }
        }

        return null;
    }

    private static ButtonExpectation ButtonWithAutomationId(
        string automationId,
        DialogButtonRole role,
        string description)
        => new(description, automationId, role);

    private static string GetDialogRoleStyleKey(DialogButtonRole role)
        => role switch
        {
            DialogButtonRole.Primary => "App.Canonical.DialogPrimaryActionStyle",
            DialogButtonRole.Quiet => "App.Canonical.DialogQuietActionStyle",
            DialogButtonRole.Danger => "App.Canonical.DialogDangerActionStyle",
            _ => "App.Canonical.DialogActionStyle",
        };

    private static string GetCanonicalBaseRoleStyleKey(DialogButtonRole role)
        => role switch
        {
            DialogButtonRole.Primary => "App.Canonical.PrimaryButtonStyle",
            DialogButtonRole.Quiet => "App.Canonical.QuietButtonStyle",
            DialogButtonRole.Danger => "App.Canonical.DangerButtonStyle",
            _ => "App.Canonical.ButtonStyle",
        };

    private static void AssertVisualBoundsInside(Visual ancestor, FrameworkElement descendant)
    {
        Rect bounds = GetVisualBounds(ancestor, descendant);
        Rect ancestorBounds = new(0, 0, ((FrameworkElement)ancestor).ActualWidth, ((FrameworkElement)ancestor).ActualHeight);
        const double tolerance = 0.5;
        Assert.IsTrue(
            bounds.Left >= ancestorBounds.Left - tolerance
                && bounds.Top >= ancestorBounds.Top - tolerance
                && bounds.Right <= ancestorBounds.Right + tolerance
                && bounds.Bottom <= ancestorBounds.Bottom + tolerance,
            $"{descendant.Name} bounds {bounds} exceed content bounds {ancestorBounds}.");
    }

    private static Rect GetVisualBounds(Visual ancestor, FrameworkElement descendant)
        => descendant.TransformToAncestor(ancestor)
            .TransformBounds(new Rect(0, 0, descendant.ActualWidth, descendant.ActualHeight));

    private static TextPointer FindFirstTextPointer(FlowDocument document)
    {
        for (TextPointer? pointer = document.ContentStart;
            pointer != null;
            pointer = pointer.GetNextContextPosition(LogicalDirection.Forward))
        {
            if (pointer.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.Text)
            {
                return pointer;
            }
        }

        Assert.Fail("Release Notes must contain a selectable text run.");
        throw new InvalidOperationException("Release Notes must contain a selectable text run.");
    }

    private static ContextMenu GetFrameworkContextMenu(FlowDocumentScrollViewer viewer)
    {
        ContextMenu? menu = ContextMenuService.GetContextMenu(viewer);
        Assert.IsNotNull(menu, "The framework-owned viewer must expose its default ContextMenu through the public service.");
        return menu!;
    }

    private static IEnumerable<T> FindVisualDescendants<T>(DependencyObject root)
        where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is T match)
            {
                yield return match;
            }

            foreach (T descendant in FindVisualDescendants<T>(child))
            {
                yield return descendant;
            }
        }
    }

    private enum DialogButtonRole
    {
        Neutral,
        Primary,
        Quiet,
        Danger,
    }

    private sealed class ButtonExpectation
    {
        internal ButtonExpectation(string description, string automationId, DialogButtonRole role)
        {
            Description = description;
            AutomationId = automationId;
            Role = role;
        }

        internal string Description { get; }

        internal string AutomationId { get; }

        internal DialogButtonRole Role { get; }
    }

    private sealed class FailingUpdateShellGateway : IExternalShellGateway
    {
        internal List<ExternalShellRequest> Requests { get; } = [];
        internal IOException Failure { get; } = new("update release launch failed");
        public void Open(ExternalShellRequest request) { Requests.Add(request); throw Failure; }
        public ExplorerOpenResult OpenFileAndSelect(string filePath) => throw new NotSupportedException();
        public ExplorerOpenResult OpenDirectory(string directoryPath) => throw new NotSupportedException();
        public bool TryOpenDirectoryWithExplorerProcess(string directoryPath, out string failureReason)
        {
            failureReason = string.Empty;
            throw new NotSupportedException();
        }
    }

    private sealed class PresentationFixture
    {
        internal PresentationFixture(
            Window hostWindow,
            FrameworkElement presentationRoot,
            bool allowsSettingsControlAliases,
            bool requiresOverlayRole,
            IReadOnlyList<ButtonExpectation> buttonExpectations,
            Action cleanup)
        {
            HostWindow = hostWindow;
            PresentationRoot = presentationRoot;
            AllowsSettingsControlAliases = allowsSettingsControlAliases;
            RequiresOverlayRole = requiresOverlayRole;
            ButtonExpectations = buttonExpectations;
            Cleanup = cleanup;
        }

        internal Window HostWindow { get; }

        internal FrameworkElement PresentationRoot { get; }

        internal bool AllowsSettingsControlAliases { get; }

        internal bool RequiresOverlayRole { get; }

        internal IReadOnlyList<ButtonExpectation> ButtonExpectations { get; }

        internal Action Cleanup { get; }
    }

    private sealed class SentinelHost
    {
        internal SentinelHost(Window window, Button sentinelButton, Style sentinelStyle)
        {
            Window = window;
            SentinelButton = sentinelButton;
            SentinelStyle = sentinelStyle;
        }

        internal Window Window { get; }

        internal Button SentinelButton { get; }

        internal Style SentinelStyle { get; }
    }
}
