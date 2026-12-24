using System.IO;
using System.Windows;
using BeMusicSeeker.Models;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views.Dialogs;

namespace BeMusicSeeker.Tests;

/// <summary>レコード確定を本番の編集経路から設定媒体へ接続します。</summary>
[TestClass]
[TestCategory("Windows.Settings")]
[DoNotParallelize]
public sealed class SettingsRecordCommitTests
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
}
