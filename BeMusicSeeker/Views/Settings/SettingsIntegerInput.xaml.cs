using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BeMusicSeeker.ViewModels;

namespace BeMusicSeeker.Views.Settings;

/// <summary>整数設定の直接入力に、上下ボタンとフォーカス中のホイール操作を加えます。</summary>
public partial class SettingsIntegerInput : UserControl
{
    /// <summary>直接入力を担うテキストボックスの自動化識別子を指定する依存関係プロパティです。</summary>
    public static readonly DependencyProperty EditorAutomationIdProperty = DependencyProperty.Register(
        nameof(EditorAutomationId), typeof(string), typeof(SettingsIntegerInput), new PropertyMetadata(string.Empty));

    /// <summary>設定の整数入力コントロールを初期化します。</summary>
    public SettingsIntegerInput()
    {
        InitializeComponent();
    }

    /// <summary>直接入力を担うテキストボックスの自動化識別子です。</summary>
    public string EditorAutomationId
    {
        get => (string)GetValue(EditorAutomationIdProperty);
        set => SetValue(EditorAutomationIdProperty, value);
    }

    private void OnIncrease(object sender, RoutedEventArgs e) => Step(1);

    private void OnDecrease(object sender, RoutedEventArgs e) => Step(-1);

    private void OnEditorPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.None && e.Key is Key.Up or Key.Down)
        {
            Step(e.Key == Key.Up ? 1 : -1);
            e.Handled = true;
        }
    }

    private void OnPreviewWheel(object sender, MouseWheelEventArgs e)
        => e.Handled = ApplyWheel(Editor.IsKeyboardFocused, e.Delta);

    /// <summary>入力欄にキーボードフォーカスがあるときだけ、ホイールを増減操作として扱います。</summary>
    internal bool ApplyWheel(bool editorHasFocus, int delta)
    {
        if (!editorHasFocus || delta == 0)
        {
            return false;
        }
        Step(Math.Sign(delta));
        return true;
    }

    private void Step(int direction)
    {
        if (DataContext is SettingsIntegerField field && field.TryStep(Editor.Text, direction))
        {
            Editor.GetBindingExpression(TextBox.TextProperty)?.UpdateTarget();
        }
    }
}
