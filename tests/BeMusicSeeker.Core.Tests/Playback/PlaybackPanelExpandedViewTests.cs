using BeMusicSeeker.Models;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.ViewModels;
using static BeMusicSeeker.TestSupport.Components.PlaybackPanelTestSupport;

namespace BeMusicSeeker.Tests;

/// <summary>パネル拡大時の表示の保存・切替・実効状態の判定と、外部プレイヤーの面の要求がパネルを開く条件を確認します。</summary>
[TestClass]
public sealed class PlaybackPanelExpandedViewTests
{
    private static PlaybackPanelViewModel CreatePanel(Settings settings) =>
        new(new FakeBmsPlayer(), new ImmediatePlaybackUiDispatcher(), new MainChartListPlaybackQueue(new MainChartListViewModel()),
            new SettingsPlaybackSettingsStore(() => settings), new FakePlaybackDialogService(), _ => Assert.Fail("再生失敗"),
            new ChartFileOperationSynchronizer());

    /// <summary>B1: 切替のたびに二つの値が入れ替わり、即時に変更を通知し、保存後に再読込みでき、開閉の保存値は変えません。停止中・閉じている間でも切り替わります。</summary>
    [TestMethod]
    public async Task ToggleAlternatesImmediatelyAndPersistsWithoutChangingTheOpenState()
    {
        using var files = new SettingsFiles();
        Settings settings = TestSettingsFactory.OpenSettings(files.Path);
        settings.PlayerPanelState = PlayerPanelState.TITLE_SMALL;
        PlaybackPanelViewModel panel = CreatePanel(settings);
        var changes = new List<string?>();
        panel.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        Assert.AreEqual(PlayerPanelExpandedView.BMS_PLAYER, panel.PlayerPanelExpandedView);
        Assert.IsNull(panel.NowPlayingChart, "停止中です。");

        panel.ToggleExpandedView();
        Assert.AreEqual(PlayerPanelExpandedView.SOUND_ONLY, panel.PlayerPanelExpandedView);
        Assert.IsTrue(await settings.Deferred.FlushAsync());
        Assert.AreEqual(PlayerPanelExpandedView.SOUND_ONLY, TestSettingsFactory.OpenSettings(files.Path).PlayerPanelExpandedView);
        panel.ToggleExpandedView();
        Assert.IsTrue(await settings.Deferred.FlushAsync());
        Assert.AreEqual(PlayerPanelExpandedView.BMS_PLAYER, TestSettingsFactory.OpenSettings(files.Path).PlayerPanelExpandedView);

        Assert.AreEqual(2, changes.Count(name => name == nameof(PlaybackPanelViewModel.PlayerPanelExpandedView)));
        Assert.IsFalse(changes.Contains(nameof(PlaybackPanelViewModel.PlayerPanelState)));
        Assert.AreEqual(PlayerPanelState.TITLE_SMALL, panel.PlayerPanelState, "閉じたままです。");
    }

    /// <summary>B2: 設定ファイルが読取り専用でも切替と通知を保ち、媒体の復旧後に再試行できます。</summary>
    [TestMethod]
    public async Task SaveFailureKeepsTheSelectedViewForRetry()
    {
        using var files = new SettingsFiles();
        Settings settings = TestSettingsFactory.OpenSettings(files.Path);
        settings.Commit((nameof(Settings.uBMplayVolume), 42));
        PlaybackPanelViewModel panel = CreatePanel(settings);
        var changes = new List<string?>();
        panel.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        byte[] before = File.ReadAllBytes(files.Path);

        File.SetAttributes(files.Path, FileAttributes.ReadOnly);
        try
        {
            panel.ToggleExpandedView();
            Assert.IsFalse(await settings.Deferred.FlushAsync());
            Assert.IsTrue(settings.Deferred.HasFailure);
            Assert.AreEqual(PlayerPanelExpandedView.SOUND_ONLY, panel.PlayerPanelExpandedView);
            CollectionAssert.AreEqual(new[] { nameof(PlaybackPanelViewModel.PlayerPanelExpandedView) }, changes);
            CollectionAssert.AreEqual(before, File.ReadAllBytes(files.Path));
        }
        finally { File.SetAttributes(files.Path, FileAttributes.Normal); }

        Assert.IsTrue(await settings.Deferred.FlushAsync());
        Assert.AreEqual(PlayerPanelExpandedView.SOUND_ONLY, TestSettingsFactory.OpenSettings(files.Path).PlayerPanelExpandedView);
    }

    /// <summary>B3: 閉じている間は画像の小型表示、開いていれば拡大時の表示とプレイヤー面の有無で決まり、保存された要求は書き換えません。</summary>
    [TestMethod]
    [DataRow(PlayerPanelState.TITLE_SMALL, PlayerPanelExpandedView.BMS_PLAYER, true, PlayerPanelSurface.CompactImage)]
    [DataRow(PlayerPanelState.TITLE_SMALL, PlayerPanelExpandedView.SOUND_ONLY, true, PlayerPanelSurface.CompactImage)]
    [DataRow(PlayerPanelState.TITLE_SMALL, PlayerPanelExpandedView.BMS_PLAYER, false, PlayerPanelSurface.CompactImage)]
    [DataRow(PlayerPanelState.TITLE_LARGE, PlayerPanelExpandedView.BMS_PLAYER, true, PlayerPanelSurface.PlayerSurface)]
    [DataRow(PlayerPanelState.TITLE_LARGE, PlayerPanelExpandedView.BMS_PLAYER, false, PlayerPanelSurface.TitleImage)]
    [DataRow(PlayerPanelState.TITLE_LARGE, PlayerPanelExpandedView.SOUND_ONLY, true, PlayerPanelSurface.TitleImage)]
    [DataRow(PlayerPanelState.TITLE_LARGE, PlayerPanelExpandedView.SOUND_ONLY, false, PlayerPanelSurface.TitleImage)]
    [DataRow((PlayerPanelState)8, PlayerPanelExpandedView.BMS_PLAYER, true, PlayerPanelSurface.PlayerSurface)]
    [DataRow((PlayerPanelState)9, PlayerPanelExpandedView.BMS_PLAYER, true, PlayerPanelSurface.CompactImage)]
    public void EffectiveSurfaceFollowsTheSavedRequests(PlayerPanelState state, PlayerPanelExpandedView view, bool playerSurfaceAvailable, PlayerPanelSurface expected)
    {
        Assert.AreEqual(expected, PlayerPanelSurfaces.Resolve(state, view, playerSurfaceAvailable));
    }

    /// <summary>
    /// C1・C2: 外部プレイヤーの面を表示できて拡大時の表示が BMS_PLAYER のときだけ、面の要求が閉じたパネルを開き、拡大時の表示は変えません。
    /// 面を表示できないとき、SOUND_ONLY のときは閉じたままです。
    /// </summary>
    [TestMethod]
    [DataRow(PlayerPanelExpandedView.BMS_PLAYER, true, true)]
    [DataRow(PlayerPanelExpandedView.SOUND_ONLY, true, false)]
    [DataRow(PlayerPanelExpandedView.BMS_PLAYER, false, false)]
    public void SurfaceRequestOpensTheClosedPanelOnlyForAnAvailableSurfaceInBmsPlayerView(PlayerPanelExpandedView view, bool available, bool opens)
    {
        var settings = new InMemoryPlaybackSettingsStore { PlayerPanelState = PlayerPanelState.TITLE_SMALL, PlayerPanelExpandedView = view };
        var panel = new PlaybackPanelViewModel(new FakeBmsPlayer(), new ImmediatePlaybackUiDispatcher(),
            new MainChartListPlaybackQueue(new MainChartListViewModel()), settings, new FakePlaybackDialogService(),
            _ => Assert.Fail("再生失敗"), new ChartFileOperationSynchronizer());
        int panelStateChanges = 0;
        panel.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(PlaybackPanelViewModel.PlayerPanelState)) { panelStateChanges++; } };

        panel.RequestExternalPlayerSurface(available);
        panel.RequestExternalPlayerSurface(available);

        Assert.AreEqual(opens, !settings.PlayerPanelState.HasFlag(PlayerPanelState.TITLE_SMALL));
        Assert.AreEqual(opens ? 1 : 0, panelStateChanges, "開く一回だけ通知します。");
        Assert.AreEqual(view, settings.PlayerPanelExpandedView, "拡大時の表示は変えません。");
    }
}
