using System.ComponentModel;
using BeMusicSeeker.Models;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.ViewModels;
using Ribbit.BMS;
using static BeMusicSeeker.TestSupport.Components.PlaybackPanelTestSupport;

namespace BeMusicSeeker.Tests;

/// <summary>
/// 内蔵再生の一続きに合わせたパネルの自動開閉を、実際の内蔵プレイヤーと再生パネルの ViewModel で確認します。
/// 観測は <see cref="PlaybackPanelViewModel.PlayerPanelState"/> の変更通知と保存値だけで行い、固定時間の待機は使いません。
/// </summary>
[TestClass]
public sealed class PlaybackPanelAutoToggleTests
{
    private const string PanelState = nameof(PlaybackPanelViewModel.PlayerPanelState);

    /// <summary>D1: 既定（項目なし相当）とオフでは、シークバーの条件を満たしても閉じたままです。</summary>
    [TestMethod]
    public async Task DisabledSettingNeverOpensThePanel()
    {
        await using var scenario = new AutoToggleScenario(autoToggle: false);
        await scenario.StartAsync(0);
        Assert.IsTrue(scenario.Panel.ShowSeekBar);
        Assert.IsTrue(scenario.IsClosed);
        Assert.AreEqual(0, scenario.Count(PanelState));
        await scenario.Panel.StopPlayback();
        Assert.IsTrue(scenario.IsClosed);
        Assert.AreEqual(0, scenario.Count(PanelState));
    }

    /// <summary>D2・D10: 受理から Ready までは閉じたままで、条件を初めて満たした時点で一回だけ開き、拡大時の表示によらず同じ保存値を変えます。</summary>
    [TestMethod]
    [DataRow(PlayerPanelExpandedView.BMS_PLAYER)]
    [DataRow(PlayerPanelExpandedView.SOUND_ONLY)]
    public async Task OpensOnceWhenTheSeekBarConditionIsFirstMet(PlayerPanelExpandedView view)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new ManualResetEventSlim();
        await using var scenario = new AutoToggleScenario(autoToggle: true, beforeStart: _ =>
        {
            entered.TrySetResult();
            release.Wait();
        });
        scenario.Settings.PlayerPanelExpandedView = view;
        Task start = scenario.StartAsync(0);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.IsNotNull(scenario.Panel.NowPlayingChart, "受理後です。");
            Assert.IsFalse(scenario.Panel.ShowSeekBar);
            Assert.IsTrue(scenario.IsClosed, "受理から Ready までは開きません。");
            Assert.AreEqual(0, scenario.Count(PanelState));
        }
        finally { release.Set(); }
        await start;
        Assert.IsTrue(scenario.Panel.ShowSeekBar);
        Assert.IsFalse(scenario.IsClosed);
        Assert.AreEqual(1, scenario.Count(PanelState));
        Assert.AreEqual(scenario.Panel.PlayerPanelState, scenario.Settings.PlayerPanelState, "利用者の開閉と同じ保存値を変えます。");
        Assert.AreEqual(view, scenario.Settings.PlayerPanelExpandedView, "拡大時の表示は変えません。");
    }

    /// <summary>D2: 開始に失敗して条件を一度も満たさなければ開きません。</summary>
    [TestMethod]
    public async Task FailedStartNeverOpensThePanel()
    {
        await using var scenario = new AutoToggleScenario(autoToggle: true, beforeStart: _ => throw new InvalidOperationException("開始失敗"));
        await scenario.StartAsync(0);
        Assert.IsNull(scenario.Panel.NowPlayingChart);
        Assert.IsTrue(scenario.IsClosed);
        Assert.AreEqual(0, scenario.Count(PanelState));
    }

    /// <summary>
    /// D3: 一時停止と再開、シーク、次曲への送り、同じ曲の再始動、再生中の別の行の起動では閉じず、
    /// 曲の切替でシークバーの条件が一時的に外れても開き直しの通知を出しません。
    /// </summary>
    [TestMethod]
    public async Task PlaybackOperationsInsideTheSequenceNeverChangeThePanel()
    {
        await using var scenario = new AutoToggleScenario(autoToggle: true);
        await scenario.StartAsync(0);
        Assert.AreEqual(1, scenario.Count(PanelState));

        scenario.Panel.TogglePause();
        Assert.IsTrue(scenario.Panel.IsPaused);
        scenario.Panel.CurrentlyPlayingTime = TimeSpan.FromSeconds(10);
        scenario.Panel.CurrentlyPlayingTime = TimeSpan.FromSeconds(20);
        scenario.Panel.TogglePause();
        scenario.Panel.RestartPlayingBmsFile();
        scenario.SetRows(0, 1);
        await scenario.Panel.Next();
        Assert.AreEqual(scenario.Charts[1].Path, scenario.Panel.NowPlayingChart?.Path);
        await scenario.StartAsync(2);

        Assert.AreEqual(0, scenario.Dialogs.PlaybackFailureNotificationCount, scenario.Dialogs.LastPlaybackFailure?.ToString());
        Assert.IsFalse(scenario.IsClosed);
        Assert.AreEqual(1, scenario.Count(PanelState), "一続きの間の開閉の変化は開く一回だけです。");
    }

    /// <summary>D3: 自然終了から連続再生で次曲へ進んでも閉じず、開き直しの通知も出しません。</summary>
    [TestMethod]
    public async Task ContinuousPlaybackAfterNaturalEndKeepsThePanelOpen()
    {
        await using var scenario = new AutoToggleScenario(autoToggle: true);
        await scenario.StartAsync(0);
        scenario.SetRows(0, 1);
        scenario.Players[0].End();
        await scenario.WaitUntilAsync(() => scenario.Panel.NowPlayingChart?.Path == scenario.Charts[1].Path && scenario.Panel.ShowSeekBar);
        Assert.IsFalse(scenario.IsClosed);
        Assert.AreEqual(1, scenario.Count(PanelState));
    }

    /// <summary>D4: 自動で開いた一続きが明示的な停止で終わると閉じ、次の一続きでは再び自動で開きます。</summary>
    [TestMethod]
    public async Task ExplicitStopClosesAnAutoOpenedPanelAndTheNextSequenceOpensAgain()
    {
        await using var scenario = new AutoToggleScenario(autoToggle: true);
        await scenario.StartAsync(0);
        await scenario.Panel.StopPlayback();
        Assert.IsTrue(scenario.IsClosed);
        Assert.AreEqual(2, scenario.Count(PanelState));
        await scenario.StartAsync(1);
        Assert.IsFalse(scenario.IsClosed);
        Assert.AreEqual(3, scenario.Count(PanelState));
    }

    /// <summary>D4: 継続しない自然終了（単曲再生）で終わっても閉じます。</summary>
    [TestMethod]
    public async Task NaturalEndWithoutContinuationClosesAnAutoOpenedPanel()
    {
        await using var scenario = new AutoToggleScenario(autoToggle: true);
        scenario.Settings.SinglePlay = true;
        await scenario.StartAsync(0);
        Assert.IsFalse(scenario.IsClosed);
        scenario.Players[0].End();
        await scenario.WaitUntilAsync(() => scenario.Panel.NowPlayingChart is null && scenario.IsClosed);
        Assert.AreEqual(2, scenario.Count(PanelState));
    }

    /// <summary>D5: 開始時に開いていたパネルは、一続きが終わっても閉じません。</summary>
    [TestMethod]
    public async Task PanelThatWasOpenAtTheStartStaysOpenAtTheEnd()
    {
        await using var scenario = new AutoToggleScenario(autoToggle: true, state: PlayerPanelState.TITLE_LARGE);
        await scenario.StartAsync(0);
        await scenario.Panel.StopPlayback();
        Assert.IsFalse(scenario.IsClosed);
        Assert.AreEqual(0, scenario.Count(PanelState));
    }

    /// <summary>D6: 自動で開いた後に利用者が閉じて開き直すと、終端でも閉じません。</summary>
    [TestMethod]
    public async Task ClosingAndReopeningByTheUserKeepsThePanelOpenAtTheEnd()
    {
        await using var scenario = new AutoToggleScenario(autoToggle: true);
        await scenario.StartAsync(0);
        scenario.Panel.ToggleCompactPanel();
        scenario.Panel.ToggleCompactPanel();
        await scenario.Panel.StopPlayback();
        Assert.IsFalse(scenario.IsClosed);
    }

    /// <summary>D6: 自動で開く前に利用者が開いた場合も、終端で閉じません。</summary>
    [TestMethod]
    public async Task PanelOpenedByTheUserBeforeTheAutomaticOpenStaysOpenAtTheEnd()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new ManualResetEventSlim();
        await using var scenario = new AutoToggleScenario(autoToggle: true, beforeStart: _ =>
        {
            entered.TrySetResult();
            release.Wait();
        });
        Task start = scenario.StartAsync(0);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            scenario.Panel.ToggleCompactPanel();
        }
        finally { release.Set(); }
        await start;
        await scenario.Panel.StopPlayback();
        Assert.IsFalse(scenario.IsClosed);
    }

    /// <summary>D6: 自動で開いた後に利用者が閉じると、その後の曲の切替で開き直さず、次の一続きでは再び自動で開きます。</summary>
    [TestMethod]
    public async Task UserCloseWinsForTheRestOfTheSequenceOnly()
    {
        await using var scenario = new AutoToggleScenario(autoToggle: true);
        await scenario.StartAsync(0);
        scenario.Panel.ToggleCompactPanel();
        Assert.IsTrue(scenario.IsClosed);
        int changes = scenario.Count(PanelState);
        await scenario.StartAsync(1);
        Assert.IsTrue(scenario.IsClosed, "同じ一続きの曲の切替で開き直しません。");
        Assert.AreEqual(changes, scenario.Count(PanelState));
        await scenario.Panel.StopPlayback();
        Assert.AreEqual(changes, scenario.Count(PanelState));
        await scenario.StartAsync(2);
        Assert.IsFalse(scenario.IsClosed, "次の一続きでは再び自動で開きます。");
    }

    /// <summary>D7: 拡大時の表示の切替は開閉に当たらず、自動で開いた後に押しても終端で閉じます。</summary>
    [TestMethod]
    public async Task ExpandedViewToggleDoesNotCountAsAnOpenCloseOperation()
    {
        await using var scenario = new AutoToggleScenario(autoToggle: true);
        await scenario.StartAsync(0);
        scenario.Panel.ToggleExpandedView();
        await scenario.Panel.StopPlayback();
        Assert.IsTrue(scenario.IsClosed);
    }

    /// <summary>D8: 途中でオンにしてもその一続きでは開かず、途中でオフにすると終端で閉じません。</summary>
    [TestMethod]
    public async Task SettingChangesApplyFromTheNextSequence()
    {
        await using var scenario = new AutoToggleScenario(autoToggle: false);
        await scenario.StartAsync(0);
        scenario.Settings.AutoTogglePlayerPanel = true;
        await scenario.StartAsync(1);
        Assert.IsTrue(scenario.IsClosed, "途中でオンにしても、その一続きでは開きません。");
        await scenario.Panel.StopPlayback();

        await scenario.StartAsync(0);
        Assert.IsFalse(scenario.IsClosed);
        scenario.Settings.AutoTogglePlayerPanel = false;
        await scenario.Panel.StopPlayback();
        Assert.IsFalse(scenario.IsClosed, "途中でオフにすると、終端で閉じません。");
    }

    /// <summary>D9: 面を持たない外部方式（mBMplay）では、オンでも開きません。</summary>
    [TestMethod]
    public async Task ExternalPlayersAreOutsideTheAutomaticToggle()
    {
        await using var scenario = new AutoToggleScenario(autoToggle: true);
        string executable = scenario.Workspace.GetPath("external player.exe");
        File.WriteAllBytes(executable, []);
        Assert.IsTrue(ExternalProgramArgumentTemplate.TryParse("{filePath}", out ExternalProgramArgumentTemplate template, out _));
        var starter = new RecordingExternalProgramStarter();
        var settings = new InMemoryPlaybackSettingsStore { PlayerPanelState = PlayerPanelState.TITLE_SMALL, AutoTogglePlayerPanel = true };
        var panel = new PlaybackPanelViewModel(new FakeBmsPlayer(), new ImmediatePlaybackUiDispatcher(),
            new MainChartListPlaybackQueue(scenario.Rows), settings, new FakePlaybackDialogService(), _ => { },
            new ChartFileOperationSynchronizer(), externalProgramLaunchGateway: starter.Gateway);
        var changes = new List<string?>();
        panel.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        try
        {
            panel.UseExternalProgramForNextPlayback(new ExternalPlaybackProgram(PlaybackPlayerKind.Mbmplay, executable, template, false));
            await panel.HandleTableRowActivation(0, scenario.Charts[0]);
            Assert.AreEqual(1, starter.Starts.Length);
            Assert.IsTrue(settings.PlayerPanelState.HasFlag(PlayerPanelState.TITLE_SMALL));
            Assert.IsFalse(changes.Contains(PanelState));
        }
        finally
        {
            panel.BeginShutdown();
            await panel.CloseForShutdown();
        }
    }

    /// <summary>D11: 自動で開いた一続きの途中で終了すると、閉じた状態を保存します。</summary>
    [TestMethod]
    public async Task ShutdownDuringAnAutoOpenedSequenceSavesTheClosedState()
    {
        await using var scenario = new AutoToggleScenario(autoToggle: true);
        await scenario.StartAsync(0);
        Assert.IsFalse(scenario.IsClosed);
        scenario.Panel.BeginShutdown();
        Assert.IsTrue(scenario.Settings.PlayerPanelState.HasFlag(PlayerPanelState.TITLE_SMALL));
    }

    /// <summary>D11: 利用者が開いたパネルは、終了しても開いた状態のまま保存します。</summary>
    [TestMethod]
    public async Task ShutdownKeepsAPanelThatTheUserOwns()
    {
        await using var scenario = new AutoToggleScenario(autoToggle: true, state: PlayerPanelState.TITLE_LARGE);
        await scenario.StartAsync(0);
        scenario.Panel.BeginShutdown();
        Assert.IsFalse(scenario.Settings.PlayerPanelState.HasFlag(PlayerPanelState.TITLE_SMALL));
    }

    /// <summary>D12: 内蔵の一続きが外部方式への切替で終わり、同じ開始の面要求がパネルを開く場合は、開いた状態が最終結果です（要求が終端の前後どちらでも）。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task SurfaceRequestOfTheSameStartKeepsThePanelOpenWhenTheInternalSequenceEnds(bool requestBeforeEnd)
    {
        await using var scenario = new AutoToggleScenario(autoToggle: true);
        await scenario.StartAsync(0);
        Assert.IsFalse(scenario.IsClosed);
        if (requestBeforeEnd) { scenario.Panel.RequestExternalPlayerSurface(externalSurfaceAvailable: true); }
        await scenario.Panel.StopPlayback();
        if (!requestBeforeEnd) { scenario.Panel.RequestExternalPlayerSurface(externalSurfaceAvailable: true); }
        Assert.IsFalse(scenario.IsClosed);
    }

    /// <summary>実際の内蔵プレイヤーと、ケース専用の一覧・保存先・通知を接続して一つの再生パネルを構成します。</summary>
    private sealed class AutoToggleScenario : IAsyncDisposable
    {
        private readonly List<string?> changes = [];
        private readonly Action<string>? beforeStart;

        internal AutoToggleScenario(bool autoToggle, PlayerPanelState state = PlayerPanelState.TITLE_SMALL, Action<string>? beforeStart = null)
        {
            this.beforeStart = beforeStart;
            Settings = new InMemoryPlaybackSettingsStore { PlayerPanelState = state, AutoTogglePlayerPanel = autoToggle };
            Charts = [.. Enumerable.Range(0, 3).Select(index =>
            {
                string path = Workspace.GetPath($"chart{index}.bms");
                File.WriteAllText(path, "#PLAYER 1\n#TITLE auto toggle\n#BPM 120\n#00011:00\n");
                return ChartTestValues.Empty() with { Path = path };
            })];
            Rows = new MainChartListViewModel { Rows = Charts.Cast<object>().ToList() };
            var runtime = new AudioContractFixture.RecordingAudioPlaybackRuntime([])
            {
                InitializeResult = AudioContractFixture.CreatePlaybackInitializationResult()
            };
            var player = new InternalBMSAutoPlayerSoundOnly(new RecordingPlayerSettingsGateway(), runtime, autoPlayerFactory: path =>
            {
                var created = new ControlledPlayer(path, TimeSpan.FromSeconds(120), () => this.beforeStart?.Invoke(path));
                lock (Players) { Players.Add(created); }
                return created;
            });
            Panel = new PlaybackPanelViewModel(player, new ImmediatePlaybackUiDispatcher(), new MainChartListPlaybackQueue(Rows),
                Settings, Dialogs, _ => { }, new ChartFileOperationSynchronizer());
            Panel.PropertyChanged += (_, e) => { lock (changes) { changes.Add(e.PropertyName); } };
        }

        internal TestWorkspace Workspace { get; } = TestWorkspace.Create(TestRunDirectory.RootDirectory);

        internal InMemoryPlaybackSettingsStore Settings { get; }

        internal ChartFile[] Charts { get; }

        internal MainChartListViewModel Rows { get; }

        internal PlaybackPanelViewModel Panel { get; }

        internal List<ControlledPlayer> Players { get; } = [];

        internal FakePlaybackDialogService Dialogs { get; } = new();

        internal bool IsClosed => Settings.PlayerPanelState.HasFlag(PlayerPanelState.TITLE_SMALL);

        internal int Count(string property)
        {
            lock (changes) { return changes.Count(name => name == property); }
        }

        /// <summary>
        /// 一覧を指定した曲だけにして、その行を起動します。次曲の先行準備は実音声資源を要するため、開始時の一覧は一曲にします。
        /// 前後送りと連続再生は、開始後に <see cref="SetRows"/> で次の候補を加えて確認します。
        /// </summary>
        internal Task StartAsync(int index)
        {
            SetRows(index);
            return Panel.ExecuteTableRowActivation(0, Charts[index]);
        }

        /// <summary>一覧を指定した曲の並びに替えます。</summary>
        internal void SetRows(params int[] indexes) =>
            Rows.Rows = indexes.Select(index => (object)Charts[index]).ToList();

        internal async Task WaitUntilAsync(Func<bool> condition)
        {
            var satisfied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void Check(object? sender, PropertyChangedEventArgs e)
            {
                if (condition()) { satisfied.TrySetResult(); }
            }
            Panel.PropertyChanged += Check;
            try
            {
                if (condition()) { return; }
                await satisfied.Task.WaitAsync(TimeSpan.FromSeconds(10));
            }
            finally { Panel.PropertyChanged -= Check; }
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                foreach (ControlledPlayer player in Players.ToArray()) { player.End(); }
                Panel.BeginShutdown();
                await Panel.CloseForShutdown();
            }
            finally { Workspace.Dispose(); }
        }
    }

    /// <summary>実内蔵プレイヤーが読み込む曲として、曲長を通知し、終了をケースから指示できる再生を提供します。</summary>
    private sealed class ControlledPlayer(string path, TimeSpan duration, Action beforeStart) : BMSAutoPlayer(new BMSFile(path))
    {
        private readonly TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override void LoadResources() => Duration = duration;

        public override Task Start()
        {
            beforeStart();
            return completion.Task;
        }

        /// <summary>自然終了として、この曲の再生を終えます。</summary>
        internal void End() => completion.TrySetResult();

        internal override void DisposeBeforeNextSong()
        {
            try { base.DisposeBeforeNextSong(); }
            finally { completion.TrySetResult(); }
        }

        protected override void Dispose(bool disposing)
        {
            try { base.Dispose(disposing); }
            finally
            {
                if (disposing) { completion.TrySetResult(); }
            }
        }
    }
}
