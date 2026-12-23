using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;

namespace BeMusicSeeker.Views.Settings.Pages;

/// <summary>
/// Hosts installation destination and filename settings.
/// </summary>
public partial class InstallSettingsPage : UserControl
{
    /// <summary>
    /// Initializes the installation settings page.
    /// </summary>
    public InstallSettingsPage()
    {
        InitializeComponent();
    }

    /// <summary>設定画面の閉鎖時に、自動導入関連の二つの閾値の未確定な選択を確定または破棄します。</summary>
    internal void CompleteNumericSelections(bool discard)
    {
        autoNewInstallMinAudioHealthComboBox.CompleteSelection(discard);
        installDestinationAutoApplyMinAudioHealthComboBox.CompleteSelection(discard);
    }

    private async void installDirectorySelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not ComboBox { SelectedItem: string path } || Window.GetWindow(this) is not SettingsWindow window) { return; }
        try { await window.HandleSelectBmsInstallDirectoryAsync(path, reportFailure: true); }
        catch (Exception failure) { await window.HandleSettingsRouteFailureAsync(failure, "BMS install directory selection"); }
    }

    private async void editBmsDirectoriesButtonClick(object sender, RoutedEventArgs e)
    {
        SettingsWindow settingsWindow = Window.GetWindow(this) as SettingsWindow
            ?? throw new InvalidOperationException("Install settings page is not hosted by SettingsWindow.");
        try
        {
            settingsWindow.ShowBmsDirectoryEditor();
        }
        catch (Exception exception)
        {
            await settingsWindow.HandleSettingsRouteFailureAsync(exception, "BMS directory editor navigation");
        }
    }

    private async void addSoundSetDirectoriesButtonClick(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is not SettingsWindow window) { return; }
        try { await window.HandleAddSoundSetDirectoriesAsync(reportFailure: true); }
        catch (Exception failure) { await window.HandleSettingsRouteFailureAsync(failure, "sound set directory picker"); }
    }

    private async void removeSoundSetDirectoryButtonClick(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is not SettingsWindow window) { return; }
        try { await window.HandleRemoveSoundSetDirectoryAsync(reportFailure: true); }
        catch (Exception failure) { await window.HandleSettingsRouteFailureAsync(failure, "sound set directory removal"); }
    }

    private void soundSetDirectoryListBoxDragOver(object sender, DragEventArgs e)
    {
        e.Effects = GeneralSettingsPage.TryGetDroppedDirectories(e, out _) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void soundSetDirectoryListBoxDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (Window.GetWindow(this) is not SettingsWindow window
            || !GeneralSettingsPage.TryGetDroppedDirectories(e, out List<string> directories)) { return; }
        try { await window.HandleDroppedSoundSetDirectoriesAsync(directories, reportFailure: true); }
        catch (Exception failure) { await window.HandleSettingsRouteFailureAsync(failure, "sound set directory drop"); }
    }
}
