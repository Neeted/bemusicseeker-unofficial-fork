#nullable enable
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BeMusicSeeker.Models;

namespace BeMusicSeeker.Views;

public partial class PlaybackPanelView
{
    private PlaybackViewerSeekOverlay? nativeSeekOverlay;
    private DispatcherOperation? nativeSeekUpdate;
    private SeekOverlayState? capturedSeekState;
    private TextBlock? seekTime;
    private AdornerLayer? seekAdornerLayer;

    private void ObserveSeekTime(TextBlock? element)
    {
        if (ReferenceEquals(seekTime, element)) { return; }
        if (seekTime is not null) { seekTime.IsVisibleChanged -= SeekTimeVisibilityChanged; }
        seekTime = element;
        if (seekTime is not null) { seekTime.IsVisibleChanged += SeekTimeVisibilityChanged; }
    }

    private void SeekTimeVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) =>
        RequestNativeSeekOverlay();

    private void SeekKeyboardFocusChanged(object sender, DependencyPropertyChangedEventArgs e) =>
        RequestNativeSeekOverlay(afterFocusChange: true);

    private void InvalidateNativeSeekOverlay()
    {
        // A・Bの変更には、範囲の矩形を保って有効状態の濃さだけが変わる場合もあります。
        capturedSeekState = null;
        RequestNativeSeekOverlay();
    }

    private void RequestNativeSeekOverlay(bool afterFocusChange = false)
    {
        if (nativeSeekOverlay is not { } overlay || nativeSeekUpdate is not null || !CanShowNativeViewer) { return; }
        try
        {
            // フォーカス変更の通知中は、WPFが現在の入力機器に応じて装飾を着脱する前の場合があります。
            if (!afterFocusChange && ReadSeekOverlayState() == capturedSeekState) { return; }
            // 値・Trackの配置・装飾層の描画が一緒に動くときは、WPFが更新を終えた一枚だけを渡します。
            nativeSeekUpdate = Dispatcher.InvokeAsync(() =>
            {
                nativeSeekUpdate = null;
                if (ReferenceEquals(nativeSeekOverlay, overlay) && CanShowNativeViewer)
                {
                    try { UpdateNativeSeekOverlay(overlay); }
                    catch (Exception failure) { NativeViewerFailed(failure); }
                }
            }, DispatcherPriority.Loaded);
        }
        catch (Exception failure) { NativeViewerFailed(failure); }
    }

    private void UpdateNativeSeekOverlay(PlaybackViewerSeekOverlay overlay)
    {
        if (sliderPlayer.IsVisible && (!IsViewerLayoutReady(sliderPlayer)
            || practiceLoopAdorner is { IsVisible: true } pending && !IsViewerLayoutReady(pending))) { return; }
        SeekOverlayState state = ReadSeekOverlayState();
        if (state == capturedSeekState) { return; }
        capturedSeekState = state;
        PlaybackViewerSeekOverlay.Frame? frame = CaptureSeekOverlay(state);
        if (ReferenceEquals(nativeSeekOverlay, overlay)) { overlay.Latest = frame; }
    }

    private SeekOverlayState ReadSeekOverlayState()
    {
        if (!sliderPlayer.IsVisible) { return default; }
        bool chrome = viewerDensitySurface.Visibility != Visibility.Visible;
        Thumb? thumb = (sliderPlayer.Template?.FindName("PART_Track", sliderPlayer) as Track)?.Thumb;
        if (thumb is null || seekTime is null || !thumb.IsAncestorOf(seekTime))
        {
            ObserveSeekTime(thumb is null ? null : WPFUtil.FindVisualChild<TextBlock>(thumb, "SeekThumbTime"));
        }
        TextBlock? time = seekTime is { IsVisible: true } ? seekTime : null;
        Rect viewport = new(gridInternalPlayerHost.RenderSize);
        SeekAdorner[] adorners = ReadSeekAdorners(viewport, out Rect adornerCrop);
        if (!chrome && time is null && adorners.Length == 0) { return default; }
        Rect sliderBounds = Rect.Empty;
        Rect sliderCrop = Rect.Empty;
        if (chrome || time is not null)
        {
            // RenderSizeには、Thumbから負の余白へ出る時刻の文字が含まれません。
            sliderBounds = SeekVisualBounds(sliderPlayer);
            Rect visible = !chrome && time is not null ? SeekBoundsInViewer(time, VisualTreeHelper.GetDescendantBounds(time)) : sliderBounds;
            sliderCrop = Rect.Intersect(visible, viewport);
        }
        var crop = Rect.Union(sliderCrop, adornerCrop);
        if (crop.IsEmpty || crop.Width <= 0 || crop.Height <= 0) { return default; }

        // 密度表示で時刻が隠れている間は、透明なThumbの移動を画像更新として扱いません。
        if (sliderCrop.IsEmpty) { thumb = null; }
        return new SeekOverlayState(crop, sliderBounds, sliderCrop, thumb,
            thumb is null ? Rect.Empty : ViewerBounds(thumb), time?.Text,
            chrome && sliderPlayer.IsMouseOver, chrome && thumb?.IsMouseOver == true, chrome && thumb?.IsDragging == true,
            sliderPlayer.IsEnabled, adorners, VisualTreeHelper.GetDpi(gridInternalPlayerHost), AppThemeService.Version);
    }

    private SeekAdorner[] ReadSeekAdorners(Rect viewport, out Rect crop)
    {
        crop = Rect.Empty;
        seekAdornerLayer ??= AdornerLayer.GetAdornerLayer(sliderPlayer);
        if (seekAdornerLayer is not { } layer) { return []; }
        // 装飾を追加した順と、実際に描くZ順は必ずしも一致しません。装飾層のvisual子を背面から辿ります。
        SeekAdorner[] previous = capturedSeekState?.Adorners ?? [];
        List<SeekAdorner>? changed = null;
        int count = 0;
        int childCount = VisualTreeHelper.GetChildrenCount(layer);
        for (int i = 0; i < childCount; i++)
        {
            if (VisualTreeHelper.GetChild(layer, i) is not Adorner { IsVisible: true } adorner
                || !ReferenceEquals(adorner.AdornedElement, sliderPlayer) || !IsViewerLayoutReady(adorner)) { continue; }
            Rect bounds = SeekVisualBounds(adorner);
            var visible = Rect.Intersect(bounds, viewport);
            if (visible.IsEmpty || visible.Width <= 0 || visible.Height <= 0) { continue; }
            crop.Union(visible);
            var next = new SeekAdorner(adorner, bounds);
            if (changed is null && (count >= previous.Length || previous[count] != next))
            {
                changed = [.. previous.AsSpan(0, count)];
            }
            changed?.Add(next);
            count++;
        }
        // 同じ表示・配置が続くLayoutUpdatedでは配列も採取画像も使い回します。
        if (changed is not null) { return [.. changed]; }
        return count == previous.Length ? previous : previous[..count];
    }

    private Rect SeekVisualBounds(Visual visual)
    {
        Rect content = VisualTreeHelper.GetDescendantBounds(visual);
        if (VisualTreeHelper.GetClip(visual) is { } clip) { content.Intersect(clip.Bounds); }
        return SeekBoundsInViewer(visual, content);
    }

    private Rect SeekBoundsInViewer(Visual visual, Rect bounds) => bounds.IsEmpty
        ? Rect.Empty : visual.TransformToVisual(gridInternalPlayerHost).TransformBounds(bounds);

    private PlaybackViewerSeekOverlay.Frame? CaptureSeekOverlay(SeekOverlayState state)
    {
        if (state.Crop.Width <= 0 || state.Crop.Height <= 0) { return null; }
        Rect aligned = AlignViewerPixels(state.Crop, state.Dpi, out int width, out int height);
        var visual = new DrawingVisual();
        using (DrawingContext context = visual.RenderOpen())
        {
            context.PushTransform(new TranslateTransform(-aligned.X, -aligned.Y));
            if (!state.SliderCrop.IsEmpty)
            {
                // 子孫全体をその実描画矩形へ等倍で写し、元のテンプレートと重なり順を保ちます。
                context.PushClip(new RectangleGeometry(state.SliderCrop));
                DrawSeekVisual(context, sliderPlayer, state.SliderBounds);
                context.Pop();
            }
            foreach (SeekAdorner decoration in state.Adorners)
            {
                DrawSeekVisual(context, decoration.Visual, decoration.Bounds);
            }
            context.Pop();
        }
        var bitmap = new RenderTargetBitmap(width, height, state.Dpi.PixelsPerInchX, state.Dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return new PlaybackViewerSeekOverlay.Frame(bitmap, aligned);
    }

    private static void DrawSeekVisual(DrawingContext context, Visual visual, Rect bounds)
    {
        var brush = new VisualBrush(visual) { AutoLayoutContent = false, Stretch = Stretch.Fill };
        context.DrawRectangle(brush, null, bounds);
    }

    private readonly record struct SeekAdorner(Adorner Visual, Rect Bounds);

    private readonly record struct SeekOverlayState(Rect Crop, Rect SliderBounds, Rect SliderCrop,
        Thumb? Thumb, Rect ThumbBounds, string? TimeText, bool SliderHover, bool ThumbHover, bool Dragging, bool Enabled,
        SeekAdorner[] Adorners, DpiScale Dpi, int Theme);
}
