using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views;
using static BeMusicSeeker.ManualImages.ManualCapture;

namespace BeMusicSeeker.ManualImages;

/// <summary>ライブラリ一覧と、検索・再生・進捗・譜面診断の実画面を撮影します。</summary>
internal static class LibraryScenes
{
    private const string ExampleRoot = @"C:\BMS\Sample Library";
    private const string ExampleTitle = "Aurora Signal";
    private const string ExampleArtist = "Northline";
    private const string ExampleQuery = "artist:Northline";

    /// <summary>撮影用の譜面と設定を用意し、同じメイン画面で一覧と関連機能を順に表示します。</summary>
    internal static void Run(ManualCapture capture)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string chartPath = workspace.GetPath("aurora-signal.bms");
        File.WriteAllText(chartPath, $"""
            #PLAYER 1
            #TITLE {ExampleTitle}
            #ARTIST {ExampleArtist}
            #GENRE Melodic Trance
            #BPM 144
            #PLAYLEVEL 9
            #DIFFICULTY 3
            #STAGEFILE cover.png
            #WAV01 lead.wav
            #WAV02 spare.wav
            #00111:0103
            #WAV04 pulse.wav
            #BMP01 aurora.jpg
            #LNTYPE 1
            #00004:01
            #00114:00040004
            #00211:04000400
            #00215:00040004
            #00216:0400
            #00312:04000400
            #00314:00040004
            #00318:00000404
            #00316:04000004
            #00353:00040000
            #00411:0400040004000400
            #00412:0004000000040000
            #00414:0000000400000004
            #00415:04000004
            #00418:00040400
            #00419:0000000400000400
            #00416:04000400
            #00553:00000400
            #00515:04000400
            #00518:00040004
            #00516:0004
            #00611:04000400
            #00619:00040004
            #00714:0404
            #00816:04
            """);
        // 診断例の欠落・未使用・未定義を保ち、同じ譜面で実際に読める音と背景を用意する。
        DuplicateMergeAudioTestFiles.WriteWave(workspace.GetPath("pulse.wav"), 48000, 1, new float[480]);
        var background = new Uri("/BeMusicSeeker;component/Assets/Images/Playback/NeonViolet.jpg", UriKind.Relative);
        using (Stream source = Application.GetResourceStream(background).Stream)
        using (Stream destination = File.Create(workspace.GetPath("aurora.jpg")))
        {
            source.CopyTo(destination);
        }
        ChartFile[] charts = CreateCharts(chartPath);
        Settings settings = TestSettingsFactory.CreateIsolatedSettings(values =>
        {
            values.Lang = capture.Culture.Name;
            values.StartupSelectInstallPending = false;
            values.PlayerPanelState = PlayerPanelState.TITLE_SMALL;
            capture.ConfigureMainWindowPlacement(values, 1160, 740);
        });
        capture.RunMainWindow(settings,
            (scope, viewModel, window) => CaptureScenes(capture, scope, viewModel, window, charts, settings),
            allowStartupUiInteraction: true);
    }

    private static void CaptureScenes(ManualCapture capture, TestWindowPresentationScope scope,
        MainWindowViewModel viewModel, MainWindow window, ChartFile[] charts, Settings settings)
    {
        capture.ShowMainWindow(scope, window);
        WaitForLibrarySelection(Find<TreeViewItem>(window, "treeViewItemLibraryRoot"));

        CustomTableView table = Find<CustomTableView>(window, "customTableView");
        KeywordSearchEditor search = Find<KeywordSearchEditor>(window, "KeywordSearchEditor");
        PlaybackPanelView panel = Find<PlaybackPanelView>(window, "playbackPanelView");
        var columns = new CustomTableColumnSettings(CustomTableColumnSettings.ViewKind.STANDARD);
        // 一時ファイルの実パスは操作の対象確認にだけ使い、一覧では表示しない。
        columns.Path.Visibility = Visibility.Collapsed;
        viewModel.MainChartList.ColumnsSettings = columns;
        viewModel.MainChartList.PublishOperationContextChanged(
            viewModel.MainChartList.CommitOperationContextWithoutNotification(MainViewUpdateMode.FolderFilterSelected));

        ShowRows(viewModel, table, charts.Select(chart => LibraryChartRow.FromChartFile(chart)).ToArray());
        table.SetCurrentValue(CustomTableView.SelectedIndexProperty, 0);
        TestUiDispatcherHost.ProcessQueuedPresentation();
        Require(!Find<Border>(window, "pendingInstallOperationBar").IsVisible,
            "ライブラリ表示で保留パッケージの操作バーが表示されています。");
        capture.Save("overview", window);
        CaptureProgress(capture, viewModel, window);

        viewModel.ChartFilters.ApplySnapshotSilently(new ChartListFilterSnapshot(ExampleQuery, ChartModeFilter.All));
        LibraryChartRow[] matches = RegularChartListFilterService
            .ApplyKeywordFilter(charts.Select(chart => LibraryChartRow.FromChartFile(chart)), ExampleQuery)
            .OrderBy(row => row.Title, StringComparer.Ordinal)
            .ToArray();
        ShowRows(viewModel, table, matches);
        Require(matches.Length == 3 && search.InputTextBoxControl.Text == ExampleQuery,
            "検索欄と絞り込み結果が揃いません。");
        capture.Save("library-search", window);

        viewModel.ChartFilters.ApplySnapshotSilently(ChartListFilterSnapshot.Default);
        ShowRows(viewModel, table, charts.Select(chart => LibraryChartRow.FromChartFile(chart)).ToArray());
        table.SetCurrentValue(CustomTableView.SelectedIndexProperty, 0);
        CaptureContextMenu(capture, window, table);
        CaptureSearchSuggestions(capture, scope, window, viewModel, search);
        CapturePlayback(capture, viewModel.PlaybackPanel, panel, settings);
        CaptureChartProperties(capture, scope, charts[0]);
    }

    private static void CaptureProgress(ManualCapture capture, MainWindowViewModel viewModel, MainWindow window)
    {
        StartupProgressWorkflowOwner progress = viewModel.ProgressHub.StartupProgress;
        progress.ApplyPresentation(true, Resources.Statusbar_progress_reload_files,
            Resources.Statusbar_progress_phase_file_diff, 4, 7);
        TestUiDispatcherHost.ProcessQueuedPresentation();
        StatusBar status = Find<StatusBar>(window, "progressStatusBar");
        Require(VisualChildren<ProgressBar>(status).Any(bar => bar.IsVisible && bar.Value == 4 && bar.Maximum == 7),
            "ライブラリのリロード進捗を表示できません。");
        capture.Save("progress", window);
        progress.ApplyPresentation(false, string.Empty, string.Empty, 0, 0);
    }

    private static void WaitForLibrarySelection(TreeViewItem library)
    {
        if (library.IsSelected) { return; }
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        RoutedEventHandler selected = (_, _) => ready.TrySetResult();
        library.Selected += selected;
        try { TestUiDispatcherHost.AwaitPresentationOnDispatcher(ready.Task, "ライブラリの初期選択"); }
        finally { library.Selected -= selected; }
    }

    private static void CapturePlayback(ManualCapture capture, PlaybackPanelViewModel model, PlaybackPanelView panel, Settings settings)
    {
        var player = new InternalBMSAutoPlayerSoundOnly(new SettingsPlayerSettingsGateway(() => settings), new NullOutputPlaybackRuntime());
        model.PlayerPanelState = PlayerPanelState.TITLE_LARGE;
        ((ISettingsDialogPlaybackRuntimePort)model).UsePlayerForNextPlayback(() => player);
        try
        {
            TestUiDispatcherHost.AwaitTaskOnDispatcher(model.StartAtIndex(0), "見本譜面の再生開始");
            Require(model.IsPlaying && model.PlayerHeaderTitle == ExampleTitle, "選択した見本譜面の再生を開始できません。");
            WaitForPlaybackControls(panel);
            model.TogglePause();
            // #004 の中間に皿と鍵盤を配置し、ここをまたぐロングノートを両言語で同じ位置に写す。
            var position = TimeSpan.FromSeconds(7.5);
            model.CurrentlyPlayingTime = position;
            model.SeekPreviousMeasureCommand.Execute();
            model.SetLoopStartCommand.Execute();
            model.SeekNextMeasureCommand.Execute();
            model.SetLoopEndCommand.Execute();
            model.CurrentlyPlayingTime = position;
            model.IsPracticeLoopEnabled = true;
            Button settingsButton = Find<Button>(panel, "playerSettingsButton");
            settingsButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            // 一般的な1080 DIPの作業領域を想定し、共通操作と譜面設定をそれぞれ実際の配置から切り出す。
            // 開いた時点の上限は実行環境の作業領域で決まるため、作業領域の高さに当たる1080 DIPへそろえて画像を一定にする。
            Border settingsFrame = Find<Border>(panel, "playerSettingsContent");
            settingsFrame.SetCurrentValue(FrameworkElement.MaxHeightProperty, 1080d);
            Find<Slider>(panel, "playerBgmVolumeSlider").SetCurrentValue(RangeBase.ValueProperty, 0d);
            Find<Slider>(panel, "playerPlaybackSpeedSlider").SetCurrentValue(RangeBase.ValueProperty, 0.75d);
            TestUiDispatcherHost.ProcessQueuedPresentation();
            capture.Save("playback-audio-settings", settingsFrame, Find<StackPanel>(panel, "playerSettingsCommon"));
            PlaybackChartViewerSettingsEditor editor = Find<PlaybackChartViewerSettingsEditor>(panel, "viewerSettingsEditor");
            Find<ComboBox>(editor, "ViewerMode").SelectedIndex = (int)PlaybackChartViewerMode.Beat;
            Find<ComboBox>(editor, "SeekDisplay").SelectedIndex = 1;
            ScrollViewer menuScroll = Find<ScrollViewer>(panel, "playerSettingsScroll");
            menuScroll.ScrollToVerticalOffset(editor.TranslatePoint(new Point(), menuScroll).Y + menuScroll.VerticalOffset);
            TestUiDispatcherHost.ProcessQueuedPresentation();
            Require(Find<Popup>(panel, "playerSettingsPopup").IsOpen && model.ViewerPreferences.SeekDisplay == PlaybackViewerSeekDisplay.Density
                && model.ViewerPreferences.Chart.Mode == PlaybackChartViewerMode.Beat, "譜面設定の選択を表示できません。");
            capture.Save("playback-viewer-settings", settingsFrame, editor);
            settingsButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            BitmapSource frame = CapturePlaybackDrawing(panel);
            Require(model.IsPaused && model.IsPracticeLoopEnabled && model.LoopStart < position && position < model.LoopEnd
                && model.CurrentlyPlayingTime == position, "見本の反復区間内で一時停止できません。");
            // 反復範囲はパネルの外にある実ウィンドウの装飾層に描かれるため、パネルと同じ画像に含める。
            Slider slider = Find<Slider>(panel, "sliderPlayer");
            PlaybackLoopAdorner range = AdornerLayer.GetAdornerLayer(slider)?.GetAdorners(slider)?.OfType<PlaybackLoopAdorner>().Single()
                ?? throw new InvalidOperationException("シークバーの反復範囲が表示されていません。");
            capture.SavePlayback("playback-panel", panel, frame, null, (range, range.TranslatePoint(new Point(), panel)));

            PlaybackViewerPreferences preferences = model.ViewerPreferences;
            PlaybackChartViewerSurface chartSurface = Find<PlaybackChartViewerSurface>(panel, "chartViewerSurface");
            PlaybackSkinMode mode = PlaybackViewerSkins.For(chartSurface.Placement?.Mode ?? Ribbit.BMS.PlaybackLaneMode.Unsupported)
                ?? throw new InvalidOperationException("見本譜面のレーン種別がありません。");
            PlaybackViewerPreferences pose = preferences.WithSkin(mode, preferences.Skins[mode] with
            {
                ShowJudgmentText = true,
                ShowHitGlow = true,
                LiftDip = chartSurface.ActualHeight * 0.2,
            });
            model.CommitViewerPreferences(pose with { Chart = preferences.Chart with { Mode = PlaybackChartViewerMode.Game } });
            // #004 の中間で皿と複数の鍵が同時に鳴る。発光の途中を一時停止したまま写す。
            model.CurrentlyPlayingTime = position + TimeSpan.FromMilliseconds(48);
            frame = CapturePlaybackDrawing(panel);
            capture.SavePlayback("playback-hit-effects", panel, frame, Find<PlaybackChartViewerSurface>(panel, "chartViewerSurface"));
        }
        finally
        {
            TestUiDispatcherHost.AwaitTaskOnDispatcher(model.StopPlayback(), "見本譜面の再生停止");
        }
    }

    /// <summary>早戻し・早送りボタンが有効な表示になるまで待ちます。</summary>
    /// <remarks>
    /// 再生開始はワーカーから通知され、WPFはその値をContextIdleで束縛先へ反映します。
    /// Loadedまでを消化する <see cref="TestUiDispatcherHost.ProcessQueuedPresentation"/> では反映を待てません。
    /// </remarks>
    private static void WaitForPlaybackControls(PlaybackPanelView panel)
    {
        Button backward = Find<Button>(panel, "buttonBMSPlayerControlsFastBackwardButton");
        Button forward = Find<Button>(panel, "buttonBMSPlayerControlsFastForwardButton");
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        DependencyPropertyChangedEventHandler changed = (_, _) => CompleteWhenEnabled();
        backward.IsEnabledChanged += changed;
        forward.IsEnabledChanged += changed;
        try
        {
            CompleteWhenEnabled();
            TestUiDispatcherHost.AwaitPresentationOnDispatcher(ready.Task, "早戻し・早送りボタンの有効化");
        }
        finally
        {
            backward.IsEnabledChanged -= changed;
            forward.IsEnabledChanged -= changed;
        }

        void CompleteWhenEnabled()
        {
            if (backward.IsEnabled && forward.IsEnabled) { ready.TrySetResult(); }
        }
    }

    private static BitmapSource CapturePlaybackDrawing(PlaybackPanelView panel)
    {
        PlaybackChartViewerSurface chart = Find<PlaybackChartViewerSurface>(panel, "chartViewerSurface");
        PlaybackChartViewerDensitySurface density = Find<PlaybackChartViewerDensitySurface>(panel, "viewerDensitySurface");
        FrameworkElement bga = Find<FrameworkElement>(panel, "viewerBgaSurface");
        FrameworkElement host = Find<FrameworkElement>(panel, "gridInternalPlayerHost");
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler rendering = (_, _) =>
        {
            if (!DependencyPropertyHelper.GetValueSource(panel, FrameworkElement.HeightProperty).IsAnimated
                && chart.IsVisible && chart.Data is { IsSupported: true }
                && density.IsVisible && density.Data is not null && VisualTreeHelper.GetDrawing(density) is { Bounds.IsEmpty: false }
                && bga.IsVisible && bga.ActualWidth > 0)
            {
                completed.TrySetResult();
            }
        };
        CompositionTarget.Rendering += rendering;
        try { TestUiDispatcherHost.AwaitPresentationOnDispatcher(completed.Task, "見本譜面・密度・背景画像の描画"); }
        finally { CompositionTarget.Rendering -= rendering; }

        using var cancellation = new CancellationTokenSource();
        Task<BitmapSource> capture = ReadBgaAsync(cancellation.Token);
        try
        {
            TestUiDispatcherHost.AwaitPresentationOnDispatcher(capture, "再生面の譜面と見本BGAの提示");
            return capture.Result;
        }
        finally { cancellation.Cancel(); }

        async Task<BitmapSource> ReadBgaAsync(CancellationToken token)
        {
            while (true)
            {
                BitmapSource image = await panel.CaptureViewerFrameAsync().WaitAsync(token);
                Point center = bga.TranslatePoint(new Point(bga.ActualWidth / 2, bga.ActualHeight / 2), host);
                int x = (int)(center.X * image.PixelWidth / host.ActualWidth);
                int y = (int)(center.Y * image.PixelHeight / host.ActualHeight);
                byte[] pixel = new byte[4];
                image.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
                // 見本のNeonViolet.jpgが非同期で読み込まれるまで、中央はBGA枠の黒地です。
                if ((pixel[0] | pixel[1] | pixel[2]) != 0) { return image; }
            }
        }
    }

    private static void ShowRows(MainWindowViewModel viewModel, CustomTableView table, LibraryChartRow[] rows)
    {
        viewModel.MainChartList.SetRows(rows, rows.Select(row => row.Chart.Folder).Distinct().Count(), updateSummary: true);
        TestUiDispatcherHost.ProcessQueuedPresentation();
        table.UpdateLayout();
        Require(table.IsVisible && ReferenceEquals(table.ItemsSource, rows) && table.RowCount > 0,
            "実一覧に見本の譜面行を表示できません。");
    }

    private static void CaptureContextMenu(ManualCapture capture, MainWindow window, CustomTableView table)
    {
        table.HandleKeyDown(Key.Apps, ModifierKeys.None);
        TestUiDispatcherHost.ProcessQueuedPresentation();
        // x:Shared="False" のメニューは、実際に開いた Popup の表示ツリーから得る。
        ContextMenu menu = PresentationSource.CurrentSources.OfType<PresentationSource>()
            .Select(source => source.RootVisual)
            .OfType<Visual>()
            .SelectMany(VisualChildren<ContextMenu>)
            .Single(item => item.IsOpen && ReferenceEquals(item.PlacementTarget, table));
        try
        {
            menu.UpdateLayout();
            Require(menu.Items.OfType<MenuItem>().Any(item =>
                item.Name == "tableContextMenuItemChartProperties" && item.IsVisible && item.IsEnabled),
                "選択した譜面のコンテキストメニューを表示できません。");
            var background = (FrameworkElement)window.Content;
            Point row = table.TranslatePoint(new Point(36, table.HeaderHeight + table.RowHeight), background);
            var anchor = new Point(row.X, Math.Min(row.Y, background.ActualHeight - menu.ActualHeight));
            capture.SaveWithPopup("library-context", window, menu, anchor);
        }
        finally
        {
            menu.IsOpen = false;
        }
    }

    private static void CaptureSearchSuggestions(ManualCapture capture, TestWindowPresentationScope scope,
        MainWindow window, MainWindowViewModel viewModel, KeywordSearchEditor search)
    {
        KeywordSearchAssistanceOwner owner = viewModel.ChartFilters.KeywordSearchAssistanceOwner;
        Require(owner.TryAddFavorite(ExampleQuery).Succeeded
            && owner.SavedQueryOwner.TryCommitHistory("title:Aurora").Succeeded, "見本の検索条件を準備できません。");
        scope.TrackPopup(search.AssistancePopupControl);
        TextBox textBox = search.InputTextBoxControl;
        // 画面外の Window でも実際のキーボードフォーカス入力と同じ経路で候補を開く。
        textBox.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, Environment.TickCount, null, textBox)
        {
            RoutedEvent = Keyboard.GotKeyboardFocusEvent
        });
        try
        {
            TestUiDispatcherHost.ProcessQueuedPresentation();
            Require(search.AssistancePopupControl.IsOpen && search.Presentation.Sections.Count >= 3,
                "検索候補の履歴・お気に入り・検索項目を表示できません。");
            var popup = (FrameworkElement)search.AssistancePopupControl.Child;
            popup.UpdateLayout();
            var background = (FrameworkElement)window.Content;
            Point editor = search.TranslatePoint(new Point(0, search.ActualHeight), background);
            var anchor = new Point(Math.Min(editor.X, background.ActualWidth - popup.ActualWidth), editor.Y);
            capture.SaveWithPopup("search-suggestions", window, popup, anchor);
        }
        finally
        {
            search.HandleInputKey(Key.Escape, ModifierKeys.None, Key.None);
        }
    }

    private static void CaptureChartProperties(ManualCapture capture, TestWindowPresentationScope scope, ChartFile source)
    {
        // 診断の入力を専用領域から読み、画面の表示値には固定の見本パスを与える。
        ChartFile display = source with { Path = $@"{ExampleRoot}\Aurora Signal\aurora-signal.bms" };
        var model = new ChartPropertiesViewModel(display,
            () => new ChartResourceDiagnosticsService().Read(source.Path, source.Kind));
        var dialog = new ChartPropertiesWindow(model);
        scope.ShowAndWaitForContentRendered(dialog);
        TestUiDispatcherHost.AwaitTaskOnDispatcher(model.LoadAsync(), "譜面の診断");
        Require(string.IsNullOrEmpty(model.Status) && model.Issues.Contains("lead.wav", StringComparison.Ordinal)
            && model.UnusedDefinitions.Contains("spare.wav", StringComparison.Ordinal)
            && model.UndefinedReferences.Contains("#WAV03", StringComparison.Ordinal), "譜面の診断結果を表示できません。");
        capture.Save("chart-properties", dialog);
    }

    private static ChartFile[] CreateCharts(string exampleFile)
    {
        (string Title, string Artist, string Genre, int Level, int Difficulty)[] data =
        [
            (ExampleTitle, ExampleArtist, "Melodic Trance", 9, 3),
            ("Aurora Signal [Another]", ExampleArtist, "Melodic Trance", 12, 4),
            ("Blue Meridian", "Kitefield", "Drum & Bass", 8, 3),
            ("City of Glass", "Iona Gray", "Future Garage", 10, 3),
            ("Coastal Transit", "Lin Vale", "Deep House", 6, 2),
            ("Distant Current", ExampleArtist, "Progressive Trance", 8, 3),
            ("Drift Atlas", "Lumen Park", "Artcore", 11, 4),
            ("Evening Circuit", "Kitefield", "Liquid Funk", 7, 2),
            ("Halcyon Steps", "Mira Coast", "Piano House", 8, 3),
            ("Harbor Lights", "Lin Vale", "Ambient", 4, 2),
            ("Ion Trails", "Iona Gray", "Breakbeat", 10, 3),
            ("Quiet Orbit", "Lumen Park", "Downtempo", 5, 2),
            ("Silver Canopy", "Mira Coast", "Melodic Techno", 9, 3),
            ("Tidal Echoes", "Kitefield", "Drum & Bass", 11, 4)
        ];
        return data.Select((item, index) =>
        {
            string folder = index < 2 ? ExampleTitle : item.Title;
            string path = index == 0 ? exampleFile : $@"{ExampleRoot}\{folder}\chart-{index:D2}.bms";
            var details = new ChartDetails { level = item.Level, difficulty = item.Difficulty, difficulty_defined = true };
            return ChartTestValues.Empty() with
            {
                Path = path,
                Title = item.Title,
                RawTitle = item.Title,
                Artist = item.Artist,
                RawArtist = item.Artist,
                Genre = item.Genre,
                Folder = folder,
                Level = item.Level,
                LevelText = item.Level.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Mode = 7,
                Difficulty = item.Difficulty,
                ChartInfo = details,
                ChartInfoDisplay = ChartInfoDisplaySnapshot.FromChartInfo(details),
                Score = index switch
                {
                    0 => ChartTestValues.Score(ClearType.HARD, RankType.AA, 898, 140, 1067, 501, 29),
                    2 => ChartTestValues.Score(ClearType.CLEAR, RankType.A, 671, 150, 873, 353, 52),
                    5 => ChartTestValues.Score(ClearType.HARD, RankType.AA, 825, 105, 946, 724, 16),
                    _ => ChartScoreSnapshot.NoScore(path)
                }
            };
        }).ToArray();
    }

}
