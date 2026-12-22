using System.Windows;
using System.Windows.Controls;
using BeMusicSeeker.Properties;
using BeMusicSeeker.ViewModels;

namespace BeMusicSeeker.Views;

/// <summary>主画面と設定画面で通常設定の保存失敗を表示し、共有の保存担当へ再試行を要求します。</summary>
public partial class SettingsSaveNotice : UserControl
{
    /// <summary>画面の表示モデルが所有する保存担当を通知の表示元に接続します。</summary>
    public SettingsSaveNotice()
    {
        InitializeComponent();
        DataContextChanged += (_, args) => notice.DataContext = args.NewValue switch
        {
            MainWindowViewModel main => main.DeferredSettings,
            SettingsDialogViewModel settings => settings.DeferredSettings,
            _ => null
        };
    }

    private async void RetryButtonClick(object sender, RoutedEventArgs e)
    {
        if (!retryButton.IsEnabled || notice.DataContext is not DeferredSettingsWriter writer || !writer.HasFailure)
        {
            return;
        }

        retryButton.IsEnabled = false;
        try
        {
            await writer.FlushAsync();
        }
        finally
        {
            retryButton.IsEnabled = true;
        }
    }
}
