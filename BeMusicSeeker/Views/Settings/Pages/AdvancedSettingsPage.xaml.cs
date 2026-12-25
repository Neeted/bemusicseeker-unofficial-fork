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
            FocusRow(collectionSourceList, row);
        }
    }

    /// <summary>チェックボックスはクリックを自分で処理して行を選択しないため、チェックした行をここで選択します。</summary>
    private void OnCollectionSourceCheckClicked(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is CheckBox { DataContext: SettingsDialogViewModel.CollectionSourceRow row })
        {
            collectionSourceList.SelectedItem = row;
            FocusRow(collectionSourceList, row);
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

    private void MoveAudioCandidateUp(object sender, RoutedEventArgs e) => MoveSelectedAudioCandidate((Button)sender, up: true);

    private void MoveAudioCandidateDown(object sender, RoutedEventArgs e) => MoveSelectedAudioCandidate((Button)sender, up: false);

    /// <summary>選択中の候補を一つ移し、続けて同じ行を動かせる選択とフォーカスを保ちます。</summary>
    private void MoveSelectedAudioCandidate(Button pressed, bool up)
    {
        if (audioCandidateList.SelectedItem is not SettingsDialogViewModel.AudioCandidateRow row
            || DataContext is not SettingsDialogViewModel settings)
        {
            return;
        }

        settings.MoveAudioCandidate(row, up);
        if (!pressed.IsEnabled) { FocusRow(audioCandidateList, row); }
    }

    /// <summary>照合順を既定に戻し、無効になるボタンから選択中の行（なければ一覧）へフォーカスを移します。</summary>
    private void ResetAudioCandidateOrder(object sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsDialogViewModel settings) { return; }
        settings.ResetAudioCandidateOrder();
        if (audioCandidateList.SelectedItem is { } row) { FocusRow(audioCandidateList, row); }
        else { MoveFocusTo(audioCandidateList); }
    }

    private static void FocusRow(ListBox list, object row)
    {
        // 並べ替えの直後は行の表示要素が作り直されるため、配置を済ませてから取得します。
        list.UpdateLayout();
        if (list.ItemContainerGenerator.ContainerFromItem(row) is ListBoxItem item) { MoveFocusTo(item); }
    }

    private static void MoveFocusTo(UIElement target)
    {
        FocusManager.SetFocusedElement(FocusManager.GetFocusScope(target), target);
        target.Focus();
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
