using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BeMusicSeeker.ViewModels;

namespace BeMusicSeeker.Views.Settings.Pages;

/// <summary>
/// Hosts advanced confirmation, startup, integration, and installation settings.
/// </summary>
public partial class AdvancedSettingsPage : UserControl
{
    /// <summary>
    /// Initializes the advanced settings page.
    /// </summary>
    public AdvancedSettingsPage()
    {
        InitializeComponent();
    }

    private SettingsWindow GetSettingsWindow()
    {
        return Window.GetWindow(this) as SettingsWindow
            ?? throw new InvalidOperationException("Advanced settings page is not hosted by SettingsWindow.");
    }

    private async void browseTempDirectoryPathButtonClick(object sender, RoutedEventArgs e)
    {
        SettingsWindow settingsWindow = GetSettingsWindow();
        try
        {
            settingsWindow.HandleBrowseTempDirectory();
        }
        catch (Exception exception)
        {
            await settingsWindow.HandleSettingsRouteFailureAsync(exception, "temporary directory picker");
        }
    }

    private async void cleanUpTemporaryFilesButtonClick(object sender, RoutedEventArgs e)
    {
        SettingsWindow settingsWindow = GetSettingsWindow();
        try
        {
            await settingsWindow.HandleCleanUpTemporaryFilesAsync(reportFailure: true);
        }
        catch (Exception exception)
        {
            await settingsWindow.HandleSettingsRouteFailureAsync(exception, "temporary file cleanup");
        }
    }

    private void MoveCollectionSourceUp(object sender, RoutedEventArgs e) => MoveSelectedCollectionSource((Button)sender, up: true);

    private void MoveCollectionSourceDown(object sender, RoutedEventArgs e) => MoveSelectedCollectionSource((Button)sender, up: false);

    /// <summary>選択中の収集元を一つ移し、続けて同じ行を動かせる選択とフォーカスを保ちます。</summary>
    private void MoveSelectedCollectionSource(Button pressed, bool up)
    {
        if (collectionSourceList.SelectedItem is not SettingsDialogViewModel.CollectionSourceRow row
            || DataContext is not SettingsDialogViewModel settings)
        {
            return;
        }

        settings.MoveCollectionSource(row, up);
        if (!pressed.IsEnabled)
        {
            // 端に達して押したボタンが無効になると、キーボードフォーカスの行き先がなくなるため、動かした行へ移します。
            FocusCollectionSourceRow(row);
        }
    }

    /// <summary>チェックボックスはクリックを自分で処理して行を選択しないため、チェックした行をここで選択します。</summary>
    private void OnCollectionSourceCheckClicked(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is CheckBox { DataContext: SettingsDialogViewModel.CollectionSourceRow row })
        {
            collectionSourceList.SelectedItem = row;
            FocusCollectionSourceRow(row);
        }
    }

    /// <summary>行にフォーカスがあるときのSpaceを、その行の有効性の切替えとして扱います。</summary>
    private void OnCollectionSourceListPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && e.KeyboardDevice.Modifiers == ModifierKeys.None
            && e.OriginalSource is ListBoxItem { DataContext: SettingsDialogViewModel.CollectionSourceRow row })
        {
            row.IsEnabled = !row.IsEnabled;
            collectionSourceList.SelectedItem = row;
            e.Handled = true;
        }
    }

    private void FocusCollectionSourceRow(SettingsDialogViewModel.CollectionSourceRow row)
    {
        // 並べ替えの直後は行の表示要素が作り直されるため、配置を済ませてから取得します。
        collectionSourceList.UpdateLayout();
        if (collectionSourceList.ItemContainerGenerator.ContainerFromItem(row) is ListBoxItem item)
        {
            FocusManager.SetFocusedElement(FocusManager.GetFocusScope(item), item);
            item.Focus();
        }
    }

    private async void uninstallLr2PlayHistorySchemaButtonClicked(object sender, RoutedEventArgs e)
    {
        SettingsWindow settingsWindow = GetSettingsWindow();
        try
        {
            await settingsWindow.HandleUninstallLr2PlayHistorySchemaAsync(reportFailure: true);
        }
        catch (Exception exception)
        {
            await settingsWindow.HandleSettingsRouteFailureAsync(exception, "LR2 play history schema removal");
        }
    }

    private async void applicationDataUninstallButtonClicked(object sender, RoutedEventArgs e)
    {
        SettingsWindow settingsWindow = GetSettingsWindow();
        try
        {
            await settingsWindow.HandleApplicationDataUninstallAsync(reportFailure: true);
        }
        catch (Exception exception)
        {
            await settingsWindow.HandleSettingsRouteFailureAsync(exception, "application data uninstall");
        }
    }
}
