#nullable enable
using System;
using System.Numerics;
using System.Windows.Media.Imaging;
using BeMusicSeeker.Models;
using Ribbit.BMS;
using Ribbit.Logging;
using Vortice;
using Vortice.Direct2D1;
using Vortice.Mathematics;
using Rect = System.Windows.Rect;

namespace BeMusicSeeker.Views;

/// <summary>一つのバックバッファーに背景、譜面、BGA、通知、再生情報を表示順に合成します。</summary>
internal sealed class PlaybackViewerSceneDrawing : IDisposable
{
    private readonly ID2D1DeviceContext3 target;
    private readonly ID2D1SolidColorBrush black;
    private readonly PlaybackChartRenderer chart;
    private readonly PlaybackViewerBitmap background;
    private readonly PlaybackViewerBitmap info;
    private readonly PlaybackViewerBitmap notice;
    private readonly PlaybackViewerBitmap seek;
    private readonly PlaybackViewerBitmap[] bga;
    private readonly (TimeSpan Start, long SeekRevision)?[] rejectedLayers = new (TimeSpan, long)?[3];
    private PlaybackViewerScene? previous;
    private PlaybackChartViewerData? failedChart;

    /// <summary>一つの描画スレッドとデバイスに属する資源を用意します。サイズ変更ではそのまま使います。</summary>
    internal PlaybackViewerSceneDrawing(ID2D1DeviceContext3 target)
    {
        this.target = target;
        background = new PlaybackViewerBitmap(target);
        info = new PlaybackViewerBitmap(target);
        notice = new PlaybackViewerBitmap(target);
        seek = new PlaybackViewerBitmap(target);
        bga = [new(target), new(target), new(target)];
        black = target.CreateSolidColorBrush(new Color4(0, 0, 0, 1));
        try { chart = new PlaybackChartRenderer(target); }
        catch
        {
            black.Dispose();
            throw;
        }
    }

    /// <summary>呼出元が待機後に一度取得した音声の時計で、譜面と三層のBGAを同じフレームに描きます。</summary>
    internal void Draw(PlaybackViewerScene scene, PlaybackClockFrame clock)
    {
        target.Transform = Matrix3x2.Identity;
        target.Clear(new Color4(0, 0, 0, 1));
        background.SetSource(scene.Background.Image);
        background.Draw(scene.Background.Bounds, (float)scene.BackgroundOpacity);

        if (previous?.Data is not null && scene.Data is not { IsSupported: true })
        {
            chart.Prepare(null, scene.Settings, null, scene.GreatLabel, scene.CoolLabel, scene.Dpi, default);
        }

        Rect bounds = scene.ChartBounds;
        if (bounds.Width > 0 && bounds.Height > 0)
        {
            target.FillRectangle(ToRect(bounds), black);
            if (scene.Data is { IsSupported: true } data && !ReferenceEquals(data, failedChart))
            {
                target.PushAxisAlignedClip(ToRect(bounds), AntialiasMode.Aliased);
                try
                {
                    if (previous is null || !ReferenceEquals(previous.Data, data) || previous.Settings != scene.Settings
                        || !ReferenceEquals(previous.Placement, scene.Placement) || !previous.Dpi.Equals(scene.Dpi)
                        || previous.ChartBounds.Size != bounds.Size
                        || previous.GreatLabel != scene.GreatLabel || previous.CoolLabel != scene.CoolLabel)
                    {
                        chart.Prepare(data, scene.Settings, scene.Placement, scene.GreatLabel, scene.CoolLabel, scene.Dpi, bounds.Size);
                    }
                    target.Transform = Matrix3x2.CreateTranslation((float)bounds.X, (float)bounds.Y);
                    chart.Draw(clock, bounds.Size);
                }
                catch (Exception error) when (!PlaybackViewerPresenter.IsDeviceLoss(error))
                {
                    target.Transform = Matrix3x2.Identity;
                    target.FillRectangle(ToRect(bounds), black);
                    failedChart = data;
                    scene.ChartFailed?.Invoke(error);
                }
                finally
                {
                    target.Transform = Matrix3x2.Identity;
                    target.PopAxisAlignedClip();
                }
            }
        }
        if (!ReferenceEquals(previous?.Data, scene.Data) && !ReferenceEquals(failedChart, scene.Data)) { failedChart = null; }

        bounds = scene.BgaBounds;
        if (!ReferenceEquals(previous?.ReadBga, scene.ReadBga))
        {
            Array.Clear(rejectedLayers);
        }
        PlaybackBgaFrames frames = default;
        if (bounds.Width > 0 && bounds.Height > 0)
        {
            target.FillRectangle(ToRect(bounds), black);
            frames = scene.ReadBga?.Invoke(clock) ?? default;
        }
        DrawLayer(0, frames.Base, bounds);
        DrawLayer(1, frames.Layer, bounds);
        DrawLayer(2, frames.Upper, bounds);
        notice.SetSource(scene.Notice.Image);
        notice.Draw(scene.Notice.Bounds);
        info.SetSource(scene.Info.Image);
        info.Draw(scene.Info.Bounds);
        PlaybackViewerSeekOverlay.Frame? decoration = scene.SeekOverlay?.Latest;
        seek.SetSource(decoration?.Image);
        if (decoration is not null) { seek.Draw(decoration.Bounds); }
        previous = scene;
    }

    private void DrawLayer(int index, PlaybackBgaFrame? frame, Rect bounds)
    {
        PlaybackViewerBitmap layer = bga[index];
        if (frame is not { } current)
        {
            layer.SetSource(null);
            return;
        }
        if (rejectedLayers[index] == current.Trigger) { return; }
        try
        {
            int pixelWidth;
            int pixelHeight;
            if (current.Video is { } video)
            {
                layer.SetVideoFrame(video);
                pixelWidth = video.Width;
                pixelHeight = video.Height;
            }
            else
            {
                BitmapSource? image = current.Image;
                layer.SetSource(image);
                if (image is null) { return; }
                pixelWidth = image.PixelWidth;
                pixelHeight = image.PixelHeight;
            }

            double scale = Math.Min(bounds.Width / pixelWidth, bounds.Height / pixelHeight);
            double width = scale * pixelWidth;
            double height = scale * pixelHeight;
            layer.Draw(new Rect(bounds.X + (bounds.Width - width) / 2, bounds.Y + (bounds.Height - height) / 2, width, height));
        }
        catch (Exception error) when (!PlaybackViewerPresenter.IsDeviceLoss(error))
        {
            // 素材一つの画像変換失敗は該当層の発火だけで止めます。
            rejectedLayers[index] = current.Trigger;
            layer.Dispose();
            NLogWrapper.FileLogger?.Warn(error, "playback_viewer failed stage=bga-upload");
        }
    }

    private static RawRectF ToRect(Rect bounds) => new((float)bounds.Left, (float)bounds.Top, (float)bounds.Right, (float)bounds.Bottom);

    /// <summary>デバイスの寿命に合わせ、保持していた譜面・画像・ブラシを解放します。</summary>
    public void Dispose()
    {
        chart.Dispose();
        foreach (PlaybackViewerBitmap layer in bga) { layer.Dispose(); }
        seek.Dispose();
        info.Dispose();
        notice.Dispose();
        background.Dispose();
        black.Dispose();
    }
}
