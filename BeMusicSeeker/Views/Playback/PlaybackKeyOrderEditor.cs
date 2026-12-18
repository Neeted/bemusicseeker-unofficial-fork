#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace BeMusicSeeker.Views;

/// <summary>数値指定の元鍵番号を、ドラッグとキーボードで並べ替える欄です。</summary>
/// <remarks>
/// ドラッグは挿入として扱い、離した位置へ鍵を移して間の鍵を詰めます。ドラッグ中は並びを即時に入れ替えて移動先を示します。
/// ドラッグを終えると、元と同じ並びでも数列欄を揃えるため <see cref="OrderCommitted"/> を一度だけ通知します。Escまたはマウスの捕捉を失ったら元に戻します。
/// キーボードでは←→で鍵を選び、Ctrl+←→で選んだ鍵を一つ移し、Ctrl+Home/Endで端へ移します。キー操作は一回ごとに通知します。
/// 保存と検査は通知先が行い、この欄は渡された並びを表示し直すまで、通知した並びを保ちます。
/// </remarks>
public sealed class PlaybackKeyOrderEditor : ContentControl
{
    /// <summary>表示する元鍵番号です。</summary>
    public static readonly DependencyProperty KeysProperty = DependencyProperty.Register(
        nameof(Keys), typeof(IReadOnlyList<int>), typeof(PlaybackKeyOrderEditor), new PropertyMetadata(null, (d, _) => ((PlaybackKeyOrderEditor)d).Reset()));

    /// <summary>beatの5鍵・7鍵と同じく、鍵番号で色分けするかです。</summary>
    public static readonly DependencyProperty IsColoredProperty = DependencyProperty.Register(
        nameof(IsColored), typeof(bool), typeof(PlaybackKeyOrderEditor), new PropertyMetadata(false, (d, _) => ((PlaybackKeyOrderEditor)d).Reset()));

    private readonly StackPanel tiles = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly List<int> order = [];
    private int cursor;
    private int dragIndex = -1;
    private Point dragStart;
    private bool dragging;
    private int[] beforeDrag = [];

    static PlaybackKeyOrderEditor()
    {
        FocusableProperty.OverrideMetadata(typeof(PlaybackKeyOrderEditor), new FrameworkPropertyMetadata(true));
        IsTabStopProperty.OverrideMetadata(typeof(PlaybackKeyOrderEditor), new FrameworkPropertyMetadata(true));
    }

    /// <summary>並べ替えの入力を接続します。</summary>
    public PlaybackKeyOrderEditor()
    {
        Content = tiles;
        VerticalAlignment = VerticalAlignment.Center;
        Background = Brushes.Transparent;
        GotKeyboardFocus += (_, _) => UpdateTiles();
        LostKeyboardFocus += (_, _) => UpdateTiles();
        DataContextChanged += (_, _) => CancelDrag();
        IsVisibleChanged += (_, args) =>
        {
            if (args.NewValue is false) { CancelDrag(); }
        };
    }

    /// <summary>ドラッグを離したとき、またはキーボードで移したときに、新しい並びを通知します。</summary>
    public event Action<int[]>? OrderCommitted;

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

    /// <summary>ドラッグ中かです。ドラッグ中のEscは、プレイヤー設定を閉じずに並べ替えだけを取り消します。</summary>
    internal bool IsDragging => dragIndex >= 0;

    /// <summary>キーボードで選んでいる鍵の位置です。</summary>
    internal int SelectedIndex => cursor;

    /// <summary>表示中の並びです。ドラッグ中は移動先を反映した並びです。</summary>
    internal IReadOnlyList<int> Order => order;

    /// <inheritdoc />
    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonDown(e);
        if (!BeginDrag(e.GetPosition(this), () => Focus())) { return; }
        CaptureMouse();
        e.Handled = true;
    }

    /// <inheritdoc />
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (dragIndex < 0 || !IsMouseCaptured) { return; }
        Point point = e.GetPosition(this);
        if (!dragging && Math.Abs(point.X - dragStart.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(point.Y - dragStart.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        DragTo(point.X);
    }

    /// <inheritdoc />
    protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonUp(e);
        if (dragIndex < 0) { return; }
        CompleteDrag();
        ReleaseMouseCapture();
        e.Handled = true;
    }

    /// <inheritdoc />
    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (dragIndex >= 0) { CancelDrag(); }
    }

    /// <inheritdoc />
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (HandleKeyDown(e.Key, Keyboard.Modifiers)) { e.Handled = true; }
    }

    /// <summary>押した位置を特定し、フォーカス移動で数列が確定した後、その位置の鍵を掴みます。</summary>
    /// <param name="point">押下した時点でのこの欄に対する座標です。</param>
    /// <param name="takeFocus">この欄へフォーカスを移します。直前まで編集中だった数列がここで確定することがあります。</param>
    /// <returns>掴んだ場合は真です。</returns>
    internal bool BeginDrag(Point point, Action takeFocus)
    {
        int index = TileAt(TranslatePoint(point, tiles));
        takeFocus();
        if (index < 0 || index >= order.Count || dragIndex >= 0) { return false; }
        dragStart = point;
        cursor = index;
        dragIndex = index;
        dragging = false;
        beforeDrag = [.. order];
        UpdateTiles();
        return true;
    }

    /// <summary>掴んだ鍵を、この欄の横位置 <paramref name="x"/> に対応する挿入位置へ移します。保存はしません。</summary>
    internal void DragTo(double x)
    {
        if (dragIndex < 0) { return; }
        dragging = true;
        // 掴んだ鍵を除いた各鍵の中心より右にあれば、その後ろへ挿入する。
        int target = 0;
        for (int i = 0; i < tiles.Children.Count; i++)
        {
            if (i == dragIndex || tiles.Children[i] is not FrameworkElement tile) { continue; }
            double center = tile.TranslatePoint(new Point(tile.ActualWidth / 2, 0), this).X;
            if (center < x) { target++; }
        }

        if (target != dragIndex) { Move(dragIndex, target); dragIndex = target; cursor = target; }
        UpdateTiles();
    }

    /// <summary>押下を終え、ドラッグが始まっていれば離した時点の並びを一度だけ通知します。</summary>
    internal void CompleteDrag()
    {
        if (dragIndex < 0) { return; }
        bool wasDragging = dragging;
        dragIndex = -1;
        dragging = false;
        UpdateTiles();
        if (wasDragging) { OrderCommitted?.Invoke([.. order]); }
    }

    /// <summary>Escや編集対象の変更でドラッグを取り消し、捕捉を解除します。掴む前の並びに戻し、保存は通知しません。</summary>
    /// <returns>取り消したドラッグがあった場合は真です。</returns>
    internal bool CancelDrag()
    {
        if (dragIndex < 0) { return false; }
        dragIndex = -1;
        dragging = false;
        order.Clear();
        order.AddRange(beforeDrag);
        cursor = Math.Clamp(cursor, 0, Math.Max(0, order.Count - 1));
        if (IsMouseCaptured) { ReleaseMouseCapture(); }
        UpdateTiles();
        return true;
    }

    /// <summary>キー入力を処理します。Escはドラッグの取消、←→/Home/Endは選択、Ctrl付きは選んだ鍵の移動と通知です。</summary>
    /// <returns>処理した場合は真です。</returns>
    internal bool HandleKeyDown(Key key, ModifierKeys modifiers)
    {
        if (key == Key.Escape) { return CancelDrag(); }
        if (order.Count == 0) { return false; }

        int target = key switch
        {
            Key.Left => cursor - 1,
            Key.Right => cursor + 1,
            Key.Home => 0,
            Key.End => order.Count - 1,
            _ => -1,
        };
        if (target < 0 || target >= order.Count || dragIndex >= 0) { return false; }
        if ((modifiers & ModifierKeys.Control) != 0 && target != cursor)
        {
            Move(cursor, target);
            cursor = target;
            UpdateTiles();
            OrderCommitted?.Invoke([.. order]);
            return true;
        }

        cursor = target;
        UpdateTiles();
        return true;
    }

    private void Move(int from, int to)
    {
        int key = order[from];
        order.RemoveAt(from);
        order.Insert(to, key);
    }

    private int TileAt(Point point)
    {
        for (int i = 0; i < tiles.Children.Count; i++)
        {
            if (tiles.Children[i] is FrameworkElement tile)
            {
                double left = tile.TranslatePoint(default, tiles).X;
                if (point.X >= left && point.X < left + tile.ActualWidth + tile.Margin.Right) { return i; }
            }
        }

        return -1;
    }

    private void Reset()
    {
        if (dragIndex >= 0)
        {
            // 同じ確定順が再通知されただけなら移動途中の表示を保つ。確定順の変更は旧操作より優先する。
            if (Keys is { } current && beforeDrag.SequenceEqual(current)) { UpdateTiles(); return; }
            CancelDrag();
        }
        order.Clear();
        if (Keys is { } keys) { order.AddRange(keys); }
        cursor = Math.Clamp(cursor, 0, Math.Max(0, order.Count - 1));
        UpdateTiles();
    }

    private void UpdateTiles()
    {
        // タイルは鍵番号ではなく位置に対応する。数列を確定しても既に配置した枠を保ち、
        // 続けて押した鍵と挿入先を、次のレイアウトを待たずに同じ座標で操作できるようにする。
        if (tiles.Children.Count > order.Count) { tiles.Children.RemoveRange(order.Count, tiles.Children.Count - order.Count); }
        while (tiles.Children.Count < order.Count)
        {
            tiles.Children.Add(new Border
            {
                Margin = new Thickness(0, 0, 1, 0),
                MinWidth = 14,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.SizeWE,
                Child = new TextBlock
                {
                    TextAlignment = TextAlignment.Center,
                    Padding = new Thickness(2, 1, 2, 1),
                },
            });
        }

        bool focused = IsKeyboardFocused;
        for (int i = 0; i < order.Count; i++)
        {
            var tile = (Border)tiles.Children[i];
            var text = (TextBlock)tile.Child;
            int key = order[i];
            text.Text = key.ToString(CultureInfo.InvariantCulture);
            bool black = key % 2 == 0;
            if (IsColored)
            {
                tile.Background = black ? PlaybackKeyArrangementView.BlackBackground : PlaybackKeyArrangementView.WhiteBackground;
                text.Foreground = black ? PlaybackKeyArrangementView.BlackForeground : PlaybackKeyArrangementView.WhiteForeground;
                tile.BorderBrush = tile.Background;
            }
            else
            {
                tile.SetResourceReference(Border.BackgroundProperty, "App.ControlBackgroundBrush");
                tile.SetResourceReference(Border.BorderBrushProperty, "App.BorderBrush");
                text.SetResourceReference(TextBlock.ForegroundProperty, "App.TextBrush");
            }

            if ((focused || dragIndex >= 0) && i == cursor)
            {
                tile.SetResourceReference(Border.BorderBrushProperty, "App.InputFocusBorderBrush");
            }

            tile.Opacity = dragging && i == dragIndex ? 0.55 : 1;
        }
    }
}
