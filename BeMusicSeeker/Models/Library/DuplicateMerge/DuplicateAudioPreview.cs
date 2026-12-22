#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Ribbit.BMS;
using Ribbit.Media;
using Ribbit.Media.Audio;

namespace BeMusicSeeker.Models;

/// <summary>同じ元譜面の発音を省略した理由、または代替で鳴った検査済み形式の欠落です。</summary>
internal enum DuplicateAudioInputIssueKind { Missing, Unreadable, MissingKeptFormat }

/// <summary>照合には譜面の参照IDを使い、案内には参照名または検査済みの衝突名を使います。</summary>
internal readonly record struct DuplicateAudioInputIssue(int Index, string Name, DuplicateAudioInputIssueKind Kind);

/// <summary>素材の読取りまたは曲の合成で得た、一方の音声と失敗の情報です。</summary>
internal sealed record DuplicateAudioPreviewSide(DuplicateAudioPreviewPcm? Audio, DuplicateAudioPreviewFailure? Failure = null,
    string? Detail = null, bool SizeChanged = false, IReadOnlyDictionary<int, string>? UsedPaths = null,
    IReadOnlySet<DuplicateAudioInputIssue>? InputIssues = null)
{
    /// <summary>失敗した実体がこの側の完成PCMのときだけ、試聴不能にします。</summary>
    internal DuplicateAudioPreviewSide WithoutUnreadableFile(FloatPcmFile file) => ReferenceEquals(Audio?.File, file)
        ? this with { Audio = null, Failure = DuplicateAudioPreviewFailure.TemporaryUnavailable, Detail = file.Path } : this;
}

/// <summary>一度の準備に属する2本と、同じ音声から得た波形です。比較で元の診断結果は変えません。</summary>
internal sealed record DuplicateAudioPreviewPair(DuplicateAudioPreviewSide A, DuplicateAudioPreviewSide B, DuplicateAudioWaveforms Waves,
    DuplicateAudioTemporaryWorkspace? Temporary = null) : IDisposable
{
    public void Dispose() => Temporary?.Dispose();

    /// <summary>どちらかを再生するとき、その側の音声だけを入口に渡します。</summary>
    internal DuplicateAudioPreviewSide GetSide(bool useB) => useB ? B : A;

    /// <summary>共通の単純欠落は表示せず、共通の入力不良と各版だけの問題を同じ参照IDで分けます。</summary>
    internal IEnumerable<(bool A, bool B, DuplicateAudioInputIssue Issue)> ReportedInputs()
    {
        // ロードが完了しなかった側を「省略なし」とみなして、片版だけの問題にしません。
        if (A.InputIssues is not { } left || B.InputIssues is not { } right) { yield break; }
        foreach (DuplicateAudioInputIssue issue in left.Union(right).OrderBy(item => item.Index))
        {
            bool a = left.Contains(issue), b = right.Contains(issue);
            if (a && b && issue.Kind != DuplicateAudioInputIssueKind.Unreadable) { continue; }
            if (issue.Kind == DuplicateAudioInputIssueKind.MissingKeptFormat)
            {
                // 最終的に省略した発音は、その理由だけを案内します。
                a &= A.UsedPaths?.ContainsKey(issue.Index) == true;
                b &= B.UsedPaths?.ContainsKey(issue.Index) == true;
            }
            if (a || b) { yield return (a, b, issue); }
        }
    }

    /// <summary>表示中の完成PCMが失われたとき、残る波形の元の秒軸・倍率と管理領域を引き継ぎ、両側の比較を取り下げます。</summary>
    internal DuplicateAudioPreviewPair WithoutUnreadableFile(FloatPcmFile file)
    {
        DuplicateAudioPreviewSide a = A.WithoutUnreadableFile(file), b = B.WithoutUnreadableFile(file);
        if (ReferenceEquals(a, A) && ReferenceEquals(b, B)) { return this; }
        return this with
        {
            A = a,
            B = b,
            Waves = Waves with
            {
                A = a.Audio == null ? null : Waves.A,
                B = b.Audio == null ? null : Waves.B,
                Duration = a.Audio == null && b.Audio == null ? 0 : Waves.Duration,
                Difference = null,
                Residual = null,
                ListeningLevelMatch = null
            }
        };
    }
}

/// <summary>選択中の素材または一譜面を読み取り専用で準備します。完成PCMだけ必要に応じて管理一時領域へ置きます。</summary>
internal sealed class DuplicateAudioPreview(ChartFileOperationSynchronizer libraryAdmission, long memoryBudget = 256L * 1024 * 1024,
    Func<DuplicateAudioInspectionTarget, DuplicateAudioTemporaryStorage, DuplicateAudioTemporaryWorkspace>? createTemporaryWorkspace = null,
    Func<IReadOnlyList<string>, DuplicateAudioMergeInputs>? captureMergeInputs = null, DuplicateAudioTemporaryStorage? temporaryStorage = null,
    Func<string, bool, string>? resolvePhysicalDirectory = null)
{
    private readonly DuplicateAudioTemporaryStorage storage = temporaryStorage ?? new();

    /// <summary>この機能の前の操作で削除を確認できなかった領域だけを再確認します。</summary>
    internal void RetryTemporaryCleanup() => storage.RetryPending();

    /// <summary>選択ペアの実パスを直接開き、通常の復号器で試聴用PCMを取得します。</summary>
    internal DuplicateAudioPreviewPair ReadPair(DuplicateMergeAudioPairDiagnostic pair, int srcQuality, CancellationToken token)
    {
        DuplicateAudioPreviewSide a, b;
        using (EnterRead())
        {
            (a, b) = WithNullMixer(srcQuality, session =>
            {
                DuplicateAudioPreviewSide wav = ReadMaterial(pair.WavPath, pair.Measurement.Wav.FileBytes, session, memoryBudget, token);
                DuplicateAudioPreviewSide ogg = ReadMaterial(pair.OggPath, pair.Measurement.Ogg.FileBytes, session,
                    memoryBudget - (wav.Audio?.PcmByteCount ?? 0), token);
                return (wav, ogg);
            });
        }
        return BuildPair(a, b, token, allowVorbisRateConversion: true);
    }

    /// <summary>同じ解析済み元譜面を、整理後と仮定したWAV残し・OGG残しの配置で順に合成します。</summary>
    internal DuplicateAudioPreviewPair RenderChart(DuplicateAudioInspectionTarget target, string chartPath, bool smartOverwrite,
        bool keepProtected, PlayerSettingsSnapshot settings, CancellationToken token, Action<bool, double>? progress = null)
    {
        DuplicateAudioTemporaryWorkspace temporary = createTemporaryWorkspace?.Invoke(target, storage)
            ?? DuplicateAudioTemporaryWorkspace.ForApplication(target, storage: storage);
        bool transferred = false;
        try
        {
            DuplicateAudioPreviewSide a, b;
            using (EnterRead())
            {
                token.ThrowIfCancellationRequested();
                // 通常再生に合わせた一つの発音計画です。モード・RANDOMをA/B別に決めません。
                var chart = PlaybackChart.Load(chartPath, settings.InternalBmsPlaybackTimingMode);
                token.ThrowIfCancellationRequested();
                var placement = DuplicateAudioPreviewPlacement.Capture(target, smartOverwrite, keepProtected, token,
                    resolveDirectory: resolvePhysicalDirectory, captureMergeInputs: captureMergeInputs);
                string basePath = placement.GetChartBase(chartPath);
                (a, b) = WithNullMixer(settings.SampleRateConversionQuality, session =>
                {
                    progress?.Invoke(false, 0);
                    DuplicateAudioPreviewSide wav = RenderSide(chart, basePath, placement, true, session, memoryBudget, temporary, token,
                        value => progress?.Invoke(false, value));
                    progress?.Invoke(true, 0);
                    DuplicateAudioPreviewSide ogg = RenderSide(chart, basePath, placement, false, session,
                        memoryBudget - (wav.Audio?.Memory?.PcmByteCount ?? 0), temporary, token, value => progress?.Invoke(true, value));
                    return (wav, ogg);
                });
            }

            DuplicateAudioPreviewPair pair = BuildPair(a, b, token, allowVorbisRateConversion: false, temporary);
            transferred = pair.Temporary != null;
            return pair;
        }
        finally
        {
            if (!transferred) { temporary.Dispose(); }
        }
    }

    private IDisposable EnterRead()
        => libraryAdmission.TryEnter(out IDisposable lease)
            ? lease
            : throw new DuplicateAudioPreviewException(DuplicateAudioPreviewFailure.Busy);

    private static T WithNullMixer<T>(int srcQuality, Func<BassAudioSession, T> action)
    {
        using IDisposable request = EnterSound();
        if (BassAudioPlayer.ActiveSession != null) { throw new DuplicateAudioPreviewException(DuplicateAudioPreviewFailure.Busy); }
        BassAudioSession? session = null;
        try
        {
            BassAudioWriter.InitializeOwnedSession(out session, SampleRate.SAMPLE_RATE_48000Hz, srcQuality, NullOutputProcessing.Raw, 1f);
            return action(session);
        }
        finally
        {
            Release(session);
        }
    }

    // 初期化・解放は通常再生や変換と同じnative受付を使い、他の所有者は停止・解除しません。
    internal static IDisposable EnterSound()
        => BassAudioRuntime.TryEnterAudioRequest(out IDisposable lease)
            ? lease
            : throw new DuplicateAudioPreviewException(DuplicateAudioPreviewFailure.Busy);

    internal static void Release(BassAudioSession? session)
    {
        if (session != null && !BassAudioPlayer.Free(session))
        {
            throw new InvalidOperationException("The comparison audio session could not be released.");
        }
    }

    private static DuplicateAudioPreviewPair BuildPair(DuplicateAudioPreviewSide a, DuplicateAudioPreviewSide b,
        CancellationToken token, bool allowVorbisRateConversion, DuplicateAudioTemporaryWorkspace? temporary = null)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            var waves = DuplicateAudioWaveforms.CreatePcm(a.Audio, b.Audio, token, allowVorbisRateConversion);
            token.ThrowIfCancellationRequested();
            return new(a, b, waves, a.Audio?.File != null || b.Audio?.File != null ? temporary : null);
        }
        catch (TemporaryPcmReadException failure)
        {
            DuplicateAudioTemporaryWorkspace.LogCleanup(failure.File.Path, failure);
            DuplicateAudioPreviewSide left = a.WithoutUnreadableFile(failure.File), right = b.WithoutUnreadableFile(failure.File);
            if (ReferenceEquals(left, a) && ReferenceEquals(right, b)) { throw; }
            temporary?.Discard(failure.File);
            return BuildPair(left, right, token, allowVorbisRateConversion, temporary);
        }
    }

    private static DuplicateAudioPreviewSide ReadMaterial(string path, long oldBytes, BassAudioSession session, long budget,
        CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            using var input = AudioInputFile.Read(path, beforeNativeAllocation: length => CheckBudget(length, budget));
            DecodedAudio audio = AudioSourceLoader.Decode(input, session);
            token.ThrowIfCancellationRequested();
            CheckBudget(audio.PcmByteCount, budget);
            return new(new DuplicateAudioPreviewPcm(audio), SizeChanged: input.Length != oldBytes);
        }
        catch (DuplicateAudioPreviewException failure)
        {
            return new(null, failure.Reason, failure.Detail == null ? path : path + Environment.NewLine + failure.Detail);
        }
        catch (Exception failure) when (failure is AudioSourceLoadException { IsInputFailure: true }
            || DuplicateMergeFolderScan.IsInputOutputFailure(failure))
        {
            return new(null, DuplicateAudioPreviewFailure.MissingResource, path);
        }
    }

    private static DuplicateAudioPreviewSide RenderSide(PlaybackChart chart, string basePath, DuplicateAudioPreviewPlacement placement,
        bool keepWav, BassAudioSession session, long budget, DuplicateAudioTemporaryWorkspace temporary,
        CancellationToken token, Action<double> progress)
    {
        FloatPcmFile? file = null;
        var side = new DuplicateAudioPreviewSide(null);
        bool openedTemporary = false;
        bool published = false;
        try
        {
            token.ThrowIfCancellationRequested();
            var issues = new HashSet<DuplicateAudioInputIssue>();
            BmsAudioResourceLoadResult loaded = BmsAudioResourceLoader.Load(chart, basePath, 1f, token, session,
                candidate => placement.ReadInput(candidate, keepWav), observeCandidate: attempt =>
                {
                    if (attempt.Omission is { } omitted)
                    {
                        issues.Add(new(omitted.Index, omitted.ResourceName, BmsAudioResourceLoader.IsMissing(omitted.Exception)
                            ? DuplicateAudioInputIssueKind.Missing : DuplicateAudioInputIssueKind.Unreadable));
                    }
                    if (placement.FindMissingKeptInput(attempt, keepWav) is { } kept)
                    {
                        issues.Add(new(attempt.Index, kept, DuplicateAudioInputIssueKind.MissingKeptFormat));
                    }
                });
            var adopted = new Dictionary<int, string>();
            for (int index = 0; index < loaded.ResourcesByIndex.Length; index++)
            {
                if (loaded.ResourcesByIndex[index] is { } resource)
                {
                    adopted.Add(index, resource.Path);
                }
            }
            if (!loaded.ResourcesByIndex.Any(source => source?.Audio.FrameCount > 0))
            {
                return new(null, DuplicateAudioPreviewFailure.NoAudio, InputIssues: issues);
            }
            // 入力の選定は完了済みです。次の合成・一時保存の成否で、参照間の診断を失いません。
            side = side with { UsedPaths = adopted, InputIssues = issues };
            // BGAだけの末尾などを含む譜面長ではなく、実際の出力フレーム数を確保直前に確認します。
            using var writer = new BMSAutoPlayWriter(chart);
            writer.AdoptPreparedSong(PreparedBmsSong.FromLoadedResources(chart, loaded), token);
            (AudioPcmFormat format, float[] samples) = writer.RenderRawPcm(token, progress, expected =>
            {
                if (expected.ByteCount <= budget) { return null; }
                token.ThrowIfCancellationRequested();
                openedTemporary = true;
                return temporary.Open(keepWav, expected, out file);
            });
            if (file == null)
            {
                var audio = new DecodedAudio(format.SampleRate, format.ChannelLayout, samples);
                return side with { Audio = new(audio) };
            }

            token.ThrowIfCancellationRequested();
            published = true;
            return side with { Audio = new(file) };
        }
        catch (DuplicateAudioPreviewException failure)
        {
            return side with { Failure = failure.Reason, Detail = failure.Detail };
        }
        catch (AudioSourceFatalException failure) when (failure.InnerException is AggregateException errors
            && errors.Flatten().InnerExceptions is { Count: > 0 } causes
            && causes.All(error => error is DuplicateAudioPreviewException))
        {
            var cause = (DuplicateAudioPreviewException)causes[0];
            return side with { Failure = cause.Reason, Detail = cause.Detail };
        }
        catch (Exception failure) when (openedTemporary && DuplicateAudioTemporaryWorkspace.IsTemporaryFailure(failure))
        {
            DuplicateAudioTemporaryWorkspace.LogCleanup(file?.Path ?? string.Empty, failure);
            return side with { Failure = DuplicateAudioPreviewFailure.TemporaryUnavailable, Detail = file?.Path };
        }
        finally
        {
            if (file != null && !published) { temporary.Discard(file); }
        }
    }

    internal static void CheckBudget(long bytes, long budget)
    {
        if (bytes < 0 || bytes > budget)
        {
            throw new DuplicateAudioPreviewException(DuplicateAudioPreviewFailure.TooLong, FormatByteLimit(bytes, budget));
        }
    }

    internal static string FormatByteLimit(long required, long limit)
    {
        const double mib = 1024d * 1024;
        return $"{required / mib:0.##} MiB / {limit / mib:0.##} MiB";
    }
}

/// <summary>詳細窓だけが所有する可聴セッションです。一度に片側だけを出し、停止時に所有資源を回収します。</summary>
internal sealed class DuplicateAudioInspectionOutput(DuplicateAudioInspectionOutput.InitializeSession? initializeSession = null)
{
    /// <summary>取得したセッションを、後続初期化の失敗時でも回収できるよう呼出元へ渡す境界です。</summary>
    internal delegate void InitializeSession(PlayerSettingsSnapshot settings, out BassAudioSession owned);

    private readonly InitializeSession startSession = initializeSession ?? StartAudibleSession;
    private BassAudioSession? session;
    private BassAudioPlayer? player;
    private (Task Lifetime, TaskCompletionSource Stop)? ownership;

    /// <summary>直列の音声操作の終端で、出力か読取り元の解放待ちが残っているかを示します。</summary>
    internal bool HoldsAudio => session != null || player != null || ownership != null;

    /// <summary>
    /// 現在のPCM内の位置と自然終端を取得します。反対側への切替時だけは旧側の短読を自然終端とせず、
    /// 位置を引き継ぎます。短読の通知と音量補正の解除は <see cref="PlayAsync"/> の旧音声解放時に行います。
    /// </summary>
    internal (double Position, bool Ended) ReadClock(bool switchingSide = false)
    {
        if (player == null) { return (0, true); }
        try
        {
            double position = player.CurrentTime.TotalSeconds;
            bool stopped = player.PlayState == PlayState.Stopped;
            return (position, stopped && player.TemporaryPcmReadFailure == null);
        }
        finally
        {
            if (!switchingSide) { ThrowIfTemporaryReadFailed(); }
        }
    }

    /// <summary>
    /// 音声を同じ秒から切り替え、前の音声を解放するまでに判明した一時PCMの失敗は別の結果として伝えます。
    /// 失敗した実体が指定した比較相手なら、共通のクリップ対策だけを残した音量で開始します。
    /// </summary>
    internal async Task PlayAsync(DuplicateAudioPreviewPcm pcm, PlayerSettingsSnapshot settings, double position, float gain, CancellationToken token,
        Action<TemporaryPcmReadException>? reportReadFailure = null, (FloatPcmFile File, float Gain)? gainWithoutCompanion = null)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if (ownership == null)
            {
                ReleaseSession();
                var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var stop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                ownership = (OwnSessionAsync(settings, started, stop.Task), stop);
                await started.Task.ConfigureAwait(false);
            }
            if (session == null) { throw new InvalidOperationException("The preview did not initialize an audio session."); }

            if (player is { } previous)
            {
                previous.Dispose();
                if (!previous.NativeReleaseConfirmed) { throw previous.CreateSourceReleaseFailure(); }
                player = null;
                if (previous.TemporaryPcmReadFailure is { } failure)
                {
                    reportReadFailure?.Invoke(failure);
                    if (ReferenceEquals(failure.File, pcm.File)) { throw failure; }
                    if (gainWithoutCompanion is { } unpaired && ReferenceEquals(failure.File, unpaired.File)) { gain = unpaired.Gain; }
                }
            }
            token.ThrowIfCancellationRequested();
            player = pcm.CreateVoice("WAV/OGG comparison", session);
            try
            {
                player.CurrentTime = TimeSpan.FromSeconds(position);
                player.Volume = gain;
                // 一時PCMを開いてシークする間にも、譜面変更や窓の閉鎖で再生要求が失効します。
                token.ThrowIfCancellationRequested();
                player.Play(PlayWith.DEFAULT);
                await session.WaitForOutputReadyAsync().WaitAsync(TimeSpan.FromSeconds(5), token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
            }
            finally
            {
                if (!token.IsCancellationRequested) { ThrowIfTemporaryReadFailed(); }
            }
        }
        catch
        {
            await StopAsync(reportReadFailure).ConfigureAwait(false);
            throw;
        }
    }

    // この継続内で取得した受付を実解放まで持ち、別要求が先に受付を取得して解放を拒むことを防ぎます。
    private async Task OwnSessionAsync(PlayerSettingsSnapshot settings, TaskCompletionSource started, Task stopping)
    {
        try
        {
            using IDisposable request = DuplicateAudioPreview.EnterSound();
            if (BassAudioPlayer.ActiveSession != null)
            {
                throw new DuplicateAudioPreviewException(DuplicateAudioPreviewFailure.Busy);
            }
            try
            {
                startSession(settings, out session);
                if (session == null) { throw new InvalidOperationException("The preview did not initialize an audio session."); }
                started.SetResult();
                await stopping.ConfigureAwait(false);
            }
            finally { ReleaseSession(); }
        }
        catch (Exception failure) when (started.TrySetException(failure))
        {
            // 開始に失敗した場合は開始待ちに通知済みです。開始後の解放失敗は寿命のTaskへ返します。
        }
    }

    private static void StartAudibleSession(PlayerSettingsSnapshot settings, out BassAudioSession owned)
    {
        BassAudioPlaybackRuntime.ThrowIfAudiblePlaybackUsesNullDevice(settings.PlayerDriver, settings.PlayerDevice, settings.PlayerDeviceName);
        BassAudioPlayer.InitializeOwned(settings.AudioOutputRequest, settings.PlayerVolume, out owned);
    }

    /// <summary>同じ試聴（設定や測定値ではない）の再生位置を変更します。</summary>
    internal void Seek(double position)
    {
        try { if (player != null) { player.CurrentTime = TimeSpan.FromSeconds(position); } }
        finally { ThrowIfTemporaryReadFailed(); }
    }

    private void ThrowIfTemporaryReadFailed()
    {
        if (player?.TemporaryPcmReadFailure is { } failure) { throw failure; }
    }

    /// <summary>生PCM・波形に手を加えず、鳴っている側の音量だけを変更します。</summary>
    internal void SetListeningGain(float gain)
    {
        if (player != null) { player.Volume = gain; }
    }

    /// <summary>この窓の音声だけを解放し、コールバック終端までに記録した一時PCMの読取り失敗を伝えます。</summary>
    internal async Task StopAsync(Action<TemporaryPcmReadException>? reportReadFailure = null)
    {
        BassAudioPlayer? previous = player;
        try
        {
            try { previous?.Dispose(); }
            finally
            {
                if (ownership is { } owned)
                {
                    try
                    {
                        owned.Stop.SetResult();
                        await owned.Lifetime.ConfigureAwait(false);
                    }
                    finally { ownership = null; }
                }
                else { ReleaseSession(); }
            }
        }
        finally
        {
            // 個別の解放が失敗した場合も、セッションが残した音声は次の回収で終端まで観測します。
            if (session == null || previous?.NativeReleaseConfirmed != false) { player = null; }
            if (previous?.TemporaryPcmReadFailure is { } failure) { reportReadFailure?.Invoke(failure); }
        }
    }

    private void ReleaseSession()
    {
        DuplicateAudioPreview.Release(session);
        session = null;
    }
}
