#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views.Dialogs;
using Loc = BeMusicSeeker.Properties.Resources;

namespace BeMusicSeeker.Views;

public partial class MainWindow
{
    // 開き直しを含め、まだ終わっていない列挙と新しい列挙で上限を共有します。
    private readonly SemaphoreSlim chartMoveDirectoryReads = new(4);

    private async void ChartMoveMenuOpened(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem menu || !ReferenceEquals(menu, e.OriginalSource)
            || DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }
        ClearChartMoveRootRows(menu);
        Func<string, string, Task<IReadOnlyList<string>>> readChildren = selectedChartContextMenuTerminals.SelectedChartMutation.ReadMoveDestinationChildren
            ?? viewModel.SelectedChartMutations.GetMoveDestinationChildrenAsync;
        foreach (string root in viewModel.LibraryFolderTree.BMSParentFolderList)
        {
            menu.Items.Add(new ChartMoveDestinationItem(this, readChildren, root, root));
        }
        await LookAheadChartMoveRowsAsync(menu);
    }

    private void ChartMoveMenuClosed(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { IsSubmenuOpen: false } menu && ReferenceEquals(menu, e.OriginalSource))
        {
            ClearChartMoveRootRows(menu);
        }
    }

    private static void ClearChartMoveRootRows(MenuItem menu)
    {
        while (menu.Items.Count > 1)
        {
            menu.Items.RemoveAt(menu.Items.Count - 1);
        }
    }

    private static Task LookAheadChartMoveRowsAsync(MenuItem parent)
        => Task.WhenAll(parent.Items.OfType<ChartMoveDestinationItem>().Select(row => row.LookAheadAsync()));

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

    private sealed class ChartMoveDestinationItem : MenuItem
    {
        private readonly MainWindow window;
        private readonly Func<string, string, Task<IReadOnlyList<string>>> readChildren;
        private readonly string root;
        private readonly string path;
        private bool lookupPending = true;
        private bool rightRequested;
        private Task? hoverDelay;
        private bool childrenShown;

        /// <summary>親の表示中だけ使う宛先行を作り、フォルダ名の表示と展開・選択を接続します。</summary>
        public ChartMoveDestinationItem(
            MainWindow window, Func<string, string, Task<IReadOnlyList<string>>> readChildren, string root, string path)
        {
            this.window = window;
            this.readChildren = readChildren;
            this.root = root;
            this.path = path;
            Header = path == root ? root : Path.GetFileName(path);
            HeaderTemplate = LiteralMenuHeader.Template;
            SetResourceReference(StyleProperty, typeof(MenuItem));

            SubmenuOpened += OnDestinationSubmenuOpened;
            SubmenuClosed += (_, e) =>
            {
                if (!IsSubmenuOpen && ReferenceEquals(this, e.OriginalSource))
                {
                    foreach (ChartMoveDestinationItem child in Items.OfType<ChartMoveDestinationItem>())
                    {
                        child.Items.Clear();
                    }
                }
            };
            PreviewMouseLeftButtonDown += (_, e) =>
            {
                if (IsOwnInput(e))
                {
                    e.Handled = true;
                }
            };
            PreviewMouseLeftButtonUp += async (_, e) =>
            {
                if (IsOwnInput(e))
                {
                    e.Handled = true;
                    await window.MoveSelectedChartsFromMenuAsync(this, path);
                }
            };
            PreviewKeyDown += OnDestinationKeyDown;
            MouseEnter += (_, _) => RememberHover();
            MouseMove += (_, e) =>
            {
                if (IsOwnInput(e))
                {
                    RememberHover();
                }
            };
            MouseLeave += (_, _) => hoverDelay = null;
            LostFocus += (_, e) =>
            {
                if (ReferenceEquals(this, e.OriginalSource))
                {
                    ClearExpansionIntent();
                }
            };
            IsKeyboardFocusedChanged += (_, _) =>
            {
                if (!IsKeyboardFocused)
                {
                    ClearExpansionIntent();
                }
            };
        }

        private bool IsShown => Parent is MenuItem parent && IsChartMoveBranchOpen(parent);
        private bool HasMenuFocus => IsKeyboardFocused || IsFocused;

        private bool IsOwnInput(RoutedEventArgs e)
            => ReferenceEquals(this, FindAncestor<MenuItem>(e.OriginalSource as DependencyObject));

        /// <summary>直下の候補を一段だけ調べ、行が表示中なら実子として反映します。</summary>
        public async Task LookAheadAsync()
        {
            if (!IsShown)
            {
                return;
            }
            IReadOnlyList<string> children = [];
            Exception? failure = null;
            await window.chartMoveDirectoryReads.WaitAsync();
            try
            {
                if (!IsShown)
                {
                    return;
                }
                children = await readChildren(path, root);
            }
            catch (Exception exception)
            {
                failure = exception;
            }
            finally
            {
                window.chartMoveDirectoryReads.Release();
            }

            lookupPending = false;
            if (IsShown)
            {
                // 標準 MenuItem は実子の追加で矢印を表示します。候補なし・未判明・失敗は子を持ちません。
                foreach (string child in children)
                {
                    Items.Add(new ChartMoveDestinationItem(window, readChildren, root, child));
                }
                if (rightRequested && HasMenuFocus)
                {
                    if (failure != null)
                    {
                        await NotifyLookupFailureAsync(failure);
                    }
                    else if (HasItems)
                    {
                        await OpenWithKeyboardAsync();
                    }
                    return;
                }

                // 標準のホバーが待ち時間の満了時に未判明だった場合も、カーソルが同じ行を
                // 指している間は展開できます。候補が先に判明した場合は矢印を先に表示します。
                if (hoverDelay is Task delay && (HasItems || failure != null))
                {
                    await delay;
                    if (ReferenceEquals(hoverDelay, delay) && IsHighlighted && IsShown)
                    {
                        if (failure != null)
                        {
                            await NotifyLookupFailureAsync(failure);
                        }
                        else if (!IsSubmenuOpen)
                        {
                            Focus();
                            IsSubmenuOpen = true;
                        }
                        return;
                    }
                }
            }

            if (failure != null)
            {
                TryLogMainWindowFailure(failure, "chartMoveMenuLoad");
            }
        }

        private void RememberHover()
        {
            if (lookupPending && hoverDelay == null && IsHighlighted && IsShown)
            {
                hoverDelay = Task.Delay(SystemParameters.MenuShowDelay);
            }
        }

        private void ClearExpansionIntent()
        {
            rightRequested = false;
            hoverDelay = null;
        }

        private Task NotifyLookupFailureAsync(Exception failure)
            => window.NotifyMainWindowOperationFailureAsync(failure, "chartMoveMenuLoad",
                string.Format(Loc.MoveDestinationUnavailable, path));

        private async void OnDestinationSubmenuOpened(object sender, RoutedEventArgs e)
        {
            if (!ReferenceEquals(this, e.OriginalSource))
            {
                return;
            }
            ClearExpansionIntent();
            if (childrenShown)
            {
                // 直下の候補は親を表示した間の結果です。開き直した枝には新しい行を使い、
                // 以前の先読み結果や展開入力が新しい表示に作用しないようにします。
                string[] childPaths = Items.OfType<ChartMoveDestinationItem>().Select(item => item.path).ToArray();
                Items.Clear();
                foreach (string child in childPaths)
                {
                    Items.Add(new ChartMoveDestinationItem(window, readChildren, root, child));
                }
            }
            childrenShown = true;
            await LookAheadChartMoveRowsAsync(this);
        }

        private async void OnDestinationKeyDown(object sender, KeyEventArgs e)
        {
            if (!IsOwnInput(e))
            {
                return;
            }
            switch (e.Key)
            {
                case Key.Left:
                case Key.Escape:
                    ClearExpansionIntent();
                    break;
                case Key.Enter:
                    e.Handled = true;
                    await window.MoveSelectedChartsFromMenuAsync(this, path);
                    break;
                case Key.Right when !IsSubmenuOpen && (lookupPending || HasItems):
                    e.Handled = true;
                    rightRequested = true;
                    if (HasItems)
                    {
                        await OpenWithKeyboardAsync();
                    }
                    break;
            }
        }

        private async Task OpenWithKeyboardAsync()
        {
            IsSubmenuOpen = true;
            var first = (MenuItem)Items[0];
            await Dispatcher.InvokeAsync(() =>
            {
                if (HasMenuFocus && IsChartMoveBranchOpen(this) && ReferenceEquals(first.Parent, this))
                {
                    first.Focus();
                }
            }, DispatcherPriority.Loaded);
        }
    }
    private async void PickChartMoveDestinationClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem item && ReferenceEquals(item, e.OriginalSource))
        {
            e.Handled = true;
            await MoveSelectedChartsFromMenuAsync(item, destination: null);
        }
    }

    private async Task MoveSelectedChartsFromMenuAsync(MenuItem item, string? destination)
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
