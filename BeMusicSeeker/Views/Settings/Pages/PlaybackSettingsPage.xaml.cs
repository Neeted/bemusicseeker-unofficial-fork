using System;
using System.Windows;
using System.Windows.Controls;

namespace BeMusicSeeker.Views.Settings.Pages;

/// <summary>
/// Hosts player selection and external playback settings.
/// </summary>
public partial class PlaybackSettingsPage : UserControl
{
    /// <summary>
    /// Initializes the playback settings page.
    /// </summary>
    public PlaybackSettingsPage()
    {
        InitializeComponent();
    }

    private SettingsWindow GetSettingsWindow()
    {
        return Window.GetWindow(this) as SettingsWindow
            ?? throw new InvalidOperationException("Playback settings page is not hosted by SettingsWindow.");
    }

    private async void BrowseExternalPlaybackExecutable(object sender, RoutedEventArgs e)
    {
        SettingsWindow settingsWindow = GetSettingsWindow();
        try
        {
            if (sender is SettingsPathPicker { Tag: string propertyName })
            {
                settingsWindow.HandleBrowseExternalPlaybackExecutable(propertyName);
            }
        }
        catch (Exception exception)
        {
            await settingsWindow.HandleSettingsRouteFailureAsync(exception, "external playback executable picker");
        }
    }
}
