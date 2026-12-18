#nullable enable
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BeMusicSeeker.Models;

namespace BeMusicSeeker.Views;

/// <summary>鍵配置の元鍵番号を左から順に並べて表示します。beatの5鍵・7鍵では、各数字を鍵番号で色分けした長方形に描きます。</summary>
/// <remarks>
/// 色は黒鍵（偶数）と白鍵（奇数）で固定し、テーマには追随しません。選択欄の項目にも同じ表示を使います。
/// 色付きの表示は文字として選択できないため、フォーカスを受け、ApplicationCommands.Copyで配置の数列全体をコピーできるようにします。色なしの表示は読取り専用の入力欄です。
/// 選択欄の項目と選択表示では <see cref="IsSelectable"/> を false にし、クリックとハイライトを選択欄へ渡すため、入力欄もフォーカスも持たない描画だけにします。
/// </remarks>
public sealed class PlaybackKeyArrangementView : ContentControl
{
    internal static readonly Brush BlackBackground = CreateBrush(0x43, 0x74, 0xB9);
    internal static readonly Brush BlackForeground = CreateBrush(0xFF, 0xFF, 0xFF);
    internal static readonly Brush WhiteBackground = CreateBrush(0xDE, 0xDF, 0xE3);
    internal static readonly Brush WhiteForeground = CreateBrush(0x30, 0x30, 0x30);

    /// <summary>表示する元鍵番号です。空なら何も描きません。</summary>
    public static readonly DependencyProperty KeysProperty = DependencyProperty.Register(
        nameof(Keys), typeof(IReadOnlyList<int>), typeof(PlaybackKeyArrangementView), new PropertyMetadata(null, (d, _) => ((PlaybackKeyArrangementView)d).Rebuild()));

    /// <summary>鍵番号で色分けするかです。</summary>
    public static readonly DependencyProperty IsColoredProperty = DependencyProperty.Register(
        nameof(IsColored), typeof(bool), typeof(PlaybackKeyArrangementView), new PropertyMetadata(false, (d, _) => ((PlaybackKeyArrangementView)d).Rebuild()));

    /// <summary>選択してコピーできる表示にするかです。false なら、入力を奪わない描画だけにします。</summary>
    public static readonly DependencyProperty IsSelectableProperty = DependencyProperty.Register(
        nameof(IsSelectable), typeof(bool), typeof(PlaybackKeyArrangementView), new PropertyMetadata(true, (d, _) => ((PlaybackKeyArrangementView)d).Rebuild()));

    static PlaybackKeyArrangementView()
    {
        FocusableProperty.OverrideMetadata(typeof(PlaybackKeyArrangementView), new FrameworkPropertyMetadata(true));
        IsTabStopProperty.OverrideMetadata(typeof(PlaybackKeyArrangementView), new FrameworkPropertyMetadata(true));
    }

    /// <summary>コピー操作と、クリックでのフォーカスを接続します。</summary>
    public PlaybackKeyArrangementView()
    {
        VerticalAlignment = VerticalAlignment.Center;
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy, (_, args) =>
        {
            if (IsSelectable && Sequence.Length > 0) { Clipboard.SetText(Sequence); }
            args.Handled = true;
        }, (_, args) =>
        {
            args.CanExecute = IsSelectable && Sequence.Length > 0;
            args.Handled = true;
        }));
        MouseLeftButtonDown += (_, _) =>
        {
            if (IsSelectable) { Focus(); }
        };
    }

    /// <summary>表示する元鍵番号です。</summary>
    public IReadOnlyList<int>? Keys
    {
        get => (IReadOnlyList<int>?)GetValue(KeysProperty);
        set => SetValue(KeysProperty, value);
    }

    /// <summary>鍵番号で色分けするかです。</summary>
    public bool IsColored
    {
        get => (bool)GetValue(IsColoredProperty);
        set => SetValue(IsColoredProperty, value);
    }

    /// <summary>選択してコピーできる表示にするかです。選択欄の項目では false にします。</summary>
    public bool IsSelectable
    {
        get => (bool)GetValue(IsSelectableProperty);
        set => SetValue(IsSelectableProperty, value);
    }

    /// <summary>コピーされる、保存と同じ書式の数列です。</summary>
    internal string Sequence => Keys is { Count: > 0 } keys ? PlaybackChartViewerSideSettings.FormatSequence([.. keys]) : "";

    private void Rebuild()
    {
        bool hasKeys = Keys is { Count: > 0 };
        // 自分でフォーカスを受けるのは、選択してコピーできる色付きの表示だけ。色なしは入力欄が受け、選択欄の項目は選択欄へ渡す。
        Focusable = IsTabStop = hasKeys && IsSelectable && IsColored;
        if (Keys is not { Count: > 0 } keys)
        {
            Content = null;
            return;
        }

        if (!IsColored)
        {
            if (!IsSelectable)
            {
                Content = new TextBlock { Text = Sequence, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
                return;
            }

            // 色なしの表示は、選択してコピーできる読取り専用の入力欄にします。コピーは入力欄が処理します。
            var box = new TextBox { Text = Sequence, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            if (TryFindResource("App.Canonical.CompactTextBoxStyle") is Style style) { box.Style = style; }
            Content = box;
            return;
        }

        var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (int key in keys)
        {
            bool black = key % 2 == 0;
            panel.Children.Add(new Border
            {
                Background = black ? BlackBackground : WhiteBackground,
                Margin = new Thickness(0, 0, 1, 0),
                MinWidth = 10,
                Child = new TextBlock
                {
                    Text = key.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    Foreground = black ? BlackForeground : WhiteForeground,
                    TextAlignment = TextAlignment.Center,
                    Padding = new Thickness(1, 0, 1, 0),
                },
            });
        }

        Content = panel;
    }

    private static Brush CreateBrush(byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
        brush.Freeze();
        return brush;
    }
}
