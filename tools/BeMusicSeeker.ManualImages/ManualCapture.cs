using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;

namespace BeMusicSeeker.ManualImages;

/// <summary>表示中の実画面を 96 DPI の PNG として今回の言語の出力先に保存します。</summary>
internal sealed partial class ManualCapture(CultureInfo culture, string outputDirectory)
{
    /// <summary>見本と製品の表示に共通の撮影言語です。</summary>
    internal CultureInfo Culture { get; } = culture;

    /// <summary>表示中の本番ビューから、操作・撮影する名前付き要素を取得します。</summary>
    internal static T Find<T>(FrameworkElement view, string name) where T : FrameworkElement
        => view.FindName(name) as T ?? throw new InvalidOperationException($"表示部品 {name} が見つかりません。");

    /// <summary>テンプレートやポップアップの中で実際に生成された表示要素を探索します。</summary>
    internal static IEnumerable<T> VisualChildren<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) { yield return match; }
            foreach (T nested in VisualChildren<T>(child)) { yield return nested; }
        }
    }

    /// <summary>説明対象の画面状態が成立していない場合に撮影を停止します。</summary>
    internal static void Require(bool condition, string message)
    {
        if (!condition) { throw new InvalidOperationException(message); }
    }

    /// <summary>実際の表示要素を撮影し、子要素を指定した場合は画面内に見えるその部分を保存します。</summary>
    internal void Save(string id, FrameworkElement visual, FrameworkElement? region = null) => Render(id, visual, region, []);

    /// <summary>別の表示ツリーを持つメニュー等を、背景上の指定位置に重ねて保存します。</summary>
    internal void SaveWithPopup(string id, FrameworkElement background, FrameworkElement popup, Point anchor)
        => SaveWithPopups(id, background, (popup, anchor));

    /// <summary>階層メニューの各表示ツリーを背景からの DIP 座標に順に描きます。</summary>
    internal void SaveWithPopups(string id, FrameworkElement background, params (FrameworkElement Popup, Point Anchor)[] overlays)
        => Render(id, background, null, overlays);

    /// <summary>再生面のバックバッファーをWPFの配置位置に重ね、必要なシーク装飾と一緒に保存します。</summary>
    internal void SavePlayback(string id, FrameworkElement panel, BitmapSource frame, FrameworkElement? region = null,
        params (FrameworkElement Popup, Point Anchor)[] overlays)
    {
        FrameworkElement host = Find<FrameworkElement>(panel, "gridInternalPlayerHost");
        Render(id, panel, region, overlays, frame, new Rect(host.TranslatePoint(new Point(), panel), host.RenderSize));
    }

    private void Render(string id, FrameworkElement background, FrameworkElement? region, (FrameworkElement Popup, Point Anchor)[] overlays,
        BitmapSource? frame = null, Rect frameBounds = default)
    {
        Console.WriteLine($"{Culture.Name} {id}");
        TestUiDispatcherHost.ProcessQueuedPresentation();
        if (!Equals(ResourceService.Current.DisplayCulture, Culture))
        {
            throw new InvalidOperationException($"{id}: 表示言語が {Culture.Name} と一致しません。");
        }
        FrameworkElement content = ContentOf(background);
        var drawing = new DrawingVisual();
        var bounds = new Rect(content.RenderSize);
        Rect area = region is null ? bounds : new Rect(region.TranslatePoint(new Point(), content), region.RenderSize);
        area.Intersect(bounds);
        Require(!area.IsEmpty && area.Width > 0 && area.Height > 0, $"撮影範囲 {id} が表示されていません。");
        using (DrawingContext context = drawing.RenderOpen())
        {
            context.PushTransform(new TranslateTransform(-area.X, -area.Y));
            context.DrawRectangle(Brushes.White, null, bounds);
            Paint(context, content, bounds);
            if (frame is not null) { context.DrawImage(frame, frameBounds); }
            foreach ((FrameworkElement? popup, Point anchor) in overlays)
            {
                FrameworkElement overlay = ContentOf(popup);
                var overlayBounds = new Rect(anchor, overlay.RenderSize);
                // 反復区間の装飾は、つまみの半幅だけ撮影範囲を越えるシーク部品の上に描かれる。
                // 画面に写るのは装飾が実際に描いた範囲だけなので、その範囲を背景と照合する。
                Rect localBounds = overlay is Adorner ? VisualTreeHelper.GetContentBounds(overlay) : new Rect(overlay.RenderSize);
                Rect captureBounds = bounds;
                captureBounds.Offset(-anchor.X, -anchor.Y);
                if (localBounds.IsEmpty || !captureBounds.Contains(localBounds))
                {
                    throw new InvalidOperationException($"{id}: 重ねる表示 {localBounds} が撮影範囲 {captureBounds} に収まりません。");
                }
                // 再生面内の反復範囲はバックバッファーに含まれています。面外だけ実ウィンドウの装飾層を補います。
                bool outsideFrame = frame is not null && overlay is Adorner;
                if (outsideFrame)
                {
                    context.PushClip(new CombinedGeometry(GeometryCombineMode.Exclude,
                        new RectangleGeometry(bounds), new RectangleGeometry(frameBounds)));
                }
                Paint(context, overlay, overlayBounds);
                if (outsideFrame) { context.Pop(); }
            }
            context.Pop();
        }
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(area.Width), (int)Math.Ceiling(area.Height),
            96, 96, PixelFormats.Pbgra32);
        bitmap.Render(drawing);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = new FileStream(Path.Combine(outputDirectory, $"{id}.png"), FileMode.CreateNew);
        encoder.Save(file);
    }

    private static FrameworkElement ContentOf(FrameworkElement element)
    {
        // Windows のタイトルバーを除く。WPF が実際に配置したクライアント領域を撮影する。
        FrameworkElement content = element is Window { Content: FrameworkElement client } ? client : element;
        content.UpdateLayout();
        if (!content.IsVisible || content.ActualWidth <= 0 || content.ActualHeight <= 0)
        {
            throw new InvalidOperationException($"撮影対象 {content.GetType().Name} が表示されていません。");
        }
        return content;
    }

    private static void Paint(DrawingContext context, FrameworkElement element, Rect destination)
    {
        if (element is Adorner)
        {
            // 装飾層は親の座標変換を持つ。表示時に描かれた図形を、背景上の実位置へ写す。
            DrawingGroup drawing = VisualTreeHelper.GetDrawing(element);
            if (drawing is null || drawing.Bounds.IsEmpty)
            {
                throw new InvalidOperationException("画面の装飾がまだ描画されていません。");
            }
            context.PushTransform(new TranslateTransform(destination.X, destination.Y));
            context.DrawDrawing(drawing);
            context.Pop();
            return;
        }
        var brush = new VisualBrush(element)
        {
            ViewboxUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(element.RenderSize),
            Stretch = Stretch.Fill
        };
        context.DrawRectangle(brush, null, destination);
    }
}
