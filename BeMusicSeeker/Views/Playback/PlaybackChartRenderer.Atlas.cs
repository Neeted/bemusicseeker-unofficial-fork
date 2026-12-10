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

    private void PrepareNoteAtlas(PlaybackChartViewerLanes currentLayout, PlaybackChartViewerSettings currentSettings,
        double xScale, DpiScale currentDpi)
    {
        PlaybackChartViewerNoteSkin? style = currentSettings.GetBeatNoteSkin(currentLayout.IsPopn);
        bool pms = currentSettings.ShowsPmsNoteBands(currentLayout.IsPopn);
        PlaybackChartViewerNoteSkin? decoration = style == PlaybackChartViewerNoteSkin.Simple ? null : style;
        bool needsTint = !pms && decoration is null;
        double thickness = currentSettings.NoteThickness;
        var materials = new HashSet<NoteMaterial>();
        var laneMaterials = new List<(int Lane, NoteMaterial Head, NoteMaterial Mine, NoteMaterial Outline)>();
        foreach (PlaybackChartViewerLane lane in currentLayout.Lanes)
        {
            double width = lane.NoteWidth(currentSettings) * xScale;
            Brush brush = pms ? GetPmsColor(lane.Color) : decoration is { } selected
                ? PlaybackChartViewerNoteBrushes.GetBeat(selected, lane.Color) : Brushes.White;
            // 角半径はレーンの自然幅からではなく、横縮小後に表示する幅から求めます。
            double radius = pms ? Math.Min(6, Math.Min(width / 2, 1.5 * thickness)) : 0;
            var head = new NoteMaterial(width, pms ? 3 * thickness : thickness, radius, brush);
            var mine = new NoteMaterial(width, thickness, 0, Brushes.White);
            var outline = new NoteMaterial(width, thickness, 0, Brushes.White,
                Math.Min(xScale, width / 3), Math.Min(1, thickness / 3));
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
            int width = (int)Math.Ceiling(material.Width * dpi.DpiScaleX) + 2 * AtlasPadding;
            int height = (int)Math.Ceiling(material.Height * dpi.DpiScaleY) + 2 * AtlasPadding;
            if (x + width > limit)
            {
                y += rowHeight;
                x = 0;
                rowHeight = 0;
            }

            var source = new RawRect(x, y, x + width, y + height);
            regions.Add(material, new SpriteRegion(source, width / dpi.DpiScaleX, height / dpi.DpiScaleY,
                AtlasPadding / dpi.DpiScaleX, AtlasPadding / dpi.DpiScaleY));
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
                    material.Width * dpi.DpiScaleX, material.Height * dpi.DpiScaleY);
                if (material.OutlineX > 0)
                {
                    double edgeX = material.OutlineX * dpi.DpiScaleX;
                    double edgeY = material.OutlineY * dpi.DpiScaleY;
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

    private void AddTile(SpriteRegion sprite, int tint, double x, double top)
        => AddSprite(Rectangle(x - sprite.PaddingX, top - sprite.PaddingY, sprite.Width, sprite.Height), sprite.Source, tint);

    private void AddSolid(int color, double x, double width, double top, double bottom, double chartOriginY)
    {
        if (width <= 0 || bottom <= top)
        {
            return;
        }

        // 白セルには頭のような透明余白がないため、譜面原点を含む物理画素で縁の被覆を求めます。
        double scale = dpi.DpiScaleY;
        double first = (chartOriginY + top) * scale;
        double last = (chartOriginY + bottom) * scale;
        double fullStart = Math.Ceiling(first);
        double fullEnd = Math.Floor(last);
        if (first < fullStart)
        {
            AddRows(fullStart - 1, fullStart, Math.Min(last, fullStart) - first);
            if (last <= fullStart) { return; }
        }
        if (fullStart < fullEnd)
        {
            AddRows(fullStart, fullEnd, 1);
        }
        if (last > fullEnd)
        {
            AddRows(fullEnd, fullEnd + 1, last - fullEnd);
        }

        void AddRows(double startRow, double endRow, double coverage)
        {
            AddSprite(Rectangle(x, startRow / scale - chartOriginY, width, (endRow - startRow) / scale),
                WhiteTile, color, (float)coverage);
        }
    }

    private void AddSprite(RawRectF destination, RawRect source, int color, float opacity = 1)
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
        tints[spriteCount] = Rgb(color, opacity);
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

        // 透明な余白と線形補間で頭の縁を描き、Aliasedでスプライトの外接矩形に丸め込みません。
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

    private readonly record struct NoteMaterial(double Width, double Height, double Radius, Brush Brush,
        double OutlineX = 0, double OutlineY = 0);

    private readonly record struct SpriteRegion(RawRect Source, double Width, double Height, double PaddingX, double PaddingY);

    private readonly record struct NoteTiles(SpriteRegion Head, SpriteRegion Mine, SpriteRegion Outline, bool IsPms, bool NeedsTint);
}
