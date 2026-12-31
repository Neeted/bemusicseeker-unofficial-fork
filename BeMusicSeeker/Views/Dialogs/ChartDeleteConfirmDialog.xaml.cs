using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BeMusicSeeker.ViewModels;

namespace BeMusicSeeker.Views;

/// <summary>譜面の削除方法と件数、フォルダごと削除する範囲を一回で確認する画面です。</summary>
public partial class ChartDeleteConfirmDialog : ThemedWindow
{
    /// <summary>確定した時点の、譜面がなくなるフォルダをフォルダごと削除する選択を取得します。</summary>
    internal bool DeletesWholeFolders { get; private set; }

    /// <summary>要求の内容を表示します。フォルダの一覧は参照用で、個別には選べません。</summary>
    internal ChartDeleteConfirmDialog(ChartDeleteConfirmationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        InitializeComponent();
        messageText.Text = string.Format(
            request.SendToRecycleBin ? Properties.Resources.ChartDelete_confirm_recycle_format : Properties.Resources.ChartDelete_confirm_permanent_format,
            request.ChartCount);
        permanentWarningText.Visibility = VisibleWhen(!request.SendToRecycleBin);
        wholeFolderPanel.Visibility = VisibleWhen(request.OffersWholeFolderDeletion);
        wholeFolderCheckBox.IsChecked = request.OffersWholeFolderDeletion && request.DeletesWholeFoldersByDefault;
        ShowFolders(deletableFolderPanel, deletableFolderText, deletableFolderList,
            Properties.Resources.ChartDelete_confirm_deletable_folders_format, request.DeletableFolderPaths);
        ShowFolders(protectedFolderPanel, protectedFolderText, protectedFolderList,
            Properties.Resources.ChartDelete_confirm_protected_folders_format, request.ProtectedFolderPaths);
        Button defaultButton = request.IsAcceptDefault ? acceptButton : cancelButton;
        defaultButton.IsDefault = true;
        FocusManager.SetFocusedElement(this, defaultButton);
    }

    private static void ShowFolders(FrameworkElement panel, TextBlock heading, TextBox list, string format, System.Collections.Generic.IReadOnlyList<string> paths)
    {
        panel.Visibility = VisibleWhen(paths.Count > 0);
        heading.Text = string.Format(format, paths.Count);
        list.Text = string.Join(Environment.NewLine, paths);
    }

    private static Visibility VisibleWhen(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private void AcceptButtonClick(object sender, RoutedEventArgs e)
    {
        DeletesWholeFolders = wholeFolderCheckBox.IsChecked == true;
        DialogResult = true;
    }
}
