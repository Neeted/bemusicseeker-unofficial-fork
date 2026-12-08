#nullable enable
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace BeMusicSeeker.Views;

/// <summary>再生設定の数値欄で、直接入力と1ずつの増減を受け付けます。</summary>
public partial class PlaybackViewerNumberInput : UserControl
{
    /// <summary>数値欄と、入力欄のフォーカスを保つ増減ボタンを初期化します。</summary>
    public PlaybackViewerNumberInput()
    {
        InitializeComponent();
    }

    /// <summary>ラベルと操作を接続するテキスト入力欄です。</summary>
    public TextBox TextEditor => Editor;

    /// <summary>入力テキストを基準に1増減する操作を設定の編集元へ渡します。</summary>
    internal event Action<int>? StepRequested;

    private void OnIncrease(object sender, RoutedEventArgs e) => StepRequested?.Invoke(1);

    private void OnDecrease(object sender, RoutedEventArgs e) => StepRequested?.Invoke(-1);

    private void OnEditorPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.None && e.Key is Key.Up or Key.Down)
        {
            StepRequested?.Invoke(e.Key == Key.Up ? 1 : -1);
            e.Handled = true;
        }
    }

    private void OnPreviewWheel(object sender, MouseWheelEventArgs e)
        => e.Handled = ApplyWheel(Editor.IsKeyboardFocused, e.Delta);

    /// <summary>入力欄にキーボードフォーカスがある場合にホイールを増減操作として扱います。</summary>
    internal bool ApplyWheel(bool editorHasFocus, int delta)
    {
        if (!editorHasFocus || delta == 0)
        {
            return false;
        }
        StepRequested?.Invoke(Math.Sign(delta));
        return true;
    }
}
