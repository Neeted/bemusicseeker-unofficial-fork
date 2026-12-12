#nullable enable

using System;
using System.Windows.Media.Imaging;
using Ribbit.Media.Video;

namespace BeMusicSeeker.Models;

/// <summary>一層の表示に使う凍結済み静止画、または復号器から受け取った所有済み動画フレームです。</summary>
internal readonly struct PlaybackBgaFrame
{
    /// <summary>凍結済み静止画をこの層の表示に使います。</summary>
    internal PlaybackBgaFrame(BitmapSource image, TimeSpan start, long seekRevision)
        => (Source, Trigger) = (image, (start, seekRevision));

    /// <summary>復号器の破棄後も画素を保持する動画フレームをこの層の表示に使います。</summary>
    internal PlaybackBgaFrame(VideoFrame video, TimeSpan start, long seekRevision)
        => (Source, Trigger) = (video, (start, seekRevision));

    /// <summary>同じ表示受付の層内で、画像が属する発火を識別する曲内開始時刻とシーク世代です。</summary>
    internal (TimeSpan Start, long SeekRevision) Trigger { get; }

    private object Source { get; }

    /// <summary>静止画の発火で表示できる画像です。</summary>
    internal BitmapSource? Image => Source as BitmapSource;

    /// <summary>動画の発火で表示できるフレームです。</summary>
    internal VideoFrame? Video => Source as VideoFrame;
}
