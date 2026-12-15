#nullable enable
using System;
using System.Windows;
using System.Windows.Media.Imaging;
using BeMusicSeeker.Models;
using Ribbit.BMS;

namespace BeMusicSeeker.Views;

/// <summary>画面側で確定した凍結画像と、大型再生面の左上から測ったDIP座標です。</summary>
internal readonly record struct PlaybackViewerLayer(BitmapSource? Image, Rect Bounds);

/// <summary>一つの表示期間のシーク装飾です。UIが差し替えた凍結画像と位置を描画側が一緒に採用します。</summary>
internal sealed class PlaybackViewerSeekOverlay
{
    /// <summary>再生面に重なる最新の装飾です。重なる描画が消えたときはnullにします。</summary>
    internal volatile Frame? Latest;

    /// <summary>シークの実ビジュアルを採取した凍結画像と、それに対応する再生面内のDIP矩形です。</summary>
    internal sealed record Frame(BitmapSource Image, Rect Bounds);
}

/// <summary>
/// 一回の画面更新で確定した、大型内蔵再生面の配置と入力です。描画側はこの曲の時計だけを読み、
/// 受け取った設定・鍵配置・索引を使います。UI要素や後から変更される鍵配置には触れません。
/// </summary>
/// <param name="Size">論理表示寸法。</param>
/// <param name="Dpi">物理画素への倍率。</param>
/// <param name="ChartBounds">譜面枠。</param>
/// <param name="BgaBounds">BGA枠。非表示なら空。</param>
/// <param name="Background">背後のパネル画像。</param>
/// <param name="BackgroundOpacity">外側の黒地から背景画像を透かす割合。</param>
/// <param name="Info">再生情報の表示。</param>
/// <param name="Notice">譜面枠に重ねる非対応・失敗の説明。</param>
/// <param name="Playback">この表示に対応する採用曲と音声の時計。曲の準備中はnullのまま黒枠を提示します。</param>
/// <param name="Data">現在曲から作った完成済みの索引。</param>
/// <param name="Settings">確定済みの譜面表示設定。</param>
/// <param name="Placement">表示の更新時に採用した鍵配置。</param>
/// <param name="GreatLabel">beat・keyboard用の判定文字。</param>
/// <param name="CoolLabel">PMS用の判定文字。</param>
/// <param name="ReadBga">現在の表示期間に属する各層を、渡した時計位置で要求する窓口。</param>
/// <param name="ChartFailed">譜面固有の失敗を、その曲を表示するパネルへ非同期で届ける窓口。</param>
/// <param name="SeekOverlay">同じ表示期間にWPFが更新するシーク装飾の受渡し先。</param>
internal sealed record PlaybackViewerScene(Size Size, DpiScale Dpi, Rect ChartBounds, Rect BgaBounds,
    PlaybackViewerLayer Background, double BackgroundOpacity, PlaybackViewerLayer Info, PlaybackViewerLayer Notice,
    PlaybackViewerPlayback? Playback, PlaybackChartViewerData? Data, PlaybackChartViewerSettings Settings,
    PlaybackChartViewerPlacement? Placement, string GreatLabel, string CoolLabel,
    Func<PlaybackClockFrame, PlaybackBgaFrames>? ReadBga, Action<Exception>? ChartFailed, PlaybackViewerSeekOverlay? SeekOverlay = null);
