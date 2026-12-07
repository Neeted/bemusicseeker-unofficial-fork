using System;
using System.Windows;
using System.Windows.Controls;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.ViewModels;

namespace BeMusicSeeker.Views.Settings.Pages;

/// <summary>スコア・プレイログの取得元と、LR2・beatoraja・BMZ Playerの連携設定を編集するページです。</summary>
public partial class PlayerIntegrationSettingsPage : UserControl
{
    /// <summary>プレイヤー連携ページを初期化します。</summary>
    public PlayerIntegrationSettingsPage()
    {
        InitializeComponent();
    }

    private SettingsWindow GetSettingsWindow()
    {
        return Window.GetWindow(this) as SettingsWindow
            ?? throw new InvalidOperationException("Player integration settings page is not hosted by SettingsWindow.");
    }

    private void scoreSourceRadioButtonChecked(object sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsDialogViewModel settings) { return; }
        ActiveScoreSource source = sender switch
        {
            _ when ReferenceEquals(sender, lr2ScoreSourceRadioButton) => ActiveScoreSource.Lr2,
            _ when ReferenceEquals(sender, beatorajaScoreSourceRadioButton) => ActiveScoreSource.Beatoraja,
            _ when ReferenceEquals(sender, bmzScoreSourceRadioButton) => ActiveScoreSource.Bmz,
            _ => throw new InvalidOperationException("Unexpected score source selection.")
        };
        // UI Automationによる選択もCheckedへ届きます。モデルからの選択表示は候補と一致するため再確定しません。
        if (settings.ScoreSource == source) { return; }
        if (!settings.IsScoreSelectionEnabled)
        {
            settings.RaiseScoreSourceChanged();
            return;
        }

        settings.ScoreSource = source;
    }

    private async void resyncLr2SongDbSyncDataButtonClicked(object sender, RoutedEventArgs e)
    {
        SettingsWindow settingsWindow = GetSettingsWindow();
        try
        {
            await settingsWindow.HandleLr2SongDbSyncDataResyncAsync(reportFailure: true);
        }
        catch (Exception exception)
        {
            await settingsWindow.HandleSettingsRouteFailureAsync(exception, "LR2 manual resync");
        }
    }

    private async void installOrRepairLr2PlayHistorySchemaButtonClicked(object sender, RoutedEventArgs e)
    {
        SettingsWindow settingsWindow = GetSettingsWindow();
        try
        {
            await settingsWindow.HandleInstallOrRepairLr2PlayHistorySchemaAsync(reportFailure: true);
        }
        catch (Exception exception)
        {
            await settingsWindow.HandleSettingsRouteFailureAsync(exception, "LR2 play history schema installation");
        }
    }

    private async void browseBeatorajaRootPathButtonClick(object sender, RoutedEventArgs e)
    {
        SettingsWindow settingsWindow = GetSettingsWindow();
        try
        {
            await settingsWindow.HandleBrowseBeatorajaRootPathAsync(reportFailure: true);
        }
        catch (Exception exception)
        {
            await settingsWindow.HandleSettingsRouteFailureAsync(exception, "beatoraja root folder picker");
        }
    }

    private async void browseBmzDataDirectoryButtonClick(object sender, RoutedEventArgs e)
    {
        SettingsWindow settingsWindow = GetSettingsWindow();
        try
        {
            await settingsWindow.HandleBrowseBmzDataDirectoryAsync(reportFailure: true);
        }
        catch (Exception exception)
        {
            await settingsWindow.HandleSettingsRouteFailureAsync(exception, "BMZ data directory picker");
        }
    }

    private async void importBeatorajaTableUrlsButtonClick(object sender, RoutedEventArgs e)
    {
        SettingsWindow settingsWindow = GetSettingsWindow();
        try
        {
            await settingsWindow.HandleImportBeatorajaTableUrls(reportFailure: true);
        }
        catch (Exception exception)
        {
            await settingsWindow.HandleSettingsRouteFailureAsync(exception, "beatoraja table URL import");
        }
    }
}
