using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.Views;

namespace BeMusicSeeker.Tests;

/// <summary>二つの実画面で、通常設定の保存結果と再試行が共有されることを検証します。</summary>
[TestClass]
[TestCategory("Windows.Settings")]
[DoNotParallelize]
public sealed class SettingsSaveNoticeTests
{
    /// <summary>実際の設定閉鎖で失敗しても値と主画面の案内を保持します。表示中は両画面に案内が出て、どちらからでも保存を再試行できます。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void FailedSaveRemainsVisibleUntilRetrySucceeds(bool closeBeforeSave)
    {
        using var files = new SettingsFiles();
        Settings values = TestSettingsFactory.OpenSettings(files.Path);
        values.AutoTogglePlayerPanel = false;
        values.Save();

        MainWindowPresentationTestHarness.RunConstructorOnly(values, (scope, owner, mainWindow) =>
        {
            MainWindowViewHostTests.ShowMainWindow(scope, mainWindow);
            SettingsWindow window = mainWindow.CreateSettingsWindowForPresentation();
            var presentation = new WindowClosingPresentationPort { CurrentWindow = window };
            owner.SettingDialog.AttachPresentationPort(presentation);
            try
            {
                scope.ShowAndWaitForContentRendered(window);
                Button mainRetry = FindRetryButton(mainWindow);
                Button settingsRetry = FindRetryButton(window);
                Assert.IsFalse(mainRetry.IsVisible);
                Assert.IsFalse(settingsRetry.IsVisible);

                using (File.Open(files.Path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    owner.SettingDialog.AutoTogglePlayerPanel = true;
                    Task<bool> save;
                    if (closeBeforeSave)
                    {
                        CloseSettingsWindow(window);
                        save = window.ClosingSettingsSave;
                    }
                    else
                    {
                        save = values.Deferred.FlushAsync();
                    }
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(save, "通常設定の保存失敗");
                    Assert.IsFalse(save.GetAwaiter().GetResult());
                    Assert.IsTrue(values.AutoTogglePlayerPanel);
                    Assert.IsFalse(TestSettingsFactory.OpenSettings(files.Path).AutoTogglePlayerPanel);
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    AssertNoticeVisible(mainWindow, mainRetry);
                    if (!closeBeforeSave)
                    {
                        AssertNoticeVisible(window, settingsRetry);
                        ClickRetryAndWait(settingsRetry);
                        AssertNoticeVisible(window, settingsRetry);
                    }
                }

                ClickRetryAndWait(closeBeforeSave ? mainRetry : settingsRetry);
                Assert.IsTrue(TestSettingsFactory.OpenSettings(files.Path).AutoTogglePlayerPanel);
                Assert.IsFalse(mainRetry.IsVisible);
                Assert.IsFalse(settingsRetry.IsVisible);
            }
            finally
            {
                if (window.IsVisible) { window.CloseForOwnerShutdown(); }
                owner.SettingDialog.DetachPresentationPort(presentation);
            }
        }, allowStartupUiInteraction: true);
    }

    private static Button FindRetryButton(Window window)
        => SettingsWindowTestFixture.FindDescendants<Button>(window)
            .Single(button => AutomationProperties.GetAutomationId(button) == "SettingsSaveRetry");

    private static void AssertNoticeVisible(Window window, Button retry)
    {
        Assert.IsTrue(retry.IsVisible);
        Assert.AreEqual(Resources.Settings_retry, retry.Content);
        Assert.IsTrue(SettingsWindowTestFixture.FindDescendants<TextBlock>(window).Any(text =>
            text.IsVisible && text.Text == Resources.SettingsSaveFailure));
    }

    private static void CloseSettingsWindow(SettingsWindow window)
    {
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler onClosed = (_, _) => closed.TrySetResult();
        window.Closed += onClosed;
        try
        {
            window.Close();
            TestUiDispatcherHost.AwaitPresentationOnDispatcher(closed.Task, "利用者操作で設定画面を閉鎖");
        }
        finally
        {
            window.Closed -= onClosed;
        }
    }

    private static void ClickRetryAndWait(Button retry)
    {
        Task retryOperation = MainWindowEventCompletion.CaptureAsyncEventCompletion(
            () => retry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
        TestUiDispatcherHost.AwaitTaskOnDispatcher(retryOperation, "手動再試行の終端");
        TestUiDispatcherHost.ProcessQueuedPresentation();
    }
}
