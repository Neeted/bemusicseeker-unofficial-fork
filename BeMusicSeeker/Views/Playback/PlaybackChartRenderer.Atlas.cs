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
    private static readonly RawRect WhiteTile = new(0, 0, WhiteTileSize, WhiteTileSize);

    private readonly PlaybackViewerBitmap noteAtlas;
    private readonly NoteTiles[] noteTiles = new NoteTiles[53];
    private readonly Dictionary<int, Brush> pmsColors = [];
    private Dictionary<NoteMaterial, SpriteRegion> noteRegions = [];
    private DpiScale atlasDpi;
    private ID2D1SpriteBatch? noteBatch;
    private RawRectF[] destinations = [];
    private RawRect[] sources = [];
    private Color4[] tints = [];
    private int spriteCount;

    /// <summary>
    /// 譜面幅で決まる各レーンのノーツの画素幅と、整数画素にした厚さで頭の絵を用意します。
    /// 描画時は同じ画素の範囲へ拡縮せずに置くため、頭の縁は補間されません。
    /// </summary>
    private void PrepareNoteAtlas(PlaybackChartViewerLanes currentLayout, PlaybackChartViewerSettings currentSettings,
        double chartWidth, DpiScale currentDpi)
    {
        PlaybackChartViewerNoteSkin? style = currentSettings.GetBeatNoteSkin(currentLayout.IsPopn);
        bool pms = currentSettings.ShowsPmsNoteBands(currentLayout.IsPopn);
        PlaybackChartViewerNoteSkin? decoration = style == PlaybackChartViewerNoteSkin.Simple ? null : style;
        bool needsTint = !pms && decoration is null;
        double thickness = currentSettings.NoteThickness;
        int unit = PhysicalLength(thickness, currentDpi.DpiScaleY);
        (double left, _, double xScale) = Fit(currentLayout, chartWidth);
        var materials = new HashSet<NoteMaterial>();
        var laneMaterials = new List<(int Lane, NoteMaterial Head, NoteMaterial Mine, NoteMaterial Outline)>();
        foreach (PlaybackChartViewerLane lane in currentLayout.Lanes)
        {
            double width = lane.NoteWidth(currentSettings) * xScale;
            (int noteLeft, int noteRight) = Columns(left + lane.NoteX(currentSettings) * xScale, width);
            int pixels = noteRight - noteLeft;
            Brush brush = pms ? GetPmsColor(lane.Color) : decoration is { } selected
                ? PlaybackChartViewerNoteBrushes.GetBeat(selected, lane.Color) : Brushes.White;
            // 角半径はレーンの自然幅からではなく、横縮小後に表示する幅から求めます。
            double radius = pms ? Math.Min(6, Math.Min(width / 2, 1.5 * thickness)) : 0;
            var head = new NoteMaterial(pixels, pms ? 3 * unit : unit, radius, brush);
            var mine = new NoteMaterial(pixels, unit, 0, Brushes.White);
            var outline = new NoteMaterial(pixels, unit, 0, Brushes.White,
                PhysicalLength(Math.Min(xScale, width / 3), currentDpi.DpiScaleX),
                PhysicalLength(Math.Min(1, thickness / 3), currentDpi.DpiScaleY));
            materials.Add(head);
            materials.Add(mine);
            if (currentSettings.ShowInvisible)
            {
                materials.Add(outline);
            }

            laneMaterials.Add((lane.Input, head, mine, outline));
        }

        noteBatch ??= target.CreateSpriteBatch();
        if (atlasDpi.DpiScaleX != currentDpi.DpiScaleX || atlasDpi.DpiScaleY != currentDpi.DpiScaleY
            || !materials.SetEquals(noteRegions.Keys))
        {
            PrepareAtlasImage(materials, currentDpi);
        }

        Array.Clear(noteTiles);
        foreach ((int lane, NoteMaterial head, NoteMaterial mine, NoteMaterial outline) in laneMaterials)
        {
            noteRegions.TryGetValue(outline, out SpriteRegion outlineTile);
            noteTiles[lane] = new NoteTiles(noteRegions[head], noteRegions[mine], outlineTile, pms, needsTint);
        }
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
                else if (material.Radius > 0)
                {
                    dc.DrawRoundedRectangle(material.Brush, null, bounds,
                        material.Radius * dpi.DpiScaleX, material.Radius * dpi.DpiScaleY);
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

    private Brush GetPmsColor(int color)
    {
        if (!pmsColors.TryGetValue(color, out Brush? brush))
        {
            brush = PlaybackChartViewerNoteBrushes.CreatePms(color);
            pmsColors.Add(color, brush);
        }

        return brush;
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

        // 頭と胴は物理画素の境界に置くため、線形補間でも隣の画素と混色しません。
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

    /// <summary>頭の絵の物理画素の寸法です。角半径はDIPで、絵を描くときに倍率を掛けます。</summary>
    private readonly record struct NoteMaterial(int Width, int Height, double Radius, Brush Brush,
        int OutlineX = 0, int OutlineY = 0);

    /// <summary>アトラス上の範囲と、透明な余白を含む物理画素の寸法です。</summary>
    private readonly record struct SpriteRegion(RawRect Source, int Width, int Height);

    private readonly record struct NoteTiles(SpriteRegion Head, SpriteRegion Mine, SpriteRegion Outline, bool IsPms, bool NeedsTint);
}
