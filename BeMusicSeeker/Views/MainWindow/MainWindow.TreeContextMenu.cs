using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace BeMusicSeeker.Views;

/// <summary>
/// 左サイドの両ツリーの右クリックメニューを、開くたびに新しいインスタンスへ差し替えます。開く処理と位置決めはWPFの標準に任せます。
/// </summary>
public partial class MainWindow
{
    /// <summary>差し替え中の項目です。同時に開くメニューは一つなので、直近の一件だけを保持します。</summary>
    private TreeViewItem _freshMenuTreeItem;

    /// <summary><see cref="_freshMenuTreeItem"/> へ一時的に割り当てたメニューです。</summary>
    private ContextMenu _freshTreeMenu;

    /// <summary>差し替え前のローカル値です。スタイル由来の割当では <see cref="DependencyProperty.UnsetValue"/> になります。</summary>
    private object _assignedTreeMenuLocalValue;

    /// <summary>メニューを開く対象になる最も近い項目のメニューを、WPFが読み取る直前に差し替えます。</summary>
    private void treeViewContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var element = e.OriginalSource as DependencyObject;
        while (element != null && !ReferenceEquals(element, sender))
        {
            if (element is TreeViewItem { ContextMenu: not null } item)
            {
                UseFreshTreeItemContextMenu(item);
                return;
            }
            element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
        }
    }

    /// <summary>項目のメニューを、同じ資源から作った新しいインスタンスへ差し替えて返します。メニューのない項目では null を返します。</summary>
    /// <remarks>
    /// WPFの不具合の回避策です。PerMonitorV2のプロセスで、閉じかけた同じインスタンスを開き直すと、カーソル位置ではなくモニターの左上に出ます。
    /// 項目は割り当てられたメニューを持ち続けるため、資源の <c>x:Shared="False"</c> だけでは同じ項目の開き直しを防げません。
    /// 資源のキーは、メニューの <see cref="FrameworkElement.Name"/> と同じ値にします。
    /// 根拠と廃止の条件は <c>devdocs/decisions/context-menu-fresh-instance.md</c> を参照します。
    /// </remarks>
    private ContextMenu UseFreshTreeItemContextMenu(TreeViewItem item)
    {
        // 前回のメニューの Closed は遅れて届くため、同じ項目を開き直すときに前回の差し替えを元の割当と取り違えないよう、先に戻します。
        RestoreTreeItemContextMenu();
        if (item.ContextMenu == null)
        {
            return null;
        }

        var contextMenu = (ContextMenu)FindResource(item.ContextMenu.Name);
        _assignedTreeMenuLocalValue = item.ReadLocalValue(ContextMenuProperty);
        _freshMenuTreeItem = item;
        _freshTreeMenu = contextMenu;
        contextMenu.Closed += FreshTreeItemContextMenuClosed;
        item.ContextMenu = contextMenu;
        return contextMenu;
    }

    private void FreshTreeItemContextMenuClosed(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(sender, _freshTreeMenu))
        {
            RestoreTreeItemContextMenu();
        }
    }

    /// <summary>仮想化で使い回される項目に差し替えたメニューを残さないよう、元の割当へ戻します。</summary>
    private void RestoreTreeItemContextMenu()
    {
        if (_freshMenuTreeItem == null)
        {
            return;
        }

        if (_assignedTreeMenuLocalValue == DependencyProperty.UnsetValue)
        {
            _freshMenuTreeItem.ClearValue(ContextMenuProperty);
        }
        else
        {
            _freshMenuTreeItem.SetValue(ContextMenuProperty, _assignedTreeMenuLocalValue);
        }
        _freshMenuTreeItem = null;
        _freshTreeMenu = null;
        _assignedTreeMenuLocalValue = null;
    }
}
