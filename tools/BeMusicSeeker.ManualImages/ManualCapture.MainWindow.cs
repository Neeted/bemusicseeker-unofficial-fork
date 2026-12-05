using System.Windows;
using System.Windows.Threading;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views;
using Ribbit.Windows;

namespace BeMusicSeeker.ManualImages;

internal sealed partial class ManualCapture
{
    /// <summary>一時DBに読込み済みの見本ライブラリを用意します。呼出し元が撮影後に終了させます。</summary>
    internal static TestBmsLibrary CreateReadyLibrary(TestWorkspace workspace, Settings settings)
    {
        string songDb = workspace.GetPath("song.db");
        var database = new ApplicationDatabaseScope();
        using (database.OpenSongWrite(songDb)) { }
        return new TestBmsLibrary(database, songDb, settings: settings)
        {
            IsWriteLockHeldInitializdBMSFilesHealthStatus = false,
            IsWriteLockHeldInitializeBMSFilesEncodingInfo = false,
            IsWriteLockHeldInitializeBMSFilesZeroNote = false
        };
    }

    /// <summary>各ツリーへ見本を接続し、未接続時の読込み中表示を解消します。</summary>
    internal static void AttachLibraryTrees(MainWindowViewModel viewModel, TestBmsLibrary library)
    {
        viewModel.InstallTree.AttachLibrary(library);
        viewModel.LibraryFolderTree.AttachLibrary(library);
        viewModel.MaintenanceTree.AttachLibrary(library);
    }

    /// <summary>見本のライブラリを接続した実画面で撮影し、画面を閉じてからDBと設定を解放します。</summary>
    internal void RunMainWindow(Settings settings, Action<TestWindowPresentationScope, MainWindowViewModel, MainWindow> scenes,
        bool allowStartupUiInteraction = false)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        TestBmsLibrary library = CreateReadyLibrary(workspace, settings);
        try
        {
            MainWindowPresentationTestHarness.RunConstructorOnly(settings, (scope, viewModel, window) =>
            {
                AttachLibraryTrees(viewModel, library);
                scenes(scope, viewModel, window);
            }, allowStartupUiInteraction);
        }
        finally { library.RequestShutdown("manual_images"); }
    }

    /// <summary>96 DPI の撮影プロセスで復元するメイン画面の寸法を DIP で指定します。</summary>
    internal void ConfigureMainWindowPlacement(Settings settings, int width, int height)
    {
        settings.WindowPlacement = new Win32API.WINDOWPLACEMENT
        {
            ShowCmd = Win32API.ShowWindowCommands.Normal,
            NormalPosition = new Win32API.RECT(0, 0, width, height)
        };
    }

    /// <summary>専用設定の通常サイズを使い、実メイン画面を画面外に表示してレイアウトを確定します。</summary>
    internal void ShowMainWindow(TestWindowPresentationScope scope, MainWindow window)
    {
        // MainWindow の位置復元が初期の画面外位置を上書きするため、復元後に画面外へ戻す。
        RoutedEventHandler restoreOffscreenPosition = (_, _) =>
            window.Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
            {
                window.Left = SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth * 4 + 4096;
                window.Top = SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight * 4 + 4096;
            }));
        window.Loaded += restoreOffscreenPosition;
        try { scope.ShowAndWaitForContentRendered(window); }
        finally { window.Loaded -= restoreOffscreenPosition; }

        if (window.DataContext is not BeMusicSeeker.ViewModels.MainWindowViewModel viewModel
            || window.Content is not FrameworkElement content)
        {
            throw new InvalidOperationException("実メイン画面の表示モデルとクライアント領域が必要です。");
        }
        WindowPlacement placement = viewModel.ViewSettings.WindowPlacement;
        DpiScale dpi = System.Windows.Media.VisualTreeHelper.GetDpi(window);
        if (dpi.DpiScaleX != 1 || dpi.DpiScaleY != 1)
        {
            throw new InvalidOperationException(
                $"撮影には 96 DPI が必要です。実メイン画面は {dpi.PixelsPerInchX}×{dpi.PixelsPerInchY} DPI です。");
        }
        int expectedWidth = placement.Right - placement.Left;
        int expectedHeight = placement.Bottom - placement.Top;
        if (content.ActualWidth != expectedWidth || content.ActualHeight != expectedHeight)
        {
            throw new InvalidOperationException(
                $"メイン画面の希望サイズ {expectedWidth}×{expectedHeight} DIP を反映できません。実表示 {content.ActualWidth}×{content.ActualHeight} DIP。");
        }
    }
}
