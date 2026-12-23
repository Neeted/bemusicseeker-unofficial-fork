using System.Windows;
using System.Windows.Controls;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views;
using BeMusicSeeker.Views.Dialogs;
using Ribbit.Media.Audio;
using static BeMusicSeeker.ManualImages.ManualCapture;

namespace BeMusicSeeker.ManualImages;

internal static partial class SettingsScenes
{
    private static void WithSettingsModel(Settings values, ICultureCatalog cultures, TestWorkspace workspace,
        Action<SettingsDialogViewModel, MainWindowViewModel> scene, bool initial = false)
    {
        var settings = new NoOpSettingsEditSession(values);
        IUiDialogService dialogs = UndeclaredDialogs.Create();
        IApplicationLifetimePort applicationLifetime = TestApplicationContext.CreateLifetime(initial);
        var paths = ApplicationPathSnapshot.FromExecutablePath(workspace.GetPath("BeMusicSeeker.exe"));
        var failures = new List<Exception>();
        var audioCatalog = new TestAudioDeviceCatalog
        {
            Devices = [new AudioDeviceInfo(AudioDeviceName, AudioDeviceId)]
        };
        var composition = new ApplicationComposition(
            runtimeOptions: MainWindowViewModelTestFactory.CreateRuntimeOptions(paths),
            settingsEditSession: settings,
            uiScheduler: new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher),
            applicationLifetime: applicationLifetime,
            cultureCatalog: cultures,
            audioDeviceCatalog: audioCatalog,
            defaultBmsPlayerFactory: () => new RecordingPlaybackPlayer(),
            reportSettingsApplyFailure: failures.Add,
            dialogService: dialogs);
        MainWindowViewModel shell = composition.CreateMainWindowViewModel();
        using var owner = new MainWindowTestLifetime(shell, Task.CompletedTask);
        owner.Run(() =>
        {
            if (initial)
            {
                scene(shell.SettingDialog, shell);
                return;
            }

            // 起動や走査を呼ばず、設定画面へはライブラリが稼働済みであると伝える。
            var audio = new AudioDeviceTestWorkflowOwner(
                shell.PlaybackPanel, new SuccessfulAudioDeviceTestRuntime(), new SampleAudioCapabilities(), new TestAudioDeviceTestRequestAdmission());
            using var model = new SettingsDialogViewModel(
                composition.DatabaseScope, new ActiveLibraryState(), shell.PlaylistWorkspace, shell.PlaylistWorkspace,
                shell.PlayHistory, shell.LibraryFolderTree, composition, shell.PlaybackPanel, shell.Lr2SongDbSyncWorkflow,
                settings, new ApplicationDataUninstallWorkflowOwner(dialogs, new Lr2ApplicationDataUninstallStore(composition.DatabaseScope)), dialogs,
                audioDeviceTestWorkflow: audio, applicationLifetime: applicationLifetime, cultureCatalog: cultures,
                externalShellGateway: ExternalShellGatewayPolicy.Current, applicationPathSnapshot: paths,
                audioDeviceCatalog: audioCatalog, audioSettingsGateway: new SettingsAudioGateway(() => values),
                requestOperationModeRestart: _ => throw UnexpectedLibraryOperation(),
                reportApplyFailure: failures.Add, lr2ConfigSession: composition.Lr2ConfigSession, bmsRootRegistrations: composition.BmsRootRegistrations,
                uiScheduler: new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher));
            scene(model, shell);
            TestUiDispatcherHost.AwaitTaskOnDispatcher(model.AudioSettingsCompletionTask, "settings-audio-cleanup");
            if (failures.Count > 0)
            {
                throw new AggregateException("撮影設定の適用に失敗しました。", failures);
            }
        });
    }

    private static void WithSettingsWindow(TestWindowPresentationScope scope, SettingsDialogViewModel model,
        MainWindowViewModel shell, Action<SettingsWindow> scene)
    {
        var window = new SettingsWindow(UndeclaredDialogs.Create())
        {
            DataContext = model,
            PlaybackPanel = shell.PlaybackPanel,
            PlaylistWorkspace = shell.PlaylistWorkspace,
            Width = 1050,
            Height = 890
        };
        try
        {
            scope.ShowAndWaitForContentRendered(window);
            TestUiDispatcherHost.ProcessQueuedPresentation();
            Require(Find<Button>(window, "buttonOK").Visibility == Visibility.Collapsed, "通常の設定操作");
            scene(window);
        }
        finally
        {
            window.CloseForOwnerShutdown();
        }
    }

    private static InvalidOperationException UnexpectedLibraryOperation()
        => new("設定画面の撮影中にライブラリ操作が要求されました。");

    private sealed class ActiveLibraryState : ISettingsDialogStatePort
    {
        public Task CleanUpTemporaryFilesAsync() => throw UnexpectedLibraryOperation();
        public bool HasActiveLibraryProfile => true;
        public bool IsLibraryOperationInProgress => false;
        public event EventHandler? LibraryOperationAvailabilityChanged { add { } remove { } }
        public event Action<Lr2PlayHistorySchemaStatusSnapshot>? Lr2PlayHistorySchemaStatusChanged { add { } remove { } }

        public Task<StartupInitializationResult> InitializeLibraryAsync(LibraryFileMutationCapability capability,
            LeapYearFolderRepairApproval? leapYearRepairApproval, Action<LeapYearFolderRepairNotification>? repairNotificationObserver,
            bool forceBeatorajaBmtProjection, Action? initializationCommitted) => throw UnexpectedLibraryOperation();
        public Task PresentInitializationFailureAsync(Exception failure) => throw UnexpectedLibraryOperation();
        public Task<LeapYearFolderRepairApproval> PrepareLibraryInitializationAsync() => throw UnexpectedLibraryOperation();
        public Task PresentLeapYearFolderRepairAsync(LeapYearFolderRepairNotification notification) => throw UnexpectedLibraryOperation();
        public Task<StartupInitializationResult> CompleteRequiredInitializationAfterAdmissionAsync(StartupInitializationResult result)
            => throw UnexpectedLibraryOperation();
        public Task<StartupInitializationResult> ReloadScoresOnlyAsync(LibraryFileMutationCapability capability) => throw UnexpectedLibraryOperation();
        public Task<StartupInitializationResult> ReloadFileDiffAsync(LibraryFileMutationCapability capability, Lr2SearchRootSnapshot searchRoots)
            => throw UnexpectedLibraryOperation();
        public void ReevaluatePendingPackagesForSearchRoots(LibraryFileMutationCapability capability, out Action publication) => throw UnexpectedLibraryOperation();
        public Task PresentLibraryDirectoryWarningAsync(LibraryDirectoryPreflightException failure) => throw UnexpectedLibraryOperation();
    }

    private sealed class SampleAudioCapabilities : IAudioDeviceCapabilityRuntime
    {
        public AudioDeviceCapabilityResult Query(AudioDeviceCapabilityRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Require(request.Backend == AudioDriver.WasapiShared && request.DeviceIdentity == AudioDeviceId, "照会対象のオーディオ機器");
            return new AudioDeviceCapabilityResult(request.Backend, request.DeviceIdentity, AudioDeviceName,
                AudioDeviceCapabilityStatus.Available, supportedRates: [SampleRate.SAMPLE_RATE_48000Hz],
                endpointFormat: SampleFormat.SAMPLE_FLOAT_32BIT, endpointContainerBits: 32, endpointEffectiveBits: 32, endpointChannels: 2);
        }
    }
}
