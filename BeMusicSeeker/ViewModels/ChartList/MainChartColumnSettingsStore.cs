using System;
using System.Collections.Generic;
using BeMusicSeeker.Models;
using BeMusicSeeker.Properties;

namespace BeMusicSeeker.ViewModels;

internal interface IMainChartColumnSettingsStore
{
    CustomTableColumnSettings GetMain(CustomTableColumnSettings.ViewKind viewKind, bool reset);

    bool IsMainReady(CustomTableColumnSettings.ViewKind viewKind);

    PlaylistSummaryColumnSettings GetPlaylistSummary(bool ensureCompatibility);

    PlaylistSummaryColumnSettings ResetPlaylistSummary();
}

internal sealed class SettingsMainChartColumnSettingsStore : IMainChartColumnSettingsStore
{
    private const string PlaylistSummarySettingName = nameof(Settings.PlaylistSummaryColumnsSettings);

    private readonly Func<Settings> settingsProvider;

    internal SettingsMainChartColumnSettingsStore(Func<Settings> settingsProvider)
    {
        this.settingsProvider = settingsProvider
            ?? throw new ArgumentNullException(nameof(settingsProvider));
    }

    /// <summary>表示先の列設定を取得し、明示的な初期化と表示上の実変更を遅延保存へ渡します。</summary>
    public CustomTableColumnSettings GetMain(CustomTableColumnSettings.ViewKind viewKind, bool reset)
    {
        if (GetMainSettingName(viewKind) is not { } name)
        {
            return new CustomTableColumnSettings(viewKind);
        }

        Settings settings = settingsProvider();
        var columns = (CustomTableColumnSettings)settings[name];
        if (reset || columns == null)
        {
            columns = new CustomTableColumnSettings(viewKind);
            settings[name] = columns;
        }
        if (viewKind == CustomTableColumnSettings.ViewKind.PLAY_HISTORY)
        {
            columns.EnsurePlayHistoryColumnDefaults();
        }
        columns.LayoutChanged ??= () => MarkCurrentLayoutChanged(settings, name, columns);
        if (reset)
        {
            settings.MarkColumnChanged(name);
        }
        return columns;
    }

    public bool IsMainReady(CustomTableColumnSettings.ViewKind viewKind)
    {
        return GetMainSettingName(viewKind) is { } name && settingsProvider()[name] != null;
    }

    /// <summary>サマリー列を取得し、画面へ適用する場合は互換補完後の実変更を遅延保存へ渡します。</summary>
    public PlaylistSummaryColumnSettings GetPlaylistSummary(bool ensureCompatibility)
    {
        Settings settings = settingsProvider();
        PlaylistSummaryColumnSettings columns = settings.PlaylistSummaryColumnsSettings;
        if (ensureCompatibility)
        {
            columns ??= settings.PlaylistSummaryColumnsSettings = new PlaylistSummaryColumnSettings();
            PreparePlaylistSummary(settings, columns);
        }
        return columns;
    }

    /// <summary>明示的な初期化でサマリー列を置き換え、新しい列設定の遅延保存を要求します。</summary>
    public PlaylistSummaryColumnSettings ResetPlaylistSummary()
    {
        Settings settings = settingsProvider();
        var columns = new PlaylistSummaryColumnSettings();
        PreparePlaylistSummary(settings, columns);
        settings.PlaylistSummaryColumnsSettings = columns;
        settings.MarkColumnChanged(PlaylistSummarySettingName);
        return columns;
    }

    private static void PreparePlaylistSummary(Settings settings, PlaylistSummaryColumnSettings columns)
    {
        columns.EnsureCompatibility();
        columns.LayoutChanged ??= () => MarkCurrentLayoutChanged(settings, PlaylistSummarySettingName, columns);
    }

    private static void MarkCurrentLayoutChanged(Settings settings, string name, object columns)
    {
        // 初期化や表示更新で置き換えた列からの通知を、現行の設定の変更として扱わない。
        if (ReferenceEquals(settings[name], columns))
        {
            settings.MarkColumnChanged(name);
        }
    }

    private static string GetMainSettingName(CustomTableColumnSettings.ViewKind viewKind)
    {
        return viewKind switch
        {
            CustomTableColumnSettings.ViewKind.STANDARD => nameof(Settings.StandardCustomTableColumnSettings),
            CustomTableColumnSettings.ViewKind.UNREGISTERED => nameof(Settings.UnregisteredCustomTableColumnSettings),
            CustomTableColumnSettings.ViewKind.ZERO_NOTE => nameof(Settings.ZeroNoteCustomTableColumnSettings),
            CustomTableColumnSettings.ViewKind.PLAYLIST => nameof(Settings.PlaylistCustomTableColumnSettings),
            CustomTableColumnSettings.ViewKind.FULLSCAN => nameof(Settings.FullScanCustomTableColumnSettings),
            CustomTableColumnSettings.ViewKind.DUPLICATE => nameof(Settings.DuplicateCustomTableColumnSettings),
            CustomTableColumnSettings.ViewKind.ENCODING => nameof(Settings.EncodingCustomTableColumnSettings),
            CustomTableColumnSettings.ViewKind.INSTALL => nameof(Settings.InstallCustomTableColumnSettings),
            CustomTableColumnSettings.ViewKind.CHART_INFO_PARSE_ERROR => nameof(Settings.ChartInfoParseErrorCustomTableColumnSettings),
            CustomTableColumnSettings.ViewKind.PLAY_HISTORY => nameof(Settings.PlayHistoryCustomTableColumnSettings),
            _ => null
        };
    }
}

/// <summary>
/// Non-persisted column settings used by the parameterless test construction route.
/// Production composition always supplies <see cref="SettingsMainChartColumnSettingsStore"/>.
/// </summary>
internal sealed class InMemoryMainChartColumnSettingsStore : IMainChartColumnSettingsStore
{
    private readonly Dictionary<CustomTableColumnSettings.ViewKind, CustomTableColumnSettings> mainColumns = new();

    private PlaylistSummaryColumnSettings playlistSummaryColumns;

    public CustomTableColumnSettings GetMain(CustomTableColumnSettings.ViewKind viewKind, bool reset)
    {
        if (reset || !mainColumns.TryGetValue(viewKind, out CustomTableColumnSettings columns))
        {
            columns = new CustomTableColumnSettings(viewKind);
            mainColumns[viewKind] = columns;
        }
        if (viewKind == CustomTableColumnSettings.ViewKind.PLAY_HISTORY)
        {
            columns.EnsurePlayHistoryColumnDefaults();
        }
        return columns;
    }

    public bool IsMainReady(CustomTableColumnSettings.ViewKind viewKind)
    {
        return mainColumns.ContainsKey(viewKind);
    }

    public PlaylistSummaryColumnSettings GetPlaylistSummary(bool ensureCompatibility)
    {
        playlistSummaryColumns ??= new PlaylistSummaryColumnSettings();
        if (ensureCompatibility)
        {
            playlistSummaryColumns.EnsureCompatibility();
        }
        return playlistSummaryColumns;
    }

    public PlaylistSummaryColumnSettings ResetPlaylistSummary()
    {
        playlistSummaryColumns = new PlaylistSummaryColumnSettings();
        playlistSummaryColumns.EnsureCompatibility();
        return playlistSummaryColumns;
    }
}
