using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views;

namespace BeMusicSeeker.ManualImages;

/// <summary>共通の合成曲とプレイリストで、一覧・ダイアログ・プレイログを撮影します。</summary>
internal static partial class PlaylistScenes
{
    private static readonly DateTime Updated = new(2025, 8, 17, 9, 0, 0, DateTimeKind.Utc);
    private static readonly string[] Folders = ["Beginner", "Normal", "Hyper", "Another"];
    private static readonly SampleChart[] Charts =
    [
        new("Alpenglow", "Nacre", 2, 0, 540, ClearType.FC, RankType.AAA, 96),
        new("City in the Clouds", "Mosslight", 2, 0, 618, ClearType.HARD, RankType.AA, 87),
        new("Paper Comet", "Sora Lane", 3, 0, 696, ClearType.CLEAR, RankType.A, 81),
        new("Quiet Signal", "Field Unit", 3, 0, 742, ClearType.NO_PLAY, RankType.INVALID, 0),
        new("Glass Current", "Aster Field", 4, 1, 836, ClearType.FC, RankType.AAA, 93),
        new("Aurora Relay", "Mira Vale", 5, 1, 962, ClearType.HARD, RankType.AA, 86),
        new("Harbor Lights", "North Quay", 5, 1, 1034, ClearType.EASY, RankType.A, 79),
        new("Silver Meridian", "Lumen Drift", 6, 1, 1120, ClearType.NO_SONG, RankType.INVALID, 0),
        new("Frostline Express", "Juniper Static", 7, 2, 1275, ClearType.HARD, RankType.AAA, 91),
        new("After the Rain", "Nacre", 7, 2, 1328, ClearType.HARD, RankType.AA, 87),
        new("Tidal Circuit", "Field Unit", 8, 2, 1480, ClearType.CLEAR, RankType.A, 80),
        new("Lantern District", "Kite Harbour", 9, 2, 1534, ClearType.FAILED, RankType.B, 71),
        new("Orbit Bloom", "Mira Vale", 10, 3, 1610, ClearType.EASY, RankType.A, 78),
        new("Velvet Horizon", "North Quay", 10, 3, 1732, ClearType.FAILED, RankType.B, 70),
        new("Midnight Atlas", "Sora Lane", 11, 3, 1875, ClearType.NO_PLAY, RankType.INVALID, 0),
        new("Blue Hour Echo", "Aster Field", 12, 3, 2048, ClearType.NO_SONG, RankType.INVALID, 0)
    ];

    /// <summary>撮影対象の一覧と8場面の表示操作を、共有STA上で実行します。</summary>
    internal static void Run(ManualCapture capture)
    {
        var output = new CustomFolderOutputSettingsSnapshot
        {
            OperationModeLR2DB = true,
            LR2RootPath = @"C:\Games\LR2",
            LR2CustomFolderOutputBaseDir = @"C:\BMS\Custom Folders",
            LR2CustomFolderAdditionalOutputBaseDirs = CustomFolderOutputBaseRegistry.SerializeBaseDirectories([@"C:\BMS\Practice Tables"])
        };
        BMSTable[] playlists =
        [
            CreatePlaylist(1, "Nightfall Collection", "NW", "nightfall", 0, Charts.Length),
            CreatePlaylist(2, "First Light", "FL", "first-light", 0, 4),
            CreatePlaylist(3, "Evening Practice", "EP", "evening", 4, 8),
            CreatePlaylist(4, "Coastal Routes", "CR", "coastal", 2, 8),
            CreatePlaylist(5, "Midnight Challenge", "MC", "midnight", 8, 8)
        ];
        CapturePlaylistLists(capture, playlists, output);
        CaptureHistory(capture, playlists);
        CaptureDialogs(capture, playlists, output);
    }

    private static BMSTable CreatePlaylist(int id, string name, string symbol, string slug, int start, int count)
    {
        var table = new BMSTable
        {
            playlist_id = id,
            name = name,
            symbol = symbol,
            Page_url = new Uri($"https://tables.example/{slug}/"),
            Header_url = new Uri($"https://tables.example/{slug}/header.json"),
            Data_url = new Uri($"https://tables.example/{slug}/charts.json"),
            last_update = Updated.AddDays(-(id - 1) * 4),
            bmt_sort = id,
            is_bmt_output = true,
            is_external_sync = id is 3 or 4,
            folder_sort_key = LR2SongDBExtended.playlist.CustomFolderSortType.LEVEL,
            folder_sort_ascending = true,
            Folder_order = Folders,
            output_dir = name,
            entries = Enumerable.Range(start, count).Select(index => new BMSTableEntry
            {
                playlist_id = id,
                md5 = Hash(index),
                title = Charts[index].Title,
                artist = Charts[index].Artist,
                folder = Folders[Charts[index].Folder],
                level = Charts[index].Level,
                Url = index is 7 or 15 ? new Uri($"https://charts.example/{index + 1}/") : null
            }).ToArray()
        };
        return table;
    }

    private static void CapturePlaylistLists(ManualCapture capture, BMSTable[] playlists, CustomFolderOutputSettingsSnapshot output)
    {
        Settings settings = TestSettingsFactory.CreateIsolatedSettings(values => capture.ConfigureMainWindowPlacement(values, 1420, 620));
        capture.RunMainWindow(settings, (scope, viewModel, window) =>
        {
            var root = (TreeViewItem)window.FindName("treeViewItemPlaylist");
            root.ItemsSource = playlists;
            viewModel.PlaylistWorkspace.IsPlaylistTreeExpanded = true;
            capture.ShowMainWindow(scope, window);
            TestUiDispatcherHost.ProcessQueuedPresentation();

            root.IsSelected = true;
            PlaylistWorkspaceViewModel workspace = viewModel.PlaylistWorkspace;
            workspace.IsPlaylistSummaryMode = true;
            var columns = new PlaylistSummaryColumnSettings();
            columns.Name.Width = 174;
            columns.CompatPrefix.Width = 56;
            columns.Symbol.Width = 58;
            columns.IsExternalSync.Width = 55;
            columns.TotalCharts.Width = 58;
            columns.OwnedCharts.Width = 64;
            columns.MissingCharts.Width = 64;
            ((CustomTableView)window.FindName("customTablePlaylistSummary")).PlaylistSummaryColumnsSettings = columns;
            PlaylistSummaryRow[] summaries = playlists.Select(table =>
            {
                int owned = table.entries.Count(entry => Charts.Single(chart => chart.Title == entry.title).Clear != ClearType.NO_SONG);
                var row = new PlaylistSummaryRow
                {
                    TableRef = table,
                    TotalCharts = table.entries.Count,
                    OwnedCharts = owned,
                    MissingCharts = table.entries.Count - owned,
                    OwnedRatio = owned * 100d / table.entries.Count,
                    SyncStatus = table.is_external_sync
                        ? PlaylistSyncStatusMapper.Create(
                            PlaylistSyncAttemptResult.CreateSuccess(table, table, table.Page_url, updated: table.playlist_id == 4), Updated)
                        : PlaylistSyncStatusMapper.CreateNone()
                };
                row.ApplySavedProperties(table, output);
                return row;
            }).ToArray();
            if (!workspace.TryApplyPlaylistSummary(new PlaylistSummaryApplyRequest
            { Rows = summaries, PresentationGeneration = workspace.BeginPlaylistSummaryPresentationGeneration() }))
            {
                throw new InvalidOperationException("プレイリストサマリーの表示行が採用されませんでした。");
            }
            SaveTable(capture, "playlist-summary", window, "customTablePlaylistSummary", summaries.Length);

            TreeViewItem tableNode = root.ItemContainerGenerator.ContainerFromIndex(0) as TreeViewItem
                ?? throw new InvalidOperationException("プレイリストツリーに見本の表が表示されていません。");
            tableNode.IsExpanded = true;
            tableNode.IsSelected = true;
            TestUiDispatcherHost.ProcessQueuedPresentation();
            workspace.IsPlaylistSummaryMode = false;
            workspace.IsPlaylistDetailViewActive = true;
            viewModel.MainChartList.SetOperationContext(MainViewUpdateMode.PlaylistFilterSelected);
            PlaylistDetailRow[] rows = playlists[0].entries.Select((entry, index) => new PlaylistDetailSourceRow(
                entry, Charts[index].Clear == ClearType.NO_SONG ? null : CreateChart(index), entryOrder: index).CreateViewRow()).ToArray();
            viewModel.MainChartList.ApplyRows(new MainChartListRowsApplyRequest
            {
                Rows = rows,
                ColumnsSettings = new CustomTableColumnSettings(CustomTableColumnSettings.ViewKind.PLAYLIST),
                SelectionPolicy = MainChartListSelectionPolicy.Reset,
                Summary = MainChartListSummaryUpdate.NormalRows(rows),
                Stopwatch = Stopwatch.StartNew()
            });
            SaveTable(capture, "playlist-detail", window, "customTableView", rows.Length);
        });
    }

    private static void CaptureHistory(ManualCapture capture, BMSTable[] playlists)
    {
        Settings settings = TestSettingsFactory.CreateIsolatedSettings(values => capture.ConfigureMainWindowPlacement(values, 1420, 620));
        capture.RunMainWindow(settings, (scope, viewModel, window) =>
        {
            int[] chartOrder = [8, 13, 8, 6, 9, 4, 1, 2, 8, 10, 8, 5];
            Lr2PlayHistoryRecord[] records = chartOrder.Select((chartIndex, index) =>
            {
                SampleChart chart = Charts[chartIndex];
                return new Lr2PlayHistoryRecord
                {
                    history_id = 12 - index,
                    hash = Hash(chartIndex),
                    played_at = new DateTimeOffset(2025, 8, 17 - index / 4, 11, 48 - index * 3, 0, TimeSpan.Zero).ToUnixTimeSeconds(),
                    finalized = 1,
                    score_write_type = "update",
                    old_playcount = chartOrder.Skip(index + 1).Count(value => value == chartIndex),
                    new_playcount = chartOrder.Skip(index).Count(value => value == chartIndex),
                    playcount_delta = 1,
                    old_clear = chartIndex == 8 ? index switch { > 8 => 0, 8 => 3, _ => 4 } : 0,
                    new_clear = chartIndex == 8 ? (index > 8 ? 3 : 4) : index % 3 + 2,
                    new_exscore = chart.Notes * (172 - index * 4) / 100,
                    new_totalnotes = chart.Notes,
                    new_maxcombo = chart.Notes - 40 - index * 17,
                    new_minbp = 12 + index * 4,
                    new_op_best = 0,
                    playtime_delta = 97 + index * 7,
                    judge_delta = chart.Notes
                };
            }).ToArray();
            ChartFile[] charts = Enumerable.Range(0, Charts.Length).Select(CreateChart).ToArray();
            PlayHistoryProjectionIndex projection = PlayHistoryCatalogTestSupport.Create(charts,
                charts.ToDictionary(chart => chart.Md5, chart => chart.Sha256, StringComparer.Ordinal));
            var raw = new Lr2PlayHistoryReadResult(PlayHistorySourceProfile.Lr2("score.db"), records, [], Lr2PlayHistorySchemaStatus.Installed);
            capture.ShowMainWindow(scope, window);
            TestUiDispatcherHost.ProcessQueuedPresentation();
            PlayHistoryWorkflowOwner history = viewModel.PlayHistory;
            history.RestoreDisplayTargetIdentity("playlist:1");
            history.ReplaceDisplayTargetCatalog(playlists, queueRefreshWhenSelectionChanges: false);
            history.BeginRequest(PlayHistoryPeriodRequest.All(), string.Empty, history.SelectedDisplayTargetIdentity, history.DisplayTargetRevision);
            var target = PlayHistoryDisplayTargetIndex.Create(history.SelectedDisplayTarget, playlists, ensureEntriesLoaded: null);
            PlayHistoryRow[] rows = PlayHistoryRow.ProjectLr2Rows(raw, projection).Rows
                .Select(row => target.TryApply(row, out PlayHistoryRow displayRow)
                    ? displayRow
                    : throw new InvalidOperationException($"見本の譜面 {row.Title} を表示対象のプレイリストで解決できません。"))
                .ToArray();
            history.PresentationState.SetSummaryCards(PlayHistoryPresentationState.CreateSummaryCards(
                PlayHistoryPeriodSummary.FromRows(rows), PlayHistoryProvider.Lr2));
            history.PresentationState.SetArchivePeriodTree(PlayHistoryPeriodTreeItem.BuildArchiveTree(records.Select(record => record.played_at), TimeZoneInfo.Local));
            var summaryBar = (Border)window.FindName("playHistorySummaryBar");
            var cards = (ItemsControl)summaryBar.Child;
            cards.GetBindingExpression(ItemsControl.ItemsSourceProperty)?.UpdateTarget();
            var historyRoot = (TreeViewItem)window.FindName("treeViewItemPlayHistory");
            var playlistRoot = (TreeViewItem)window.FindName("treeViewItemPlaylist");
            playlistRoot.ItemsSource = playlists;
            viewModel.PlaylistWorkspace.IsPlaylistTreeExpanded = true;
            ((Grid)window.FindName("gridTreePane")).RowDefinitions[0].Height = new GridLength(132);
            var tree = (TreeView)window.FindName("treeView");
            tree.Items.OfType<TreeViewItem>().Single(item => Equals(item.Header, Resources.Maintenance)).IsExpanded = false;
            historyRoot.IsSelected = true;
            historyRoot.BringIntoView();
            TreeViewItem archive = historyRoot.Items.OfType<TreeViewItem>()
                .Single(item => Equals(item.Header, Resources.Play_history_period_archive));
            archive.GetBindingExpression(ItemsControl.ItemsSourceProperty)?.UpdateTarget();
            archive.IsExpanded = true;
            window.UpdateLayout();
            if (archive.ItemContainerGenerator.ContainerFromIndex(0) is TreeViewItem year)
            {
                year.IsExpanded = true;
            }
            var columns = new CustomTableColumnSettings(CustomTableColumnSettings.ViewKind.PLAY_HISTORY);
            columns.Folder.Width = 120;
            viewModel.MainChartList.SetOperationContext(MainViewUpdateMode.PlayHistorySelected);
            viewModel.MainChartList.ApplyRows(new MainChartListRowsApplyRequest
            {
                Rows = rows,
                ColumnsSettings = columns,
                SelectionPolicy = MainChartListSelectionPolicy.Reset,
                Summary = MainChartListSummaryUpdate.Explicit(string.Empty),
                Stopwatch = Stopwatch.StartNew()
            });
            TestUiDispatcherHost.ProcessQueuedPresentation();
            if (!summaryBar.IsVisible || cards.Items.Count == 0 || archive.Items.Count == 0 || !historyRoot.IsSelected)
            {
                throw new InvalidOperationException("プレイログの集計が表示されていません。");
            }
            SaveTable(capture, "play-history", window, "customTableView", rows.Length);
        });
    }

    private static void SaveTable(ManualCapture capture, string id, MainWindow window, string tableName, int expectedRows)
    {
        TestUiDispatcherHost.ProcessQueuedPresentation();
        window.UpdateLayout();
        var table = (CustomTableView)window.FindName(tableName);
        int? rowCount = table.ItemsSource?.Cast<object>().Count();
        int columnCount = table.VisibleColumns.Count();
        bool unrelatedActionsVisible = new[] { "pendingInstallOperationBar", "duplicateCandidateOperationBar", "audioDuplicateCandidateOperationBar" }
            .Any(name => ((FrameworkElement)window.FindName(name)).IsVisible);
        if (!table.IsVisible || expectedRows <= 0 || rowCount != expectedRows || columnCount == 0 || unrelatedActionsVisible)
        {
            throw new InvalidOperationException($"{id}: {expectedRows} 行を配置できませんでした (表示={table.IsVisible}, 行={rowCount}, 列={columnCount})。");
        }
        capture.Save(id, window);
    }

    private static ChartFile CreateChart(int index)
    {
        SampleChart sample = Charts[index];
        ChartScoreSnapshot score = sample.Percent == 0
            ? new ChartScoreSnapshot(sample.Clear)
            : new ChartScoreSnapshot(sample.Clear, sample.Rank, sample.ExScore, sample.Percent,
                sample.Percent / 100d, sample.Notes, 15 + index * 2, sample.Notes - 38 - index * 9);
        return new ChartFile(ChartFileKind.Bms, $@"C:\BMS\{sample.Title}\chart.bms", Hash(index),
            (index + 100).ToString("x64", CultureInfo.InvariantCulture), sample.Title, sample.Title, sample.Artist,
            "Electronic", sample.Title, string.Empty, sample.Level.ToString(CultureInfo.InvariantCulture),
            sample.Level, mode: 7, chartInfo: null, wavHealth: 100, bgaHealth: 100, score: score);
    }

    private static string Hash(int index) => (index + 100).ToString("x32", CultureInfo.InvariantCulture);

    private sealed record SampleChart(string Title, string Artist, int Level, int Folder, int Notes, ClearType Clear, RankType Rank, int Percent)
    {
        internal int ExScore => Notes * 2 * Percent / 100;
    }
}
