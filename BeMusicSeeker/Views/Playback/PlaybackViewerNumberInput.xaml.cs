#nullable enable
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace BeMusicSeeker.Views;

/// <summary>再生設定の数値欄で、直接入力と項目ごとの刻みによる増減を受け付けます。</summary>
public partial class PlaybackViewerNumberInput : UserControl
{
    /// <summary>数値欄と、入力欄のフォーカスを保つ増減ボタンを初期化します。</summary>
    public PlaybackViewerNumberInput()
    {
        InitializeComponent();
    }

    /// <summary>ラベルと操作を接続するテキスト入力欄です。</summary>
    public TextBox TextEditor => Editor;

    /// <summary>入力テキストを基準に一段増減する方向（+1または-1）を設定の編集元へ渡します。</summary>
    internal event Action<int>? StepRequested;

    /// <summary>修飾のない上下キーで、編集元へ一段の増減を要求します。</summary>
    /// <returns>入力値の妥当性にかかわらず、増減キーとして受け付けた場合は真です。</returns>
    internal bool HandleStepKey(Key key, ModifierKeys modifiers)
    {
        if (modifiers != ModifierKeys.None || key is not (Key.Up or Key.Down)) { return false; }
        StepRequested?.Invoke(key == Key.Up ? 1 : -1);
        return true;
    }

    private void OnIncrease(object sender, RoutedEventArgs e) => StepRequested?.Invoke(1);

    private void OnDecrease(object sender, RoutedEventArgs e) => StepRequested?.Invoke(-1);

    private void OnEditorPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (HandleStepKey(e.Key, Keyboard.Modifiers)) { e.Handled = true; }
    }

    private void OnPreviewWheel(object sender, MouseWheelEventArgs e)
    {
        if (!Editor.IsKeyboardFocused || e.Delta == 0) { return; }
        StepRequested?.Invoke(Math.Sign(e.Delta));
        e.Handled = true;
    }
}
