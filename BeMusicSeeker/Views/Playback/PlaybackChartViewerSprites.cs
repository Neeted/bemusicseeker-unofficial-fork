#nullable enable
using System;
using System.Globalization;
using System.IO;
using System.Resources;
using System.Windows;
using System.Windows.Media.Imaging;
using BeMusicSeeker.Models;
using Vortice;
using Vortice.Direct2D1;

namespace BeMusicSeeker.Views;

/// <summary>デバイスに置いたHowanの元シートから、ボムと判定の必要なセルを描きます。</summary>
/// <remarks>
/// 元シートより小さく表示する倍率では、使うセルだけを表示寸法へ一度縮小した画像を用意し、毎フレームは等倍で描きます。
/// 元シートを毎フレーム線形補間で大きく縮めると、補間が画素を間引いて輪郭が欠けるためです。
/// 拡大する倍率では元シートを線形補間で描きます。
/// </remarks>
internal sealed class PlaybackChartViewerSprites(ID2D1DeviceContext3 target) : IDisposable
{
    /// <summary>既定7鍵の幅198 DIPとHowanの659 pxを対応させる、素材1 pxあたりの固定DIPです。</summary>
    internal const double HowanPixel = 198d / 659;

    private const double HeldLoopSeconds = 0.35;
    private const double ColorSeconds = 0.03;
    private const int ColorCount = 3;
    // 判定のセルは色ごとに、文字、数字0～9の順に並べます。
    private const int JudgmentCellsPerColor = 11;
    private static readonly Lazy<BitmapSource> NinthSource = new(() => Load("ninth-bomb.png"));
    private static readonly Lazy<BitmapSource> SmogStarSource = new(() => Load("smog-star-ln-bomb.png"));
    private static readonly Lazy<BitmapSource> DefaultSource = new(() => Load("default-judgment.png"));
    private static readonly Lazy<BitmapSource> TricolorSource = new(() => Load("tricolor-judgment.png"));
    private static readonly BombLayout Ninth = new(269, Columns: 3, Rows: 4);
    private static readonly BombLayout SmogStar = new(265, Columns: 5, Rows: 6);
    private static readonly JudgmentLayout Default = new(
        LabelCellWidth: 343, CellHeight: 127, Label: new(3, 16, 337, 95), Digit: new(0, 9, 83, 102),
        DigitX: 358, TopAboveJudge: 944 - 647);
    private static readonly JudgmentLayout Tricolor = new(
        LabelCellWidth: 390, CellHeight: 172, Label: new(22, 23, 346, 127), Digit: new(0, 23, 84, 127),
        DigitX: 382, TopAboveJudge: 944 - 621);
    private static readonly Int32Rect[] NinthCells = BombCells(Ninth);
    private static readonly Int32Rect[] SmogStarCells = BombCells(SmogStar);
    private static readonly Int32Rect[] DefaultCells = JudgmentCells(Default);
    private static readonly Int32Rect[] TricolorCells = JudgmentCells(Tricolor);
    private static readonly ResourceManager Resources = new("BeMusicSeeker.g", typeof(PlaybackChartViewerSprites).Assembly);

    private readonly PlaybackViewerBitmap ninthSheet = new(target);
    private readonly PlaybackViewerBitmap smogStarSheet = new(target);
    private readonly PlaybackViewerBitmap defaultSheet = new(target);
    private readonly PlaybackViewerBitmap tricolorSheet = new(target);
    private readonly ScaledCells ninthScaled = new(target);
    private readonly ScaledCells smogStarScaled = new(target);
    private readonly ScaledCells defaultScaled = new(target);
    private readonly ScaledCells tricolorScaled = new(target);
    // 判定文字と long の全桁を一度に渡せる配列です。ボムの描画にも先頭を使います。
    private readonly RawRectF[] destinations = new RawRectF[21];
    private readonly RawRect[] sources = new RawRect[21];
    private ID2D1SpriteBatch? batch;
    private DpiScale dpi = new(1, 1);

    /// <summary>
    /// 描画先ができたときに4枚の元シートを転送し、打鍵・曲・スキンの切替をまたいで共有します。
    /// 表示する素材の縮小画像は、DPI・ボム径・判定倍率から決まる画素数が変わったときだけ作り直します。
    /// </summary>
    internal void Prepare(PlaybackChartViewerSettings settings, bool popn, DpiScale dpi)
    {
        if (batch is null)
        {
            ninthSheet.SetSource(NinthSource.Value);
            smogStarSheet.SetSource(SmogStarSource.Value);
            defaultSheet.SetSource(DefaultSource.Value);
            tricolorSheet.SetSource(TricolorSource.Value);
            batch = target.CreateSpriteBatch();
        }

        this.dpi = dpi;
        if (settings.Mode != PlaybackChartViewerMode.Game)
        {
            return;
        }

        if (settings.Skin.ShowHitExplosion)
        {
            // 保持ボムの表示径は通常ボム径の265/269で、素材1 pxあたりのDIPは両ボムで同じです。
            double bombPixel = settings.Skin.BombDiameter / Ninth.Size;
            if (settings.Skin.HitExplosionSkin == PlaybackChartViewerHitExplosionSkin.Ninth)
            {
                ninthScaled.Prepare(NinthSource.Value, NinthCells, bombPixel, dpi);
            }

            if (settings.Skin.HeldLongExplosionSkin == PlaybackChartViewerHeldLongExplosionSkin.SmogStar)
            {
                smogStarScaled.Prepare(SmogStarSource.Value, SmogStarCells, bombPixel, dpi);
            }
        }

        if (settings.Skin.ShowJudgmentText && !popn)
        {
            double judgmentPixel = HowanPixel * settings.Skin.JudgmentScalePercent / 100;
            switch (settings.Skin.JudgmentSkin)
            {
                case PlaybackChartViewerJudgmentSkin.Default or PlaybackChartViewerJudgmentSkin.DefaultStatic:
                    defaultScaled.Prepare(DefaultSource.Value, DefaultCells, judgmentPixel, dpi);
                    break;
                case PlaybackChartViewerJudgmentSkin.Tricolor or PlaybackChartViewerJudgmentSkin.TricolorStatic:
                    tricolorScaled.Prepare(TricolorSource.Value, TricolorCells, judgmentPixel, dpi);
                    break;
            }
        }
    }

    /// <summary>通常または保持ボムの現在の一コマだけを、指定矩形の中央に加算します。</summary>
    internal void DrawBomb(double age, bool held, Rect bounds)
    {
        BombLayout layout = held ? SmogStar : Ninth;
        int frameCount = layout.Columns * layout.Rows;
        double progress = held ? age % HeldLoopSeconds / HeldLoopSeconds : age / PlaybackChartViewerEffectAt.NinthBombSeconds;
        int frame = Math.Min((int)(progress * frameCount), frameCount - 1);
        ScaledCells scaled = held ? smogStarScaled : ninthScaled;
        if (scaled.Cells is { } cells)
        {
            RawRect cell = cells[frame];
            double width = (cell.Right - cell.Left) / dpi.DpiScaleX;
            double height = (cell.Bottom - cell.Top) / dpi.DpiScaleY;
            Point origin = PlaybackViewerBitmap.AlignToPixel(target,
                new Point(bounds.X + (bounds.Width - width) / 2, bounds.Y + (bounds.Height - height) / 2), dpi);
            sources[0] = cell;
            destinations[0] = DestinationRect(origin.X, origin.Y, width, height);
            DrawSprites(scaled.Atlas, 1, PrimitiveBlend.Add, exact: true);
            return;
        }

        Int32Rect source = (held ? SmogStarCells : NinthCells)[frame];
        sources[0] = SourceRect(source);
        destinations[0] = DestinationRect(bounds.X, bounds.Y, bounds.Width, bounds.Height);
        DrawSprites(held ? smogStarSheet : ninthSheet, 1, PrimitiveBlend.Add, exact: false);
    }

    /// <summary>指定されたビットマップ判定を描きます。図形判定を使う場合はfalseを返します。</summary>
    internal bool DrawJudgment(PlaybackChartViewerJudgmentSkin skin, double age, ReadOnlySpan<char> number,
        double center, double judge, double scale)
    {
        if (skin is PlaybackChartViewerJudgmentSkin.Default or PlaybackChartViewerJudgmentSkin.DefaultStatic)
        {
            DrawJudgment(defaultSheet, defaultScaled, DefaultCells, Default, age, skin == PlaybackChartViewerJudgmentSkin.Default,
                number, center, judge, scale);
            return true;
        }

        if (skin is PlaybackChartViewerJudgmentSkin.Tricolor or PlaybackChartViewerJudgmentSkin.TricolorStatic)
        {
            DrawJudgment(tricolorSheet, tricolorScaled, TricolorCells, Tricolor, age, skin == PlaybackChartViewerJudgmentSkin.Tricolor,
                number, center, judge, scale);
            return true;
        }

        return false;
    }

    private void DrawJudgment(PlaybackViewerBitmap sheet, ScaledCells scaled, Int32Rect[] cells, JudgmentLayout layout,
        double age, bool animated, ReadOnlySpan<char> number, double center, double judge, double scale)
    {
        int color = animated ? (int)(age / ColorSeconds) % ColorCount : 0;
        Int32Rect label = layout.Label;
        Int32Rect digit = layout.Digit;
        int digitOffsetX = layout.DigitX - label.X;
        int bottomAboveJudge = layout.TopAboveJudge - (label.Y + label.Height);
        int width = number.IsEmpty ? label.Width : digitOffsetX + number.Length * digit.Width;
        int height = number.IsEmpty ? label.Height : Math.Max(label.Height, digit.Height);
        double pixel = HowanPixel * scale;
        // 切り出した文字の左端から最後の数字セルの右端までを面中央に揃えます。
        double left = center - width * pixel / 2;
        double top = judge - (bottomAboveJudge + height / 2d) * HowanPixel - height * pixel / 2;
        RawRect[]? placed = scaled.Cells;
        bool exact = placed is not null;
        // 縮小画像では各セルの画素数と送り幅を固定し、桁が増えても同じ間隔で並べます。
        Point origin = exact ? PlaybackViewerBitmap.AlignToPixel(target, new Point(left, top), dpi) : new Point(left, top);
        int first = color * JudgmentCellsPerColor;
        SetCell(0, first, origin.X, origin.Y + OffsetY(height - label.Height));
        double digitTop = origin.Y + OffsetY(height - digit.Height);
        for (int i = 0; i < number.Length; i++)
        {
            SetCell(i + 1, first + 1 + number[i] - '0', origin.X + OffsetX(digitOffsetX) + i * OffsetX(digit.Width), digitTop);
        }

        DrawSprites(exact ? scaled.Atlas : sheet, number.Length + 1, PrimitiveBlend.SourceOver, exact);

        void SetCell(int slot, int index, double x, double y)
        {
            if (placed is not null)
            {
                RawRect cell = placed[index];
                sources[slot] = cell;
                destinations[slot] = DestinationRect(x, y, (cell.Right - cell.Left) / dpi.DpiScaleX, (cell.Bottom - cell.Top) / dpi.DpiScaleY);
                return;
            }

            Int32Rect source = cells[index];
            sources[slot] = SourceRect(source);
            destinations[slot] = DestinationRect(x, y, source.Width * pixel, source.Height * pixel);
        }

        double OffsetX(int length) => exact ? scaled.OffsetX(length) / dpi.DpiScaleX : length * pixel;

        double OffsetY(int length) => exact ? scaled.OffsetY(length) / dpi.DpiScaleY : length * pixel;
    }

    private void DrawSprites(PlaybackViewerBitmap sheet, int count, PrimitiveBlend blend, bool exact)
    {
        if (batch is not { } sprites || sheet.Bitmap is not { } image)
        {
            throw new InvalidOperationException("譜面演出の元シートが準備されていません。");
        }

        const uint rectangleStride = 4 * sizeof(float);
        sprites.Clear();
        sprites.AddSprites((uint)count, destinations, sources, [], [], rectangleStride, rectangleStride, 0, 0);
        AntialiasMode previousAntialias = target.AntialiasMode;
        PrimitiveBlend previousBlend = target.PrimitiveBlend;
        try
        {
            target.AntialiasMode = AntialiasMode.Aliased;
            target.PrimitiveBlend = blend;
            // 縮小画像は物理画素に揃えた等倍で写します。元シートの拡大時も線形補間に隣のセルが入らないようにします。
            target.DrawSpriteBatch(sprites, 0, (uint)count, image,
                exact ? BitmapInterpolationMode.NearestNeighbor : BitmapInterpolationMode.Linear, SpriteOptions.ClampToSourceRectangle);
        }
        finally
        {
            target.PrimitiveBlend = previousBlend;
            target.AntialiasMode = previousAntialias;
        }
    }

    private static Int32Rect[] BombCells(BombLayout layout)
    {
        var cells = new Int32Rect[layout.Columns * layout.Rows];
        for (int frame = 0; frame < cells.Length; frame++)
        {
            cells[frame] = new Int32Rect(frame % layout.Columns * layout.Size, frame / layout.Columns * layout.Size, layout.Size, layout.Size);
        }

        return cells;
    }

    private static Int32Rect[] JudgmentCells(JudgmentLayout layout)
    {
        Int32Rect label = layout.Label;
        Int32Rect digit = layout.Digit;
        var cells = new Int32Rect[ColorCount * JudgmentCellsPerColor];
        for (int color = 0; color < ColorCount; color++)
        {
            int first = color * JudgmentCellsPerColor;
            cells[first] = new Int32Rect((color + 1) * layout.LabelCellWidth + label.X, label.Y, label.Width, label.Height);
            int digitY = (color + 4) * layout.CellHeight + digit.Y;
            for (int value = 0; value < 10; value++)
            {
                cells[first + 1 + value] = new Int32Rect(value * digit.Width + digit.X, digitY, digit.Width, digit.Height);
            }
        }

        return cells;
    }

    private static RawRect SourceRect(Int32Rect source)
        => new(source.X, source.Y, source.X + source.Width, source.Y + source.Height);

    private static RawRectF DestinationRect(double x, double y, double width, double height)
        => new((float)x, (float)y, (float)(x + width), (float)(y + height));

    /// <summary>バッチ、4枚の元シートと縮小画像を解放します。</summary>
    public void Dispose()
    {
        batch?.Dispose();
        ninthSheet.Dispose();
        smogStarSheet.Dispose();
        defaultSheet.Dispose();
        tricolorSheet.Dispose();
        ninthScaled.Dispose();
        smogStarScaled.Dispose();
        defaultScaled.Dispose();
        tricolorScaled.Dispose();
    }

    private static BitmapSource Load(string name)
    {
        using Stream stream = Resources.GetStream("assets/images/playback/" + name, CultureInfo.InvariantCulture)
            ?? throw new FileNotFoundException(name);
        var image = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        image.Freeze();
        return image;
    }

    private readonly record struct BombLayout(int Size, int Columns, int Rows);

    private readonly record struct JudgmentLayout(int LabelCellWidth, int CellHeight, Int32Rect Label, Int32Rect Digit,
        int DigitX, int TopAboveJudge);

    /// <summary>一枚の元シートから使うセルだけを表示の画素数へ縮小し、一枚の画像に並べます。</summary>
    private sealed class ScaledCells(ID2D1DeviceContext target) : IDisposable
    {
        // 縮小したセルを並べる行の幅です。元シートより小さい画像だけを作るため、デバイスの上限を超えません。
        private const int RowWidth = 4096;

        private PlaybackViewerBitmap? atlas;
        private double unitX = double.NaN;
        private double unitY = double.NaN;

        /// <summary>縮小画像上の各セルの画素範囲です。元シートを使う倍率では null です。</summary>
        internal RawRect[]? Cells { get; private set; }

        /// <summary>縮小したセルを並べた画像です。<see cref="Cells"/> がある間だけ使えます。</summary>
        internal PlaybackViewerBitmap Atlas => atlas ?? throw new InvalidOperationException("縮小した素材が準備されていません。");

        /// <summary>セルの幅を、この縮小画像での物理画素数へ換算します。空のセルは作らないため最小を1画素にします。</summary>
        internal int PixelsX(int length) => PlaybackChartRenderer.PixelLength(length * unitX);

        /// <summary>セルの高さを、この縮小画像での物理画素数へ換算します。空のセルは作らないため最小を1画素にします。</summary>
        internal int PixelsY(int length) => PlaybackChartRenderer.PixelLength(length * unitY);

        /// <summary>素材上の横の移動量を物理画素数へ換算します。0は0のまま保ちます。</summary>
        internal int OffsetX(int length) => (int)Math.Round(length * unitX);

        /// <summary>素材上の縦の移動量を物理画素数へ換算します。0は0のまま保ちます。</summary>
        internal int OffsetY(int length) => (int)Math.Round(length * unitY);

        /// <summary>素材1 pxあたりの物理画素数が変わったときだけ、縮小画像を作り直すか解放します。</summary>
        internal void Prepare(BitmapSource sheet, Int32Rect[] cells, double dipPerPixel, DpiScale dpi)
        {
            double nextX = dipPerPixel * dpi.DpiScaleX;
            double nextY = dipPerPixel * dpi.DpiScaleY;
            if (nextX == unitX && nextY == unitY)
            {
                return;
            }

            if (nextX >= 1 && nextY >= 1)
            {
                Release();
                unitX = nextX;
                unitY = nextY;
                return;
            }

            unitX = nextX;
            unitY = nextY;
            var placed = new RawRect[cells.Length];
            int x = 0, y = 0, rowHeight = 0, width = 0;
            for (int i = 0; i < cells.Length; i++)
            {
                int cellWidth = PixelsX(cells[i].Width);
                int cellHeight = PixelsY(cells[i].Height);
                if (x > 0 && x + cellWidth > RowWidth)
                {
                    y += rowHeight;
                    x = 0;
                    rowHeight = 0;
                }

                placed[i] = new RawRect(x, y, x + cellWidth, y + cellHeight);
                x += cellWidth;
                rowHeight = Math.Max(rowHeight, cellHeight);
                width = Math.Max(width, x);
            }

            PlaybackViewerBitmap replacement;
            try
            {
                replacement = PlaybackChartRenderer.CreateTexture(target, width, y + rowHeight, dc =>
                {
                    for (int i = 0; i < cells.Length; i++)
                    {
                        RawRect cell = placed[i];
                        dc.DrawImage(new CroppedBitmap(sheet, cells[i]),
                            new Rect(cell.Left, cell.Top, cell.Right - cell.Left, cell.Bottom - cell.Top));
                    }
                });
            }
            catch
            {
                // 作成に失敗した倍率を準備済みとして扱わず、次の準備で作り直します。
                Release();
                unitX = unitY = double.NaN;
                throw;
            }

            atlas?.Dispose();
            atlas = replacement;
            Cells = placed;
        }

        public void Dispose() => Release();

        private void Release()
        {
            atlas?.Dispose();
            atlas = null;
            Cells = null;
        }
    }
}
