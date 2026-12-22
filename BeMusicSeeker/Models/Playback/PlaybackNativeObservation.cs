#nullable enable
using System;
using System.Collections.Immutable;
using System.Threading.Tasks;
using Ribbit.Media.Audio;

namespace BeMusicSeeker.Models;

/// <summary>実取得が成功したPCMだけを、そのsessionの短い受動観測へ渡します。</summary>
internal delegate void PlaybackPcmCallback(BassAudioSession session, int rate, int channels, ReadOnlySpan<float> samples);

/// <summary>追加pullをせず、実sessionと登録後の曲PCMを観測します。</summary>
internal interface IPlaybackNativeObservation
{
    /// <summary>runtimeが現在所有するsessionです。解放後の同一tokenも解放証拠として使えます。</summary>
    BassAudioSession? Session { get; }
    /// <summary>期待sessionへ一回登録します。登録解除は業務再生を取り消しません。</summary>
    IDisposable ObservePcm(BassAudioSession expectedSession, out Task<PlaybackPcmSnapshot> completion);
}

/// <summary>実processorを通った有限なPCMの、最初の非zeroのフレームから連続する64フレームの窓です。長さは取得の区切りに依存せず、全曲を蓄積しません。</summary>
/// <param name="SampleRate">取得した出力のサンプルレートです。</param>
/// <param name="Channels">取得した出力のチャンネル数です。</param>
/// <param name="Samples">捕捉した64フレーム分の実PCMです。窓の途中のゼロも含みます。</param>
/// <param name="CapturedAtTimestamp">窓の先頭を捕捉した取得時の単調時計値です。同じWindows起動内の親プロセスの観測と前後を照合できます。</param>
internal sealed record PlaybackPcmSnapshot(int SampleRate, int Channels, ImmutableArray<float> Samples, long CapturedAtTimestamp);
