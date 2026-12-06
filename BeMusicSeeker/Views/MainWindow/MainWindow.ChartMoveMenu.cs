using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views.Dialogs;
using Loc = BeMusicSeeker.Properties.Resources;

namespace BeMusicSeeker.Views;

public partial class MainWindow
{
    private void ChartMoveMenuOpened(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem menu || !ReferenceEquals(menu, e.OriginalSource)
            || DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }
        while (menu.Items.Count > 1)
        {
            menu.Items.RemoveAt(menu.Items.Count - 1);
        }
        foreach (string root in viewModel.LibraryFolderTree.BMSParentFolderList)
        {
            menu.Items.Add(CreateChartMoveDestinationItem(viewModel, root, root, root));
        }
    }

    private MenuItem CreateChartMoveDestinationItem(MainWindowViewModel viewModel, string root, string path, string label)
    {
        var item = new MenuItem { Header = label, HeaderTemplate = LiteralMenuHeader.Template };
        // WPF は子のある項目だけをホバーや右キーで開きます。列挙は展開されてから始めます。
        item.Items.Add(CreateChartMoveLoadingItem());
        bool focusChild = false;
        item.SubmenuOpened += async (_, e) =>
        {
            if (!ReferenceEquals(item, e.OriginalSource))
            {
                return;
            }
            bool focusAfterLoad = focusChild;
            focusChild = false;
            MenuItem loading = CreateChartMoveLoadingItem();
            item.Items.Insert(0, loading);
            while (item.Items.Count > 1)
            {
                item.Items.RemoveAt(item.Items.Count - 1);
            }
            try
            {
                IReadOnlyList<string> children = await viewModel.SelectedChartMutations.GetMoveDestinationChildrenAsync(path, root);
                if (!IsChartMoveBranchOpen(item) || item.Items.Count != 1 || !ReferenceEquals(item.Items[0], loading))
                {
                    return;
                }
                foreach (string child in children)
                {
                    item.Items.Add(CreateChartMoveDestinationItem(viewModel, root, child, Path.GetFileName(child)));
                }
                item.Items.Remove(loading);
                if (focusAfterLoad && item.IsKeyboardFocused && item.Items.Count != 0 && item.Items[0] is MenuItem firstChild)
                {
                    firstChild.Focus();
                }
            }
            catch (Exception failure)
            {
                if (IsChartMoveBranchOpen(item) && item.Items.Contains(loading))
                {
                    item.Items.Remove(loading);
                    await NotifyMainWindowOperationFailureAsync(failure, "chartMoveMenuLoad",
                        string.Format(Loc.MoveDestinationUnavailable, path));
                }
            }
        };
        // 子のある行も、左クリックと Enter は行自身の選択として扱います。
        item.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (IsInputOnChartMoveDestination(item, e))
            {
                e.Handled = true;
            }
        };
        item.PreviewMouseLeftButtonUp += async (_, e) =>
        {
            if (IsInputOnChartMoveDestination(item, e))
            {
                e.Handled = true;
                await MoveSelectedChartsFromMenuAsync(item, path);
            }
        };
        item.PreviewKeyDown += async (_, e) =>
        {
            if (!IsInputOnChartMoveDestination(item, e))
            {
                return;
            }
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                await MoveSelectedChartsFromMenuAsync(item, path);
            }
            else if (e.Key == Key.Right && item.HasItems && !item.IsSubmenuOpen)
            {
                e.Handled = true;
                focusChild = true;
                item.IsSubmenuOpen = true;
            }
        };
        return item;
    }

    private static MenuItem CreateChartMoveLoadingItem() => new() { Header = Loc.Tooltip_loading, IsEnabled = false };

    private static bool IsInputOnChartMoveDestination(MenuItem item, RoutedEventArgs e)
        => ReferenceEquals(item, FindAncestor<MenuItem>(e.OriginalSource as DependencyObject));

    private static bool IsChartMoveBranchOpen(MenuItem item)
    {
        while (item.IsSubmenuOpen)
        {
            if (item.Parent is not MenuItem parent)
            {
                return item.Parent is ContextMenu { IsOpen: true };
            }
            item = parent;
        }
        return false;
    }

    private async void PickChartMoveDestinationClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem item && ReferenceEquals(item, e.OriginalSource))
        {
            e.Handled = true;
            await MoveSelectedChartsFromMenuAsync(item, destination: null);
        }
    }

    private async Task MoveSelectedChartsFromMenuAsync(MenuItem item, string destination)
    {
        try
        {
            if (ShouldBlockChartPackageMutationInteraction("datagrid_move_chart"))
            {
                return;
            }
            List<ChartOperationTarget> targets = GetSelectedChartTargets(ChartOperationCapabilities.MoveInLibrary);
            CloseContextMenuIfOpen(GetOwningContextMenu(item));
            if (targets.Count == 0)
            {
                return;
            }
            if (destination == null)
            {
                UiFolderPickerResult picked = await dialogService.PickFolderAsync(new UiFolderPickerRequest(Loc.MoveDestinationPick, owner: this));
                if (picked.Status != UiDialogStatus.Accepted)
                {
                    if (picked.Error != null)
                    {
                        await NotifyMainWindowOperationFailureAsync(picked.Error, "chartMoveDestinationPicker");
                    }
                    return;
                }
                destination = picked.FolderPath;
            }
            SelectedChartMutationResult result = await selectedChartContextMenuTerminals.SelectedChartMutation.MoveAsync(
                new SelectedChartMoveRequest(targets, destination));
            if (!result.Succeeded && result.Failure != null
                && result.MutationReceipt == null && result.RemovalOutcome == null)
            {
                await NotifyMainWindowOperationFailureAsync(result.Failure, "chartMoveMenu");
            }
        }
        catch (Exception failure)
        {
            await NotifyMainWindowOperationFailureAsync(failure, "chartMoveMenu");
        }
    }
}
