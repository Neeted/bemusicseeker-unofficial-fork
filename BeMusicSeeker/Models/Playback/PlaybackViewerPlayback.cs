#nullable enable
using System;
using Ribbit.BMS;

namespace BeMusicSeeker.Models;

/// <summary>Readyを通過した一回の内蔵再生の、採用譜面・音声の時計・現在の鍵配置です。</summary>
/// <remarks>RANDOM系の初期配置は、渡された起動中の保持値を使い、値がなければ開始時点で抽選して保持します。呼出元は保持値の所有者の排他内で作ります。</remarks>
internal sealed class PlaybackViewerPlayback(BMSAutoPlayer player, long generation, PlaybackChartViewerOptions settings,
    PlaybackBgaResources? temporaryBgaResources = null, PlaybackChartViewerArrangementMemory? arrangements = null)
{
    /// <summary>同じ譜面とプレイヤーで再開しても開始を区別する再生世代です。</summary>
    internal long Generation { get; } = generation;

    /// <summary>音声が採用した解析済みの譜面です。</summary>
    internal PlaybackChart Chart => player.Chart;

    /// <summary>表示面と設定欄が共有する実配置です。再生パネルが保存成功または再抽選時に差し替えます。</summary>
    internal PlaybackChartViewerPlacement Placement { get; set; } = new(player.Chart.LaneMode, settings, arrangements);

    /// <summary>最終ノーツ以後の発音も含んだシーク可能な曲長です。</summary>
    internal TimeSpan Duration { get; } = player.Duration;

    /// <summary>音声制御のロックを取得せず、フレームに使う曲内位置を読みます。</summary>
    internal TimeSpan CurrentTime => GetPosition().Position;

    /// <summary>一時導入でコピーした画像やパッケージ内の動画を、回収後も元の素材から読める配置です。</summary>
    internal PlaybackBgaResources? TemporaryBgaResources { get; } = temporaryBgaResources;

    /// <summary>同じフレームの譜面・BGA・シークに使う曲内位置とシーク世代を取得します。</summary>
    internal (TimeSpan Position, long Revision) GetPosition() => player.GetPlaybackPosition();

    /// <summary>譜面の投影と演出に使う再生倍率を、曲内位置とシーク世代と一緒に取得します。</summary>
    internal PlaybackClockFrame GetFrame() => player.GetPlaybackFrame();

    /// <summary>指定の実QPCに対応する、譜面とBGAに共通の位置・シーク世代・再生倍率を取得します。</summary>
    internal PlaybackClockFrame GetFrame(long timestamp) => player.GetPlaybackFrameAtSystemTimestamp(timestamp);
}
