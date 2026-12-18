using System;
using System.Collections.Generic;
using System.Text.Json;
using BeMusicSeeker.Properties;
using Ribbit.BMS;

namespace BeMusicSeeker.Models;

/// <summary>
/// 再生機能の設定と、操作終端で保存する音量候補を提供します。
/// </summary>
internal interface IPlaybackSettingsStore
{
    PlayerPanelState PlayerPanelState { get; set; }

    /// <summary>保存済みの、パネルを開いたときの表示です。</summary>
    PlayerPanelExpandedView PlayerPanelExpandedView { get; }

    /// <summary>拡大時の表示だけを保存します。保存に失敗した場合は例外を投げ、確定値を変えません。</summary>
    void CommitPlayerPanelExpandedView(PlayerPanelExpandedView value);

    /// <summary>内蔵プレイヤーの再生の一続きに合わせて、パネルを自動で開閉するかどうかです。</summary>
    bool AutoTogglePlayerPanel { get; }

    bool RepeatPlay { get; set; }

    bool FolderSkipPlay { get; set; }

    bool SinglePlay { get; set; }

    bool UseExternalPanelImage { get; }

    string StagefilePath { get; }

    /// <summary>現在再生へ即時反映する音量候補です。保存済み設定の読取りには公開しません。</summary>
    int PlayerVolume { get; set; }

    /// <summary>内蔵のキー音へ即時反映する音量候補です。</summary>
    int KeyVolume { get; set; }

    /// <summary>内蔵のBGMへ即時反映する音量候補です。</summary>
    int BgmVolume { get; set; }

    /// <summary>変更した音量候補だけを保存します。失敗時も候補を破棄し、最新の確定音量へ戻します。</summary>
    void CommitVolumeAdjustments();

    /// <summary>内蔵再生の速度と音程を連動する、保存済みの設定です。</summary>
    bool LinkSpeedAndPitch { get; }

    /// <summary>連動の有効・無効だけを保存します。</summary>
    void CommitLinkSpeedAndPitch(bool value);

    /// <summary>保存済みの譜面と密度の設定を再生機能の初期化時に取得します。</summary>
    PlaybackViewerPreferences LoadViewerPreferences();

    /// <summary>譜面と密度の表示に関する設定だけを確定します。</summary>
    void CommitViewerPreferences(PlaybackViewerPreferences value);

    /// <summary>アプリの設定と共有する、次回の内蔵再生用BMS時計です。</summary>
    BmsPlaybackTimingMode BmsTimingMode { get; }

    /// <summary>BMS時計だけを保存します。</summary>
    void CommitBmsTimingMode(BmsPlaybackTimingMode value);
}

/// <summary>
/// 再生設定の確定値と、操作終端まで公開しない音量候補を再生機能へ接続します。
/// </summary>
internal sealed class SettingsPlaybackSettingsStore : IPlaybackSettingsStore
{
    private readonly Func<Settings> settingsProvider;
    private int? previewPlayerVolume;
    private int? previewKeyVolume;
    private int? previewBgmVolume;

    internal SettingsPlaybackSettingsStore(Func<Settings> settingsProvider)
    {
        this.settingsProvider = settingsProvider ?? throw new ArgumentNullException(nameof(settingsProvider));
    }

    private Settings Values => settingsProvider()
        ?? throw new InvalidOperationException("Playback settings provider returned null.");

    public PlayerPanelState PlayerPanelState
    {
        get => Values.PlayerPanelState;
        set => Values.PlayerPanelState = value;
    }

    /// <inheritdoc />
    public PlayerPanelExpandedView PlayerPanelExpandedView => Values.PlayerPanelExpandedView;

    /// <inheritdoc />
    public void CommitPlayerPanelExpandedView(PlayerPanelExpandedView value) =>
        Values.Commit((nameof(Settings.PlayerPanelExpandedView), value));

    /// <inheritdoc />
    public bool AutoTogglePlayerPanel => Values.AutoTogglePlayerPanel;

    public bool RepeatPlay
    {
        get => Values.RepeatPlayMode;
        set => Values.RepeatPlayMode = value;
    }

    public bool FolderSkipPlay
    {
        get => Values.FolderSkipPlayMode;
        set => Values.FolderSkipPlayMode = value;
    }

    public bool SinglePlay
    {
        get => Values.SinglePlayMode;
        set => Values.SinglePlayMode = value;
    }

    public bool UseExternalPanelImage => Values.UseExternalPanelImage;

    public string StagefilePath => Values.StagefilePath;

    /// <inheritdoc />
    public int PlayerVolume
    {
        get => previewPlayerVolume ?? Values.uBMplayVolume;
        set => previewPlayerVolume = value;
    }

    /// <inheritdoc />
    public int KeyVolume
    {
        get => previewKeyVolume ?? Values.InternalPlayerKeyVolume;
        set => previewKeyVolume = value;
    }

    /// <inheritdoc />
    public int BgmVolume
    {
        get => previewBgmVolume ?? Values.InternalPlayerBgmVolume;
        set => previewBgmVolume = value;
    }

    /// <inheritdoc />
    public bool LinkSpeedAndPitch => Values.InternalPlayerLinkSpeedAndPitch;

    /// <inheritdoc />
    public void CommitLinkSpeedAndPitch(bool value) =>
        Values.Commit((nameof(Settings.InternalPlayerLinkSpeedAndPitch), value));

    /// <inheritdoc />
    public PlaybackViewerPreferences LoadViewerPreferences()
    {
        string json = Values.PlaybackViewerPreferencesJson;
        if (string.IsNullOrEmpty(json)) { return PlaybackViewerPreferences.Default; }
        try
        {
            PlaybackViewerPreferences saved = JsonSerializer.Deserialize<PlaybackViewerPreferences>(json);
            return saved?.Skins is null
                ? PlaybackViewerPreferences.Default
                : saved.Normalize();
        }
        catch (JsonException)
        {
            return PlaybackViewerPreferences.Default;
        }
    }

    /// <inheritdoc />
    public void CommitViewerPreferences(PlaybackViewerPreferences value) =>
        Values.Commit((nameof(Settings.PlaybackViewerPreferencesJson), JsonSerializer.Serialize(value)));

    /// <inheritdoc />
    public BmsPlaybackTimingMode BmsTimingMode => Values.InternalBmsPlaybackTimingMode;

    /// <inheritdoc />
    public void CommitBmsTimingMode(BmsPlaybackTimingMode value) =>
        Values.Commit((nameof(Settings.InternalBmsPlaybackTimingMode), value));

    /// <inheritdoc />
    public void CommitVolumeAdjustments()
    {
        if (previewPlayerVolume == null && previewKeyVolume == null && previewBgmVolume == null) { return; }
        try
        {
            var changes = new List<(string Name, object Value)>(3);
            if (previewPlayerVolume is int master) { changes.Add((nameof(Settings.uBMplayVolume), master)); }
            if (previewKeyVolume is int key) { changes.Add((nameof(Settings.InternalPlayerKeyVolume), key)); }
            if (previewBgmVolume is int bgm) { changes.Add((nameof(Settings.InternalPlayerBgmVolume), bgm)); }
            Values.Commit(changes.ToArray());
        }
        finally
        {
            previewPlayerVolume = null;
            previewKeyVolume = null;
            previewBgmVolume = null;
        }
    }
}
