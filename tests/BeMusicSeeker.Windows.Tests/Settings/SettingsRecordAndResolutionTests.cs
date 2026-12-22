using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using BeMusicSeeker.Models;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views;
using BeMusicSeeker.Views.Dialogs;
using BeMusicSeeker.Views.Settings.Pages;

namespace BeMusicSeeker.Tests;

/// <summary>レコード確定と解像度選択を本番の編集経路から設定媒体へ接続します。</summary>
[TestClass]
[TestCategory("Windows.Settings")]
[DoNotParallelize]
public sealed class SettingsRecordAndResolutionTests
{
    /// <summary>右クリック項目の確定は日時風の名前を文字列として保存し、不正 URL の確定要求は実設定と媒体を維持します。</summary>
    [TestMethod]
    public void RightClickRecordCommitPreservesLiteralNameAndRejectsInvalidUrl()
    {
        using var files = new SettingsFiles();
        Settings values = SettingsMediaTestFixture.CreateValidStandaloneSettings(files.Directory, TestSettingsFactory.OpenSettings(files.Path));
        values.RightClickActionsJson = """
            {"webActions":[{"id":"date","name":"Before","urlTemplate":"https://example.test/{md5}","enabled":true,"chartKind":"All"}],"programActions":[]}
            """;
        values.Save();

        TestUiDispatcherHost.Invoke(() =>
        {
            var dialogs = new SettingsDialogHarness.RecordingDialogService
            {
                MessageResult = UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK)
            };
            using var harness = SettingsDialogHarness.Create(values, dialogs: dialogs);
            RightClickActionSettingsEditor editor = harness.Dialog.RightClickActionSettingsEditor;
            RightClickWebActionEditorRow row = editor.WebActions.Single();
            editor.SelectedWebAction = row;
            const string name = "2024-01-02T03:04:05.1234567+09:00";
            row.Name = name;
            Assert.IsTrue(editor.CanConfirmWebRecord);

            harness.Dialog.CommitRightClickRecord(web: true);

            var freshStore = new RightClickActionSettingsStore(() => TestSettingsFactory.OpenSettings(files.Path));
            RightClickActionSettingsParseResult saved = freshStore.Load();
            Assert.IsTrue(saved.Succeeded, saved.Error?.ToString());
            Assert.AreEqual(name, saved.Settings.WebActions.Single().Name);
            Assert.AreEqual(0, dialogs.MessageCount);
            string confirmed = values.RightClickActionsJson;
            byte[] savedBytes = File.ReadAllBytes(files.Path);
            row.UrlTemplate = "ftp://example.test/{md5}";
            Assert.IsFalse(editor.CanConfirmWebRecord);

            harness.Dialog.CommitRightClickRecord(web: true);

            Assert.AreEqual(1, dialogs.MessageCount);
            Assert.AreEqual(confirmed, values.RightClickActionsJson);
            CollectionAssert.AreEqual(savedBytes, File.ReadAllBytes(files.Path));
        });
    }

    /// <summary>実 WPF ページで解像度を選ぶと次のプレイヤー要求へ即時反映し、閉鎖時の保存後には新しい設定から再読込みできます。</summary>
    [TestMethod]
    public void PlaybackPageResolutionUpdatesLiveSnapshotAndPersistsOnClose()
    {
        using var files = new SettingsFiles();
        Settings values = SettingsMediaTestFixture.CreateValidStandaloneSettings(files.Directory, TestSettingsFactory.OpenSettings(files.Path));
        var before = new PlayerResolution(640, 360);
        var after = new PlayerResolution(1280, 720);
        values.UsePlayerLR2body = true;
        values.LR2bodyResolution = new Point(before.Width, before.Height);
        values.Save();

        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            using var harness = SettingsDialogHarness.Create(values);
            SettingsWindow window = SettingsWindowTestFixture.OpenSettingsWindow(scope, harness.Dialog);
            bool closed = false;
            window.Closed += (_, _) => closed = true;
            try
            {
                SettingsTabs.Navigation(window).SelectedItem = window.FindName("navigationPlayback");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                var page = (PlaybackSettingsPage)SettingsTabs.SelectedPage(window);
                ComboBox resolution = SettingsWindowTestFixture.FindDescendants<ComboBox>(page).Single(control =>
                    control.GetBindingExpression(Selector.SelectedValueProperty)?.ParentBinding.Path?.Path == nameof(SettingsDialogViewModel.LR2bodyResolution));
                Assert.IsTrue(resolution.IsVisible && resolution.IsEnabled);
                Assert.AreEqual(before, (PlayerResolution)resolution.SelectedValue);

                resolution.SetCurrentValue(Selector.SelectedValueProperty, after);
                TestUiDispatcherHost.ProcessQueuedPresentation();

                var live = new SettingsPlayerSettingsGateway(() => values);
                var fresh = new SettingsPlayerSettingsGateway(() => TestSettingsFactory.OpenSettings(files.Path));
                Assert.AreEqual(after, live.CaptureSnapshot().LR2bodyResolution);
                Assert.AreEqual(before, fresh.CaptureSnapshot().LR2bodyResolution);

                window.CloseFromPresentation();
                TestUiDispatcherHost.AwaitTaskOnDispatcher(window.ClosingSettingsSave, "解像度設定の保存");

                Assert.IsTrue(closed);
                Assert.IsTrue(window.ClosingSettingsSave.GetAwaiter().GetResult());
                Assert.AreEqual(after, fresh.CaptureSnapshot().LR2bodyResolution);
            }
            finally
            {
                if (!closed) { window.CloseForOwnerShutdown(); }
            }
        });
    }
}
