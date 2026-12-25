#nullable enable
using System;
using System.Threading;
using Ribbit.Media.Audio;

namespace Ribbit.BMS;

/// <summary>一回の解析と復号を対にした、出力へ接続していない次曲の準備結果です。</summary>
internal sealed class PreparedBmsSong
{
    private BmsAudioResourceLoadResult? resources;

    private PreparedBmsSong(PlaybackChart chart, BmsAudioResourceLoadResult resources)
    {
        Chart = chart;
        this.resources = resources;
    }

    /// <summary>音源の選択に使用した解析済み譜面です。採用時に再解析しません。</summary>
    internal PlaybackChart Chart { get; }

    /// <summary>通常読込みと先読みで同じ音源探索・復号を行います。native出力を作成しません。</summary>
    internal static PreparedBmsSong Prepare(BMSFile chart, float gain, AudioCandidateOrder candidateOrder, CancellationToken cancellationToken = default,
        BassAudioSession? expectedSession = null) => Prepare(PlaybackChart.FromBms(chart), gain, candidateOrder, cancellationToken, expectedSession);

    /// <summary>形式共通の解析済み譜面を復号し、一回採用できる結果を返します。</summary>
    internal static PreparedBmsSong Prepare(PlaybackChart chart, float gain, AudioCandidateOrder candidateOrder, CancellationToken cancellationToken = default,
        BassAudioSession? expectedSession = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        BmsAudioResourceLoadResult result = BmsAudioResourceLoader.Load(chart,
            System.IO.Path.GetDirectoryName(chart.Path) ?? string.Empty, gain, candidateOrder, cancellationToken, expectedSession);
        cancellationToken.ThrowIfCancellationRequested();
        return FromLoadedResources(chart, result);
    }

    /// <summary>基点と実パスが異なる仮想配置で、読み取った資源を同じスケジューラへ渡します。</summary>
    internal static PreparedBmsSong FromLoadedResources(PlaybackChart chart, BmsAudioResourceLoadResult result) => new(chart, result);

    /// <summary>準備結果の所有を実再生へ一回だけ渡します。二回目の採用は拒否します。</summary>
    internal BmsAudioResourceLoadResult TakeResources() =>
        Interlocked.Exchange(ref resources, null)
        ?? throw new InvalidOperationException("The prepared song has already been consumed.");
}
