#nullable enable
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BeMusicSeeker.Models;
using Vortice;
using Vortice.Direct2D1;
using Color4 = Vortice.Mathematics.Color4;

namespace BeMusicSeeker.Views;

internal sealed partial class PlaybackChartRenderer
{
    private const int AtlasPadding = 2;
    private const int WhiteTileSize = 3;
    private const double PmsHeadExtraWidth = 0.10;
    private static readonly RawRect WhiteTile = new(0, 0, WhiteTileSize, WhiteTileSize);

    private readonly PlaybackViewerBitmap noteAtlas;
    private readonly NoteTiles[] noteTiles = new NoteTiles[53];
    private Dictionary<NoteMaterial, SpriteRegion> noteRegions = [];
    private DpiScale atlasDpi;
    private ID2D1SpriteBatch? noteBatch;
    private RawRectF[] destinations = [];
    private RawRect[] sources = [];
    private Color4[] tints = [];
    private int spriteCount;

    /// <summary>
    /// 譜面幅で決まる各レーンのノーツの画素幅と、整数画素にした厚さで頭の絵を用意します。
    /// 拍での拡大・表情の切替は同じアトラスの描画矩形と参照先だけを変えます。
    /// </summary>
    private void PrepareNoteAtlas(PlaybackChartViewerLanes currentLayout, PlaybackChartViewerSettings currentSettings,
        double chartWidth, DpiScale currentDpi)
    {
        PlaybackChartViewerNoteSkin style = currentSettings.Skin.NoteSkin;
        bool pop = style is PlaybackChartViewerNoteSkin.Pop or PlaybackChartViewerNoteSkin.PopStatic;
        bool bar = style is PlaybackChartViewerNoteSkin.PmsBeat or PlaybackChartViewerNoteSkin.PmsBeatPulse;
        bool needsTint = style is PlaybackChartViewerNoteSkin.Simple or PlaybackChartViewerNoteSkin.PmsSimple;
        var geometry = PlaybackHeadGeometry.For(currentSettings.Skin, currentDpi.DpiScaleY);
        double thickness = currentSettings.Skin.NoteThickness;
        int unit = PhysicalLength(thickness, currentDpi.DpiScaleY);
        (double left, double fieldWidth, double xScale) = Fit(currentLayout, chartWidth);
        (int Left, int Right)? pmsField = currentLayout.IsPopn ? Columns(left, fieldWidth) : null;
        var materials = new HashSet<NoteMaterial>();
        var laneMaterials = new List<(int Lane, NoteMaterial Head, NoteMaterial Mine, NoteMaterial Outline, PmsHeadSpan? PmsHead)>();
        bool pmsHeads = currentLayout.IsPopn && currentSettings.Skin.CenteredHeads;
        foreach (PlaybackChartViewerLane lane in currentLayout.Lanes)
        {
            double width = lane.NoteWidth(currentSettings) * xScale;
            (int noteLeft, int noteRight) = NoteColumns(lane, currentSettings, left, xScale, pmsField);
            int pixels = noteRight - noteLeft;
            PmsHeadSpan? pmsHead = pmsHeads
                ? PreparePmsHeadSpan(lane, (left + (lane.X + lane.Width / 2) * xScale) * currentDpi.DpiScaleX,
                    width * currentDpi.DpiScaleX, noteLeft, noteRight)
                : null;
            Brush brush = pop || needsTint ? Brushes.White : bar
                ? PlaybackChartViewerNoteBrushes.PmsBeat(lane.Color)
                : PlaybackChartViewerNoteBrushes.GetBeat(style, lane.Color);
            // POPは横だけ縮めた既存の絵ではなく、安静時の直径で円弧と陰影を生成します。
            int headPixels = pmsHead is { } span ? PixelLength(span.Width) : pixels;
            var head = new NoteMaterial(headPixels, geometry.Height, brush, PopColor: pop ? lane.Color : 0);
            var mine = new NoteMaterial(pixels, unit, Brushes.White);
            var outline = new NoteMaterial(pixels, unit, Brushes.White,
                PhysicalLength(Math.Min(xScale, width / 3), currentDpi.DpiScaleX),
                PhysicalLength(Math.Min(1, thickness / 3), currentDpi.DpiScaleY));
            materials.Add(head);
            if (pop) { materials.Add(head with { Closed = true }); }
            materials.Add(mine);
            if (currentSettings.Skin.ShowInvisible)
            {
                materials.Add(outline);
            }

            laneMaterials.Add((lane.Input, head, mine, outline, pmsHead));
        }

        noteBatch ??= target.CreateSpriteBatch();
        if (atlasDpi.DpiScaleX != currentDpi.DpiScaleX || atlasDpi.DpiScaleY != currentDpi.DpiScaleY
            || !materials.SetEquals(noteRegions.Keys))
        {
            PrepareAtlasImage(materials, currentDpi);
        }

        Array.Clear(noteTiles);
        foreach ((int lane, NoteMaterial head, NoteMaterial mine, NoteMaterial outline, PmsHeadSpan? pmsHead) in laneMaterials)
        {
            noteRegions.TryGetValue(outline, out SpriteRegion outlineTile);
            SpriteRegion closed = pop ? noteRegions[head with { Closed = true }] : default;
            noteTiles[lane] = new NoteTiles(noteRegions[head], closed, noteRegions[mine], outlineTile, needsTint, pmsHead);
        }
    }

    /// <summary>ノーツ幅率を適用した幅から、配置先の段に応じた安静幅を物理画素単位で求めます。</summary>
    private static PmsHeadSpan PreparePmsHeadSpan(PlaybackChartViewerLane lane, double center, double width, int left, int right)
    {
        if (right - left == 1)
        {
            // 正幅が外周に丸まる場合も、前もって場内に確保した画素の中央を使います。
            return new(left + 0.5, 1, 1);
        }

        // 量子化した境界を越えない範囲で、安静時と拍頭の中心を共通にします。
        double limit = Math.Max(1, 2 * Math.Min(center - left, right - center));
        return new(center, Math.Clamp(width / (lane.IsPmsUpper ? 1.21 : 1.10), 1, limit), limit);
    }

    private void PrepareAtlasImage(HashSet<NoteMaterial> materials, DpiScale dpi)
    {
        // 色乗算する胴・強調・不可視枠用の白セルと、幅ごとに絵を確定した頭を一枚にまとめます。
        var regions = new Dictionary<NoteMaterial, SpriteRegion>(materials.Count);
        int limit = checked((int)target.MaximumBitmapSize);
        int x = WhiteTileSize;
        int y = 0;
        int atlasWidth = x;
        int rowHeight = WhiteTileSize;
        foreach (NoteMaterial material in materials)
        {
            int width = material.Width + 2 * AtlasPadding;
            int height = material.Height + 2 * AtlasPadding;
            if (x + width > limit)
            {
                y += rowHeight;
                x = 0;
                rowHeight = 0;
            }

            var source = new RawRect(x, y, x + width, y + height);
            regions.Add(material, new SpriteRegion(source, width, height));
            x += width;
            atlasWidth = Math.Max(atlasWidth, x);
            rowHeight = Math.Max(rowHeight, height);
        }

        int atlasHeight = y + rowHeight;
        if (atlasWidth > limit || atlasHeight > limit)
        {
            throw new InvalidOperationException("ノーツのアトラスが描画先の最大寸法を超えています。");
        }

        BitmapSource image = CaptureTexture(atlasWidth, atlasHeight, dc =>
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, WhiteTileSize, WhiteTileSize));
            foreach ((NoteMaterial material, SpriteRegion region) in regions)
            {
                var bounds = new Rect(region.Source.Left + AtlasPadding, region.Source.Top + AtlasPadding,
                    material.Width, material.Height);
                if (material.OutlineX > 0 && (2 * material.OutlineX >= material.Width || 2 * material.OutlineY >= material.Height))
                {
                    // 最小1画素の枠が向かい合う辺と重なるほど薄い頭では、中を抜かずに全面を枠にします。
                    dc.DrawRectangle(Brushes.White, null, bounds);
                }
                else if (material.OutlineX > 0)
                {
                    double edgeX = material.OutlineX;
                    double edgeY = material.OutlineY;
                    double middleHeight = bounds.Height - 2 * edgeY;
                    dc.DrawRectangle(Brushes.White, null, new Rect(bounds.X, bounds.Y, bounds.Width, edgeY));
                    dc.DrawRectangle(Brushes.White, null, new Rect(bounds.X, bounds.Bottom - edgeY, bounds.Width, edgeY));
                    dc.DrawRectangle(Brushes.White, null, new Rect(bounds.X, bounds.Y + edgeY, edgeX, middleHeight));
                    dc.DrawRectangle(Brushes.White, null, new Rect(bounds.Right - edgeX, bounds.Y + edgeY, edgeX, middleHeight));
                }
                else if (material.PopColor != 0)
                {
                    dc.DrawImage(PlaybackChartViewerNoteBrushes.Pop(material.Width, material.Height, material.PopColor, material.Closed), bounds);
                }
                else
                {
                    dc.DrawRectangle(material.Brush, null, bounds);
                }
            }
        });

        noteAtlas.SetSource(image);
        noteRegions = regions;
        atlasDpi = dpi;
    }

    /// <summary>POPとPMS-beatの可視幅だけを、同じ中心で安静時の幅から拡大します。</summary>
    /// <remarks>横のソースの余白を除き、ノーツの部分だけを伸ばします。縦は従来と同じ余白・倍率で打点を保ちます。</remarks>
    private void AddPmsHead(SpriteRegion sprite, PmsHeadSpan span, int tint, int top)
    {
        double halfWidth = Math.Min(span.Limit, span.Width * (1 + PmsHeadExtraWidth * frame.Pulse)) / 2;
        double dy = sprite.Height * PlaybackHeadGeometry.ExtraHeight * frame.Pulse / 2;
        double y = top - AtlasPadding;
        var content = new RawRect(sprite.Source.Left + AtlasPadding, sprite.Source.Top,
            sprite.Source.Right - AtlasPadding, sprite.Source.Bottom);
        AddSprite(new RawRectF((float)((span.Center - halfWidth) / dpi.DpiScaleX), (float)((y - dy) / dpi.DpiScaleY),
            (float)((span.Center + halfWidth) / dpi.DpiScaleX), (float)((y + sprite.Height + dy) / dpi.DpiScaleY)), content, tint);
    }

    /// <summary>頭の絵を、左上の物理画素の位置へ拡縮せずに置きます。</summary>
    private void AddTile(SpriteRegion sprite, int tint, int left, int top)
        => AddSprite(PixelRectangle(left - AtlasPadding, top - AtlasPadding, sprite.Width, sprite.Height), sprite.Source, tint);

    /// <summary>白セルを色乗算し、物理画素の範囲を均一な濃さで塗ります。</summary>
    private void AddSolid(int color, int left, int right, int top, int bottom)
    {
        if (right > left && bottom > top)
        {
            AddSprite(PixelRectangle(left, top, right - left, bottom - top), WhiteTile, color);
        }
    }

    private RawRectF PixelRectangle(int left, int top, int width, int height)
        => new((float)(left / dpi.DpiScaleX), (float)(top / dpi.DpiScaleY),
            (float)((left + width) / dpi.DpiScaleX), (float)((top + height) / dpi.DpiScaleY));

    private void AddSprite(RawRectF destination, RawRect source, int color)
    {
        if (spriteCount == destinations.Length)
        {
            int capacity = Math.Max(128, checked(spriteCount * 2));
            Array.Resize(ref destinations, capacity);
            Array.Resize(ref sources, capacity);
            Array.Resize(ref tints, capacity);
        }

        destinations[spriteCount] = destination;
        sources[spriteCount] = source;
        tints[spriteCount] = Rgb(color);
        spriteCount++;
    }

    private void SubmitNotes()
    {
        if (spriteCount == 0)
        {
            return;
        }

        if (noteBatch is not { } batch || noteAtlas.Bitmap is not { } image)
        {
            throw new InvalidOperationException("ノーツの描画資源が準備されていません。");
        }

        // 拍拡大する頭だけを線形補間で拡縮し、他の素材は整数画素の境界に置きます。
        // Direct2DのSpriteBatchはAliasedを要求するため、この呼出しの周囲だけ切り替えます。
        const uint rectangleStride = 4 * sizeof(float);
        const uint colorStride = 4 * sizeof(float);
        batch.Clear();
        batch.AddSprites((uint)spriteCount, destinations, sources, tints, [], rectangleStride, rectangleStride, colorStride, 0);
        AntialiasMode previous = target.AntialiasMode;
        try
        {
            target.AntialiasMode = AntialiasMode.Aliased;
            target.DrawSpriteBatch(batch, 0, (uint)spriteCount, image, BitmapInterpolationMode.Linear, SpriteOptions.ClampToSourceRectangle);
        }
        finally
        {
            target.AntialiasMode = previous;
        }
    }

    /// <summary>既定の寸法、配色と表情でアトラスの共有可否を判定します。拍の位相は含みません。</summary>
    private readonly record struct NoteMaterial(int Width, int Height, Brush Brush,
        int OutlineX = 0, int OutlineY = 0, int PopColor = 0, bool Closed = false);

    /// <summary>アトラス上の範囲と、透明な余白を含む物理画素の寸法です。</summary>
    private readonly record struct SpriteRegion(RawRect Source, int Width, int Height);

    /// <summary>PMSの頭を置く物理画素の中心と可視幅、および丸めたノーツ範囲を越えない上限幅です。</summary>
    private readonly record struct PmsHeadSpan(double Center, double Width, double Limit);

    private readonly record struct NoteTiles(SpriteRegion Head, SpriteRegion Closed, SpriteRegion Mine, SpriteRegion Outline, bool NeedsTint,
        PmsHeadSpan? PmsHead);
}
