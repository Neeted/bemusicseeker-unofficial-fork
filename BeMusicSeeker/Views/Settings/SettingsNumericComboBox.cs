#nullable enable
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace BeMusicSeeker.Views.Settings;

/// <summary>
/// 閉じたコンボボックスの上下キー・ホイールで選ぶ数値は、静止またはフォーカス離脱まで画面内の候補に留めます。
/// 明示選択はその入力の処理中に確定し、重要設定の保存結果に表示を合わせます。
/// </summary>
internal sealed class SettingsNumericComboBox : ComboBox
{
    private readonly DispatcherTimer idleTimer = new(DispatcherPriority.Background)
    {
        Interval = TimeSpan.FromSeconds(1)
    };

    private DispatcherOperation? explicitSelection;
    private bool stepping;
    private bool completing;

    /// <summary>連続入力の停止を、既存の設定項目の確定処理へ接続します。</summary>
    public SettingsNumericComboBox()
    {
        // 暗黙スタイルは派生型へ適用されないため、通常の設定コンボと同じスタイルを明示的に参照します。
        SetResourceReference(StyleProperty, typeof(ComboBox));
        idleTimer.Tick += (_, _) => CompleteSelection(discard: false);
    }

    /// <summary>保留中の選択を確定します。所有者による終了では設定値を採用せずに候補を破棄します。</summary>
    internal void CompleteSelection(bool discard)
    {
        idleTimer.Stop();
        explicitSelection?.Abort();
        explicitSelection = null;
        if (GetBindingExpression(SelectedValueProperty) is not { IsDirty: true } binding)
        {
            return;
        }

        completing = true;
        try
        {
            if (!discard && SelectedIndex >= 0 && SelectedValue is int)
            {
                binding.UpdateSource();
            }

            // 重要設定の保存に失敗した場合も、確定済みの値に表示を揃えます。
            binding.UpdateTarget();
        }
        finally
        {
            completing = false;
        }
    }

    /// <summary>閉じた状態の上下キーに限り、標準の選択移動を保ったまま確定を遅らせます。</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        bool dropDownWasOpen = IsDropDownOpen;
        if (!dropDownWasOpen && e.Key is Key.Up or Key.Down)
        {
            stepping = true;
            try { base.OnKeyDown(e); }
            finally { stepping = false; }

            if (e.Handled) { RestartIdleTimer(); }
            return;
        }

        base.OnKeyDown(e);
        if (dropDownWasOpen && e.Key == Key.Enter && e.Handled)
        {
            QueueExplicitSelection();
        }
    }

    /// <summary>フォーカス中の閉じたコンボボックスのホイールだけを連続増減として扱います。</summary>
    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
    {
        base.OnPreviewMouseWheel(e);
        if (!e.Handled && StepWheel(e.Delta, IsKeyboardFocusWithin)) { e.Handled = true; }
    }

    /// <summary>閉じたコンボボックスのホイール1段階を処理し、対象外の入力は標準の経路へ渡します。</summary>
    internal bool StepWheel(int delta, bool hasKeyboardFocus)
    {
        if (IsDropDownOpen || !IsEnabled || !hasKeyboardFocus || delta == 0) { return false; }

        int nextIndex = SelectedIndex + (delta < 0 ? 1 : -1);
        if (nextIndex >= 0 && nextIndex < Items.Count)
        {
            stepping = true;
            try { SetCurrentValue(SelectedIndexProperty, nextIndex); }
            finally { stepping = false; }
        }

        RestartIdleTimer();
        return true;
    }

    /// <summary>候補と同じ項目を明示選択したときも、その選択で確定します。</summary>
    protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonUp(e);
        if (IsDropDownOpen && e.OriginalSource is DependencyObject source
            && ContainerFromElement(this, source) is ComboBoxItem)
        {
            QueueExplicitSelection();
        }
    }

    /// <summary>選択が操作によって変わったとき、連続入力以外は同じ入力の終端で確定します。</summary>
    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == SelectedValueProperty && e.NewValue is int && !stepping && !completing)
        {
            QueueExplicitSelection();
        }
    }

    /// <summary>コンボボックスとその選択肢からフォーカスが離れたら確定します。</summary>
    protected override void OnIsKeyboardFocusWithinChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnIsKeyboardFocusWithinChanged(e);
        if (!IsKeyboardFocusWithin && !IsDropDownOpen && idleTimer.IsEnabled)
        {
            CompleteSelection(discard: false);
        }
    }

    private void RestartIdleTimer()
    {
        if (GetBindingExpression(SelectedValueProperty)?.IsDirty != true) { return; }
        explicitSelection?.Abort();
        explicitSelection = null;
        idleTimer.Stop();
        idleTimer.Start();
    }

    private void QueueExplicitSelection()
    {
        if (explicitSelection != null) { return; }

        // Selector が選択と Binding の更新を終えてから、入力による変更だけを反映します。
        explicitSelection = Dispatcher.InvokeAsync(() =>
        {
            explicitSelection = null;
            CompleteSelection(discard: false);
        }, DispatcherPriority.DataBind);
    }
}
