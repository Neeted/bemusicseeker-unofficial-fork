using System.Collections.Specialized;
using System.Configuration;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BeMusicSeeker.Models;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views;
using BeMusicSeeker.Views.Settings;
using static BeMusicSeeker.Tests.SettingsRootTestFixture;
using static BeMusicSeeker.Tests.SettingsWindowTestFixture;
using static BeMusicSeeker.TestSupport.Components.SettingsMediaTestFixture;

namespace BeMusicSeeker.Tests;

/// <summary>重要な数値編集について、実際の設定ページの表示と項目単位の永続化を検証します。</summary>
[TestClass]
[TestCategory("Windows.Settings")]
[DoNotParallelize]
public sealed class SettingsNumericSelectionTests
{
    private static readonly NumericField autoInstallThreshold = new(
        nameof(Settings.AutoNewInstallMinAudioHealth), "navigationInstall", "autoNewInstallMinAudioHealthComboBox", Initial: 95);

    private static readonly NumericField backupGenerations = new(
        nameof(Settings.LR2BackupNum), "navigationBackup", "backupGenerationsComboBox", Initial: 2);

    /// <summary>
    /// 閉じたコンボのキーとホイールで表示だけが動き、静止で最終値だけが保存されます。
    /// 保存失敗では通知が一度発生し、確定値と再読込みが元の値を保ち、表示もそれに揃います。
    /// </summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void AutoInstallThreshold_ContinuousSelectionSavesOnlyLastValueAfterIdle(bool failWrite)
    {
        TestNumericSelection(autoInstallThreshold, failWrite, (window, editor, values, provider, readSaved, changed, failures) =>
        {
            ChangeSelection(window, editor, autoInstallThreshold);
            Assert.AreEqual(97, editor.SelectedValue);
            Assert.AreEqual(95, values.AutoNewInstallMinAudioHealth);
            Assert.AreEqual(95, readSaved());
            Assert.IsEmpty(provider.Writes);

            TestUiDispatcherHost.AwaitPresentationOnDispatcher(changed, "numeric selection idle completion");
            TestUiDispatcherHost.ProcessQueuedPresentation();
            CollectionAssert.AreEqual(new[] { 97 }, provider.Writes);
            int expected = failWrite ? 95 : 97;
            Assert.AreEqual(expected, values.AutoNewInstallMinAudioHealth);
            Assert.AreEqual(expected, editor.SelectedValue);
            Assert.AreEqual(expected, readSaved());
            Assert.HasCount(failWrite ? 1 : 0, failures);
        });
    }

    /// <summary>
    /// 自動導入の閾値とLR2バックアップの世代数のどちらも、静止前の通常閉鎖では最後の候補を保存し、所有者終了による閉鎖では候補を破棄します。
    /// 閉鎖の実終端で、書込み要求と独立して読み直した設定値を照合します。
    /// 設定画面の閉鎖から各ページの数値欄への接続漏れと、所有者終了での誤保存を検出します。
    /// </summary>
    [TestMethod]
    [DataRow(nameof(Settings.AutoNewInstallMinAudioHealth), false)]
    [DataRow(nameof(Settings.AutoNewInstallMinAudioHealth), true)]
    [DataRow(nameof(Settings.LR2BackupNum), false)]
    [DataRow(nameof(Settings.LR2BackupNum), true)]
    public void NumericSelection_CloseCompletesOrDiscardsPendingSelection(string settingName, bool ownerShutdown)
    {
        NumericField field = new[] { autoInstallThreshold, backupGenerations }.Single(item => item.SettingName == settingName);
        TestNumericSelection(field, failWrite: false, (window, editor, values, provider, readSaved, _, failures) =>
        {
            ChangeSelection(window, editor, field);
            int selected = field.Initial + 2;
            Assert.AreEqual(selected, editor.SelectedValue);
            Assert.AreEqual(field.Initial, values[settingName]);
            Assert.IsEmpty(provider.Writes);

            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            window.Closed += (_, _) => closed.TrySetResult();
            if (ownerShutdown) { window.CloseForOwnerShutdown(); }
            else { window.Close(); }
            TestUiDispatcherHost.AwaitPresentationOnDispatcher(closed.Task, "numeric selection settings close");

            CollectionAssert.AreEqual(ownerShutdown ? Array.Empty<int>() : new[] { selected }, provider.Writes);
            int expected = ownerShutdown ? field.Initial : selected;
            Assert.AreEqual(expected, values[settingName]);
            Assert.AreEqual(expected, readSaved());
            Assert.IsEmpty(failures);
        });
    }

    /// <summary>連続入力をまとめる三つの数値欄に、通常の設定コンボと同じスタイルとテンプレートが適用されます。</summary>
    [TestMethod]
    public void NumericSelections_UseSettingsComboBoxStyle()
    {
        TestNumericSelection(autoInstallThreshold, failWrite: false, (window, _, _, _, _, _, _) =>
        {
            foreach ((string navigation, string name) in new[]
            {
                ("navigationInstall", "autoNewInstallMinAudioHealthComboBox"),
                ("navigationInstall", "installDestinationAutoApplyMinAudioHealthComboBox"),
                ("navigationBackup", "backupGenerationsComboBox"),
            })
            {
                SettingsTabs.Navigation(window).SelectedItem = window.FindName(navigation);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                var editor = (SettingsNumericComboBox)((FrameworkElement)SettingsTabs.SelectedPage(window)).FindName(name);
                var ordinary = (Style)editor.FindResource(typeof(ComboBox));
                Assert.AreSame(ordinary, editor.Style, name);
                Assert.AreSame(editor.FindResource("SettingsComboBoxStyle"), ordinary.BasedOn, name);
            }
        });
    }

    private static void ChangeSelection(SettingsWindow window, SettingsNumericComboBox editor, NumericField field)
    {
        // 非アクティブ表示の共有ホストでは、実キー経路とホイールのフォーカス判定後の入口を使います。
        PresentationSource source = PresentationSource.FromVisual(window)
            ?? throw new AssertFailedException("設定画面の入力元が見つかりません。");
        editor.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Down)
        {
            RoutedEvent = Keyboard.KeyDownEvent
        });
        Assert.AreEqual(field.Initial + 1, editor.SelectedValue);
        Assert.IsTrue(editor.StepWheel(-120, hasKeyboardFocus: true));
    }

    private static void TestNumericSelection(
        NumericField field,
        bool failWrite,
        Action<SettingsWindow, SettingsNumericComboBox, Settings, ObservingProvider, Func<int>, Task, List<Exception>> test)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            string path = workspace.GetPath("user.config");
            Settings values = TestSettingsFactory.OpenSettings(path);
            if (field == backupGenerations)
            {
                // 世代数の欄は、LR2連携でバックアップが有効なときだけ操作できます。
                CreateValidCustomFolderSettings(workspace.GetPath("lr2"), [], values);
                values.IsLR2BackupEnabled = true;
                values.LR2BackupPath = Directory.CreateDirectory(workspace.GetPath("backup")).FullName;
            }
            else
            {
                CreateValidStandaloneSettings(workspace.RootDirectory, values);
            }

            values[field.SettingName] = field.Initial;
            values.Save();
            SettingsProperty settingProperty = values.Properties[field.SettingName]
                ?? throw new AssertFailedException("対象の数値設定が見つかりません。");
            SettingsProvider originalProvider = settingProperty.Provider;
            var provider = new ObservingProvider(originalProvider, field.SettingName, failWrite);
            var failures = new List<Exception>();
            MainWindowViewModel owner = CreateViewModel(new SettingsEditSession(values), firstStartup: false,
                reportSettingsApplyFailure: failures.Add);
            SetActiveLibraryProfile(owner, true);
            using SettingsDialogViewModel dialog = owner.SettingDialog;
            SettingsWindow? window = null;
            try
            {
                settingProperty.Provider = provider;
                var presentation = new WindowClosingPresentationPort();
                dialog.AttachPresentationPort(presentation);
                window = OpenSettingsWindow(scope, dialog);
                presentation.CurrentWindow = window;
                SettingsTabs.Navigation(window).SelectedItem = window.FindName(field.Navigation);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                var page = (FrameworkElement)SettingsTabs.SelectedPage(window);
                var editor = (SettingsNumericComboBox)page.FindName(field.EditorName);
                Assert.IsTrue(editor.IsEnabled, field.EditorName);

                var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                dialog.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == field.SettingName) { changed.TrySetResult(); }
                };
                Assert.AreEqual(field.Initial, editor.SelectedValue);
                Assert.IsEmpty(provider.Writes);
                test(window, editor, values, provider,
                    () => (int)TestSettingsFactory.OpenSettings(path)[field.SettingName], changed.Task, failures);
            }
            finally
            {
                try
                {
                    if (window?.IsVisible == true) { window.CloseForOwnerShutdown(); }
                }
                finally
                {
                    settingProperty.Provider = originalProvider;
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(owner.ShellShutdownWorkflow.RequestWindowCloseAsync(), "numeric selection owner cleanup");
                }
            }
        });
    }

    /// <summary>連続入力をまとめる数値欄の設定名、画面上の位置、初期値です。</summary>
    private sealed record NumericField(string SettingName, string Navigation, string EditorName, int Initial);

    private sealed class ObservingProvider : SettingsProvider
    {
        private readonly SettingsProvider inner;
        private readonly string settingName;
        private readonly bool failWrite;

        internal ObservingProvider(SettingsProvider inner, string settingName, bool failWrite)
        {
            this.inner = inner;
            this.settingName = settingName;
            this.failWrite = failWrite;
            Initialize(nameof(ObservingProvider), new NameValueCollection());
        }

        public override string ApplicationName { get => inner.ApplicationName; set => inner.ApplicationName = value; }

        internal List<int> Writes { get; } = [];

        public override SettingsPropertyValueCollection GetPropertyValues(SettingsContext context, SettingsPropertyCollection properties)
            => inner.GetPropertyValues(context, properties);

        public override void SetPropertyValues(SettingsContext context, SettingsPropertyValueCollection values)
        {
            if (values.Count != 1 || values[settingName] is not { PropertyValue: int value })
            {
                throw new AssertFailedException("対象の数値設定だけを保存する必要があります。");
            }

            Writes.Add(value);
            if (failWrite) { throw new IOException("数値設定の保存失敗"); }
            inner.SetPropertyValues(context, values);
        }
    }
}
