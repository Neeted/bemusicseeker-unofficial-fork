using System.Windows;
using System.Windows.Controls;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views;
using BeMusicSeeker.Views.Dialogs;

namespace BeMusicSeeker.ManualImages;

internal static partial class PlaylistScenes
{
    private static void CaptureDialogs(ManualCapture capture, BMSTable[] playlists, CustomFolderOutputSettingsSnapshot output)
    {
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            CaptureLampViewer(capture, scope, playlists[0]);
            CaptureImport(capture, scope, playlists[0]);
            CaptureProperties(capture, scope, playlists[0], output);
        });
    }

    private static void CaptureLampViewer(ManualCapture capture, TestWindowPresentationScope scope, BMSTable table)
    {
        PlaylistLampEntrySnapshot[] entries = Charts.Select((chart, index) => new PlaylistLampEntrySnapshot(
            Folders[chart.Folder], chart.Title, chart.Clear != ClearType.NO_SONG,
            md5: Hash(index), resolvedMd5: Hash(index))).ToArray();
        var scores = Charts.Select((chart, index) => (chart, index))
            .Where(item => item.chart.Percent > 0)
            .ToDictionary(
                item => Hash(item.index),
                item => new PlaylistLampScore(Hash(item.index), string.Empty, item.chart.Clear, item.chart.Rank,
                    item.chart.ExScore, item.chart.Notes, 3 + item.index),
                StringComparer.Ordinal);
        var snapshot = new PlaylistLampScoreSnapshot(ActiveScoreSource.Lr2, ScoreTableLoadStatus.Loaded,
            1, 1, Updated.AddDays(1), scores, null);
        const string playlistId = "1";
        var source = new LampSource(new PlaylistLampAggregationRequest(playlistId, Folders, entries, snapshot, Updated,
            historicalDateRange: new PlaylistLampHistoricalDateRange(Updated.AddDays(-2).Date, Updated.Date),
            historicalStatus: PlaylistLampHistoricalSnapshotStatus.Available));
        var session = new PlaylistLampViewerSession(playlistId, source);
        var model = new PlaylistLampViewerViewModel(playlistId, table.name, session, TestUiDispatcherHost.Dispatcher, _ => { });
        try
        {
            TestUiDispatcherHost.AwaitTaskOnDispatcher(model.StartAndWaitForPresentableAsync(), "playlist-lamps.initial");
            var owner = new Window { Content = new Grid(), Width = 400, Height = 280 };
            scope.ShowAndWaitForContentRendered(owner);
            var window = new PlaylistLampViewerWindow(owner, model) { Width = 1150, Height = 560 };
            scope.ShowAndWaitForContentRendered(window);
            if (model.FolderRows.Count != Folders.Length || model.FolderRows.Sum(row => row.Count) != Charts.Length)
            {
                throw new InvalidOperationException("ランプビューアのフォルダ別集計が表示されていません。");
            }
            capture.Save("playlist-lamps", window);
            window.Close();
            owner.Close();
        }
        finally
        {
            TestUiDispatcherHost.AwaitTaskOnDispatcher(model.DisposeAsync().AsTask(), "playlist-lamps.dispose");
        }
    }

    private static void CaptureImport(ManualCapture capture, TestWindowPresentationScope scope, BMSTable table)
    {
        using var model = new PlaylistImportDialogViewModel(_ => throw new InvalidOperationException("撮影中は取り込みを実行できません。"));
        bool japanese = capture.Culture.TwoLetterISOLanguageName == "ja";
        string single = japanese ? "7キー" : "7-Key";
        string doublePlay = japanese ? "14キー" : "14-Key";
        PlaylistImportCandidate[] candidates =
        [
            new(table.Page_url, table.name, table.symbol, single),
            new(new Uri("https://tables.example/skyline/"), "Skyline 7K", "SK", single),
            new(new Uri("https://tables.example/glassworks/"), "Glassworks Challenge", "GW", single),
            new(new Uri("https://tables.example/orbital/"), "Orbital Double", "OD", doublePlay),
            new(new Uri("https://tables.example/cascade/"), "Cascade DP", "CD", doublePlay)
        ];
        model.UpdateExisting([new PlaylistImportExistingTable(table.name, table.Page_url, table.Header_url)]);
        model.HideRegisteredUrls = false;
        model.HideSameNames = false;
        model.UpdateCatalog(candidates, PlaylistImportCatalogState.Loaded);
        foreach (PlaylistImportItem group in model.ExternalGroups)
        {
            group.IsExpanded = true;
        }
        model.SetSelected(candidates[1], true);
        model.SetSelected(candidates[3], true);
        var window = new PlaylistImportDialog(model, UndeclaredDialogs.Create());
        scope.ShowAndWaitForContentRendered(window);
        if (model.ExternalGroups.Sum(group => group.Children.Count) != candidates.Length || model.ExecutableCount != 2)
        {
            throw new InvalidOperationException("外部プレイリストの候補と選択済み一覧が表示されていません。");
        }
        capture.Save("playlist-import", window);
        window.Close();
    }

    private static void CaptureProperties(ManualCapture capture, TestWindowPresentationScope scope, BMSTable table,
        CustomFolderOutputSettingsSnapshot output)
    {
        IUiDialogService dialogs = UndeclaredDialogs.Create();
        var service = new PlaylistPropertySaveService(
            () => throw new InvalidOperationException("撮影中はプレイリストを保存できません。"),
            () => throw new InvalidOperationException("撮影中はライブラリを変更できません。"),
            () => throw new InvalidOperationException("撮影中は LR2 を操作できません。"),
            () => output);
        var values = new PlaylistPropertyValues
        {
            Name = table.name,
            Symbol = table.symbol,
            PageUrl = table.Page_url,
            HeaderUrl = table.Header_url,
            DataUrl = table.Data_url,
            IsExternalSync = table.is_external_sync,
            FolderOrder = [.. table.Folder_order],
            PersistedFolderOrder = [.. table.Folder_order],
            FolderSortKey = table.folder_sort_key,
            FolderSortAscending = table.folder_sort_ascending,
            EntryType = LR2SongDBExtended.playlist.EntryUnitType.File,
            IgnoreFolderOutput = LR2SongDBExtended.playlist.CustomFolderType.AlphabetFolder
                | LR2SongDBExtended.playlist.CustomFolderType.RandomFolder,
            OutputDirectory = table.output_dir
        };
        // 保存と再読込みを起こさず、実ダイアログが受け取る固定の編集スナップショットを使います。
        using var session = new PlaylistPropertyEditSession(null, table, false, output, values, []);
        using var model = new PlaylistPropertyDialogViewModel(service, session, dialogs);
        var window = new PlaylistPropertyDialog(model, dialogs);
        try
        {
            scope.ShowAndWaitForContentRendered(window);
            var tabs = (ScrollingTabControl)window.FindName("propertyNavigation");
            (string Id, string Page)[] pages =
            [
                ("playlist-properties-general", "generalPage"),
                ("playlist-properties-folder", "folderPage"),
                ("playlist-properties-custom", "customPage")
            ];
            for (int index = 0; index < pages.Length; index++)
            {
                (string id, string pageName) = pages[index];
                tabs.SelectedIndex = index;
                if (pageName == "folderPage")
                {
                    ((ListBox)window.FindName("foldersListBox")).SelectedIndex = 2;
                }
                TestUiDispatcherHost.ProcessQueuedPresentation();
                window.UpdateLayout();
                if (tabs.SelectedItem is not TabItem { IsEnabled: true, Content: FrameworkElement page }
                    || page.Name != pageName || !page.IsVisible)
                {
                    throw new InvalidOperationException($"{id}: プロパティの {pageName} タブを表示できませんでした。");
                }
                capture.Save(id, window);
            }
        }
        finally
        {
            window.CloseForOwnerShutdown();
        }
    }

    private sealed class LampSource(PlaylistLampAggregationRequest request) : IPlaylistLampViewerDataSource
    {
        public ValueTask<PlaylistLampAggregationRequest> CaptureAsync(PlaylistLampViewerQuery query, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(request);
        }
    }
}
