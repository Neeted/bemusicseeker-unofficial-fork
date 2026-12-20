#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using BeMusicSeeker.Models;
using BeMusicSeeker.ViewModels;
using Ribbit.Logging;
using Ribbit.Media.Audio;
using Strings = BeMusicSeeker.Properties.Resources;

namespace BeMusicSeeker.Views;

/// <summary>表示中の比較、音声の単一の所有者、閉鎖時の回収を持つ非モーダル窓です。</summary>
public partial class DuplicateAudioInspectionWindow : ThemedWindow
{
    private readonly DuplicateAudioPreview maker;
    private readonly Func<(PlayerSettingsSnapshot Player, bool Smart, bool KeepProtected)> captureSettings;
    private readonly Func<bool> ordinaryPlaying;
    private readonly DuplicateAudioInspectionOutput output;
    private readonly DispatcherTimer clock;
    private CancellationTokenSource? current;
    private Task work = Task.CompletedTask;
    private DuplicateAudioDeck? listening;
    private DuplicateAudioDeck? pendingListening;
    private readonly List<DuplicateAudioTemporaryWorkspace> retiredSongPcm = [];
    private PairRow? materialToLoad;
    private bool listeningB;
    private DuplicateAudioInspectionTarget? activeGroup;
    private bool updatingRows;
    private bool closed;

    internal DuplicateAudioInspectionWindow(DuplicateAudioPreview maker,
        Func<(PlayerSettingsSnapshot Player, bool Smart, bool KeepProtected)> captureSettings, Func<bool> ordinaryPlaying,
        DuplicateAudioInspectionOutput.InitializeSession? initializeOutput = null)
    {
        output = new(initializeOutput);
        this.maker = maker;
        this.captureSettings = captureSettings;
        this.ordinaryPlaying = ordinaryPlaying;
        InitializeComponent();
        clock = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(100) };
        clock.Tick += Tick;
        Header(resultColumn, nameof(Strings.AudioInspectionResult));
        Header(nameColumn, nameof(Strings.AudioInspectionName));
        Header(reasonColumn, nameof(Strings.AudioInspectionReason));
        Header(hintColumn, nameof(Strings.AudioInspectionHint));
        Header(groupColumn, nameof(Strings.AudioInspectionGroup));
        ConnectDeck(materials);
        ConnectDeck(song);
    }

    /// <summary>閉鎖後も音声終了と取消済みの実作業の回収を表すTaskです。</summary>
    internal Task WorkCompletion => work;

    /// <summary>選択行の診断を入れ替えます。検査・クリップボード書込みは行いません。</summary>
    internal void ShowTargets(IReadOnlyList<DuplicateAudioInspectionTarget> targets)
    {
        updatingRows = true;
        try
        {
            PairRow[] rows = targets.SelectMany((target, index) => target.Diagnostics.Select(pair => new PairRow(target, pair, index)))
                .OrderBy(row => row.Priority)
                .ThenBy(row => row.GroupIndex)
                .ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(row => row.Pair.WavPath, StringComparer.OrdinalIgnoreCase)
                .ThenBy(row => row.Pair.OggPath, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            pairs.ItemsSource = rows;
            resultColumn.SortDirection = ListSortDirection.Ascending;
            pairs.SelectedIndex = rows.Length == 0 ? -1 : 0;
            int empty = targets.Count(target => target.Diagnostics.Count == 0);
            noDiagnostics.Text = Format(Strings.AudioInspectionNoDiagnostics, empty);
            noDiagnostics.Visibility = empty > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        finally { updatingRows = false; }
        SelectPair();
    }

    private static void Header(DataGridColumn column, string name) => BindingOperations.SetBinding(column, DataGridColumn.HeaderProperty,
        new Binding("Resources." + name) { Source = ResourceService.Current, Mode = BindingMode.OneWay });

    private void ConnectDeck(DuplicateAudioDeck deck)
    {
        deck.PlayRequested += useB => StartListening(deck, useB);
        deck.PauseRequested += () =>
        {
            if (!CaptureListeningPosition(deck)) { return; }
            Queue(deck);
        };
        deck.ListeningGainChanged += () =>
        {
            if (ReferenceEquals(listening, deck) && current == null)
            {
                HandleClock(deck, () => output.SetListeningGain(deck.GetGain(listeningB)));
            }
        };
        deck.PositionChanged += value =>
        {
            if (!ReferenceEquals(listening, deck) || current != null) { return; }
            double duration = DuplicateAudioWaveforms.Seconds(deck.Pair?.GetSide(listeningB).Audio);
            if (value >= duration) { Queue(deck); }
            else
            {
                HandleClock(deck, () =>
                {
                    // 終わった素材の時計ではなく、今指定された位置を次の開始点にする。
                    if (deck == materials && output.Ended) { Queue(deck); }
                    else { output.Seek(value); }
                });
            }
        };
    }

    private void PairChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!updatingRows) { SelectPair(); }
    }

    private void SelectPair()
    {
        if (closed) { return; }
        if (pairs.SelectedItem is not PairRow row)
        {
            materialTitle.Text = materialDetails.Text = materialSummary.Text = string.Empty;
            materials.ShowPair(null);
            materialToLoad = null;
            activeGroup = null;
            updatingRows = true;
            try { charts.ItemsSource = null; }
            finally { updatingRows = false; }
            ResetChart();
            Queue(materials);
            return;
        }

        materialTitle.Text = row.Name + "    " + row.Result;
        materialTitle.SetResourceReference(Control.ForegroundProperty, row.IsNonEquivalent ? "App.WarningTextBrush" : "App.TextBrush");
        materialDetails.Text = DescribeMeasurement(row.Pair);
        bool sameGroup = ReferenceEquals(activeGroup, row.Target);
        if (!sameGroup)
        {
            activeGroup = row.Target;
            updatingRows = true;
            try
            {
                charts.ItemsSource = row.Target.Charts.Select(chart => new ChartRow(chart)).ToArray();
                charts.SelectedIndex = charts.Items.Count == 0 ? -1 : 0;
            }
            finally { updatingRows = false; }
            ResetChart();
        }
        materials.ShowPair(null);
        materialSummary.Text = string.Empty;
        materialToLoad = row;
        if (sameGroup && (preparingChart || pendingListening == song || current == null && listening == song))
        {
            // 曲の合成や試聴を取り替えず、音声の解放時に最新の一組だけを準備します。
            Refresh();
        }
        else { Queue(materials); }
    }

    private static string DescribeMeasurement(DuplicateMergeAudioPairDiagnostic pair)
    {
        DuplicateMergeAudioPairMeasurement m = pair.Measurement;
        DuplicateMergeAudioComparison? c = m.Comparison;
        string wavFormat = m.Wav.FormatTag == null ? DuplicateMergeAudioDiagnosticPresentation.MissingValue : DuplicateMergeAudioDiagnosticPresentation.FormatWavFormat(m.Wav.FormatTag);
        return string.Join(Environment.NewLine, "WAV · " + pair.WavPath,
            $"{wavFormat} · {FormatNumber(m.Wav.BitsPerSample)} bit · {FormatNumber(m.Wav.SampleRate)} Hz · {FormatNumber(m.Wav.Channels)} ch · {FormatNumber(m.Wav.Seconds)} s · {FormatNumber(m.Wav.Frames)} frames · {FormatNumber(m.Wav.FileBytes)} B",
            "OGG · " + pair.OggPath,
            $"{FormatNumber(m.Ogg.SampleRate)} Hz · {FormatNumber(m.Ogg.Channels)} ch · {FormatNumber(m.Ogg.Seconds)} s · {FormatNumber(m.Ogg.Frames)} frames · {FormatNumber(m.Ogg.FileBytes)} B · {FormatNumber(m.Ogg.AverageKbps)} kbps",
            $"FRAME_DIFF {FormatNumber(m.FrameDifference)}   EXCESS_SILENT {(m.ExcessSilent?.ToString().ToUpperInvariant() ?? DuplicateMergeAudioDiagnosticPresentation.MissingValue)}",
            $"CORRELATION {FormatNumber(c?.Correlation)}   VOLUME_DB {FormatNumber(c?.VolumeDb)}   LOW_VOLUME_DB {FormatNumber(c?.LowVolumeDb)}",
            $"LOW_ERROR_1K {FormatNumber(c?.LowErrorRatio1k)}   LOW_ERROR_4K {FormatNumber(c?.LowErrorRatio4k)}   SEGMENT_MIN_DB {FormatNumber(c?.SegmentMinDb)}");
    }

    private async Task ReadMaterialAsync(PairRow row, CancellationToken token)
    {
        if (ordinaryPlaying()) { throw new DuplicateAudioPreviewException(DuplicateAudioPreviewFailure.Busy); }
        int quality = captureSettings().Player.SampleRateConversionQuality;
        DuplicateAudioPreviewPair result = await Task.Run(() => maker.ReadPair(row.Pair, quality, token), token);
        token.ThrowIfCancellationRequested();
        materials.ShowPair(result);
        materialSummary.Text = Describe(result);
    }

    private void ChartChanged(object sender, SelectionChangedEventArgs args)
    {
        if (updatingRows) { return; }
        ResetChart();
        if (listening == song || pendingListening == song || preparingChart) { Queue(song); }
        else if (retiredSongPcm.Count != 0) { work = ReleaseRetiredSongPcmAsync(work); }
        Refresh();
    }

    private void SetEmptySong()
    {
        if (song.Pair?.Temporary is { } temporary) { retiredSongPcm.Add(temporary); }
        song.ShowPair(null);
    }

    private void ResetChart()
    {
        SetEmptySong();
        chartTitle.Text = (charts.SelectedItem as ChartRow)?.Title ?? string.Empty;
        songSummary.Text = activeGroup is { CanPreview: false } ? Strings.AudioInspectionPlacement : string.Empty;
        changedSources.Visibility = Visibility.Collapsed;
        sourceText.Text = string.Empty;
    }

    private bool preparingChart;

    private void PrepareChart(object sender, RoutedEventArgs args)
    {
        if (activeGroup is not { CanPreview: true } group || charts.SelectedItem is not ChartRow chart) { return; }
        if (!CaptureListeningPosition(materials)) { return; }
        (PlayerSettingsSnapshot Player, bool Smart, bool KeepProtected) settings = captureSettings();
        SetEmptySong();
        songSummary.Text = string.Empty;
        changedSources.Visibility = Visibility.Collapsed;
        sourceText.Text = string.Empty;
        chartProgress.IsIndeterminate = true;
        chartProgress.Value = 0;
        Queue(song, async token =>
        {
            if (ordinaryPlaying()) { throw new DuplicateAudioPreviewException(DuplicateAudioPreviewFailure.Busy); }
            int lastBucket = -1;
            DuplicateAudioPreviewPair result = await Task.Run(() => maker.RenderChart(group, chart.Path, settings.Smart,
                settings.KeepProtected, settings.Player, token, (isB, ratio) =>
                {
                    double combined = ((isB ? 1 : 0) + ratio) / 2;
                    int bucket = (int)(combined * 40);
                    if (bucket == lastBucket) { return; }
                    lastBucket = bucket;
                    _ = Dispatcher.InvokeAsync(() =>
                    {
                        if (!token.IsCancellationRequested && !closed && preparingChart && current?.Token == token)
                        {
                            chartProgress.IsIndeterminate = false;
                            chartProgress.Value = combined;
                        }
                    }, DispatcherPriority.Background);
                }), token);
            bool adopted = false;
            try
            {
                token.ThrowIfCancellationRequested();
                song.ShowPair(result);
                adopted = true;
            }
            finally
            {
                if (!adopted) { await Task.Run(result.Dispose); }
            }
            songSummary.Text = Describe(result);
            if (result.A is { Audio: not null, UsedPaths: { } left } && result.B is { Audio: not null, UsedPaths: { } right })
            {
                IEnumerable<string> changes = left.OrderBy(item => item.Key)
                    .Where(item => right.TryGetValue(item.Key, out string? other) && !PathEquals(item.Value, other))
                    .Select(item => "A · " + item.Value + Environment.NewLine + "B · " + right[item.Key])
                    .Distinct(StringComparer.OrdinalIgnoreCase);
                sourceText.Text = string.Join(Environment.NewLine, changes);
                changedSources.Visibility = sourceText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
        }, RequestKind.PrepareChart);
    }

    private void StartListening(DuplicateAudioDeck deck, bool sideB)
    {
        if (deck == materials && materialToLoad != null)
        {
            if (current != null) { return; }
            if (ordinaryPlaying()) { deck.SetActionError(Strings.AudioInspectionBusy); return; }
            CaptureSongEndBeforeSwitch();
            Queue(materials, playMaterialSide: sideB);
            return;
        }
        if (deck.Pair is not { } pair || pair.GetSide(sideB).Audio is not { FrameCount: > 0 } pcm) { return; }
        double start = deck.Position;
        if (listening == deck && !HandleClock(deck, () => start = ReadListeningClock(deck).Position)) { return; }
        // 切替先の範囲外なら、共通位置と現在の音には触れません。
        if (start >= DuplicateAudioWaveforms.Seconds(pcm)) { return; }
        if (ordinaryPlaying())
        {
            deck.SetActionError(Strings.AudioInspectionBusy);
            return;
        }
        if (listening == deck) { deck.SetPosition(start); }
        else if (deck == song && !CaptureListeningPosition(materials)) { return; }
        else if (deck == materials) { CaptureSongEndBeforeSwitch(); }
        float gain = deck.GetGain(sideB);
        (FloatPcmFile File, float Gain)? gainWithoutCompanion =
            deck == song && listening == deck && listeningB != sideB && pair.GetSide(!sideB).Audio?.File is { } companion
                ? (companion, pair.Waves.OutputGain) : null;
        PlayerSettingsSnapshot settings = captureSettings().Player;
        Queue(deck, token => PlayOutputAsync(deck, sideB, pcm, settings, start, gain, token, gainWithoutCompanion), RequestKind.Play);
    }

    private void CaptureSongEndBeforeSwitch()
    {
        if (listening != song) { return; }
        // タイマーより先に素材へ切り替えたときも、すでに終わった曲だけは末尾に確定します。
        HandleClock(song, () =>
        {
            (double position, bool ended) = ReadListeningClock(song);
            if (ended) { song.SetPosition(position); }
        }, replacingOutput: true);
    }

    private async Task PlayOutputAsync(DuplicateAudioDeck deck, bool sideB, DuplicateAudioPreviewPcm pcm, PlayerSettingsSnapshot settings,
        double start, float gain, CancellationToken token, (FloatPcmFile File, float Gain)? gainWithoutCompanion = null)
    {
        await RunOutputAsync(report => output.PlayAsync(pcm, settings, start, gain, token, report, gainWithoutCompanion), token);
        if (token.IsCancellationRequested)
        {
            // 開始は完了しても画面へ採用されなかった音を、後続の領域回収より先に解放します。
            listening = null;
            await RetryOutputReleaseAsync();
            token.ThrowIfCancellationRequested();
        }
        listening = deck;
        listeningB = sideB;
        clock.Start();
    }

    private void Tick(object? sender, EventArgs args)
    {
        if (listening is not { } deck || current != null) { return; }
        HandleClock(deck, () =>
        {
            (double position, bool ended) = ReadListeningClock(deck);
            deck.SetPosition(position);
            if (ended) { Queue(deck); }
        });
    }

    // 操作とタイマーのどちらが先でも、素材の自然終端は先頭、曲の自然終端はその側の末尾とする。
    private (double Position, bool Ended) ReadListeningClock(DuplicateAudioDeck deck)
    {
        double position = output.Position;
        if (!output.Ended) { return (position, false); }
        return (deck == materials ? 0 : DuplicateAudioWaveforms.Seconds(deck.Pair?.GetSide(listeningB).Audio), true);
    }

    private bool CaptureListeningPosition(DuplicateAudioDeck deck)
        => listening != deck || HandleClock(deck, () => deck.SetPosition(ReadListeningClock(deck).Position));

    private bool HandleClock(DuplicateAudioDeck deck, Action read, bool replacingOutput = false)
    {
        try
        {
            if (!BassAudioRuntime.TryEnterAudioCallbackOperation(out BassAudioOperationLease operation)) { return false; }
            using (operation) { read(); }
            return true;
        }
        catch (Exception failure)
        {
            // 一時停止や直後の選択が停止要求を取り替えても、確認済みの読取り失敗はその場で反映します。
            InvalidateUnreadableSong(failure);
            // デッキ切替では後続のPlayが旧音を解放するため、時計の失敗で新しい音を止めません。
            NLogWrapper.FileLogger?.Error(failure, "Duplicate audio inspection clock");
            if (!replacingOutput)
            {
                Queue(deck, _ =>
                {
                    if (failure is not TemporaryPcmReadException) { deck.SetActionError(DescribeFailure(failure, preparing: false)); }
                    return Task.CompletedTask;
                });
            }
            return false;
        }
    }

    private void InvalidateUnreadableSong(Exception failure)
    {
        if (failure is not TemporaryPcmReadException read || song.Pair is not { } currentPair) { return; }
        DuplicateAudioPreviewPair remaining = currentPair.WithoutUnreadableFile(read.File);
        if (ReferenceEquals(remaining, currentPair)) { return; }
        song.ShowPair(remaining, song.Position);
        song.Refresh(listening == song && remaining.GetSide(listeningB).Audio != null, current != null);
        songSummary.Text = Describe(remaining);
    }

    private void CancelWork(object sender, RoutedEventArgs args)
    {
        if (preparingChart) { Queue(song); }
    }

    private enum RequestKind { Stop, PrepareChart, Play }

    private void Queue(DuplicateAudioDeck deck, Func<CancellationToken, Task>? action = null, RequestKind kind = RequestKind.Stop,
        bool? playMaterialSide = null)
    {
        if (closed) { return; }
        current?.Cancel();
        var request = new CancellationTokenSource();
        current = request;
        preparingChart = kind == RequestKind.PrepareChart;
        pendingListening = kind == RequestKind.Play ? deck : null;
        clock.Stop();
        Refresh();
        work = RunAsync(work, request, action, deck, kind, playMaterialSide);
    }

    private async Task RunAsync(Task prior, CancellationTokenSource request, Func<CancellationToken, Task>? action,
        DuplicateAudioDeck deck, RequestKind kind, bool? playMaterialSide)
    {
        CancellationToken token = request.Token;
        try
        {
            if (!await TryStageAsync(deck, () => prior)) { return; }
            if (kind != RequestKind.Play)
            {
                listening = null;
                if (!await TryStageAsync(deck, () => RetryOutputReleaseAsync(retryTemporary: kind == RequestKind.PrepareChart))) { return; }
            }
            deck.SetActionError(string.Empty);
            if (action != null) { await TryStageAsync(deck, () => action(token), preparing: kind == RequestKind.PrepareChart); }
            if (token.IsCancellationRequested || listening != null || output.HoldsAudio || materialToLoad is not { } row) { return; }

            // この受付の実終端までに残った最新素材を一度だけ読む。閉鎖・選び直しは同じ取消で失効する。
            materialToLoad = null;
            preparingChart = false;
            pendingListening = null;
            Refresh();
            if (await TryStageAsync(materials, () => ReadMaterialAsync(row, token), preparing: true) && playMaterialSide is bool sideB
                && materials.Pair?.GetSide(sideB).Audio is { FrameCount: > 0 } pcm)
            {
                if (ordinaryPlaying()) { materials.SetActionError(Strings.AudioInspectionBusy); return; }
                Refresh();
                await TryStageAsync(materials, () => PlayOutputAsync(materials, sideB, pcm, captureSettings().Player,
                    materials.Position, materials.GetGain(sideB), token));
            }
        }
        finally
        {
            if (ReferenceEquals(current, request))
            {
                current = null;
                preparingChart = false;
                pendingListening = null;
                if (!closed) { Refresh(); }
            }
            request.Dispose();
        }

        async Task<bool> TryStageAsync(DuplicateAudioDeck owner, Func<Task> stage, bool preparing = false)
        {
            try
            {
                await stage();
                return !token.IsCancellationRequested;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception failure)
            {
                listening = null;
                if (!closed)
                {
                    InvalidateUnreadableSong(failure);
                    if (!token.IsCancellationRequested && failure is not TemporaryPcmReadException)
                    {
                        owner.SetActionError(DescribeFailure(failure, preparing));
                    }
                }
                if (failure is not DuplicateAudioPreviewException || failure.InnerException != null)
                {
                    NLogWrapper.FileLogger?.Error(failure, "Duplicate audio inspection");
                }
            }
            return false;
        }
    }

    private void Refresh()
    {
        bool busy = current != null;
        prepareChart.IsEnabled = !busy && activeGroup?.CanPreview == true && charts.SelectedItem != null;
        chartWork.Visibility = preparingChart ? Visibility.Visible : Visibility.Collapsed;
        materials.Refresh(listening == materials, busy, canPrepareForPlayback: materialToLoad != null);
        song.Refresh(listening == song, busy);
    }

    private void WindowKeyDown(object sender, KeyEventArgs args)
    {
        if (args.Key == Key.Escape)
        {
            args.Handled = true;
            Close();
        }
    }

    /// <inheritdoc />
    protected override void OnClosed(EventArgs args)
    {
        closed = true;
        clock.Stop();
        clock.Tick -= Tick;
        current?.Cancel();
        materialToLoad = null;
        listening = null;
        materials.ShowPair(null);
        SetEmptySong();
        work = ReleaseAfterCloseAsync(work);
        base.OnClosed(args);
    }

    private async Task ReleaseAfterCloseAsync(Task prior)
    {
        try { await prior; }
        finally { await RetryOutputReleaseAsync(); }
    }

    /// <summary>出力を解放した後に、一時PCMの旧結果を回収します。閉鎖後の再試行にも使います。</summary>
    internal async Task RetryOutputReleaseAsync(bool retryTemporary = false)
    {
        await RunOutputAsync(output.StopAsync);
        if (retryTemporary) { await Task.Run(maker.RetryTemporaryCleanup); }
        await ReleaseRetiredSongPcmAsync(Task.CompletedTask);
    }

    private async Task RunOutputAsync(Func<Action<TemporaryPcmReadException>, Task> action, CancellationToken token = default)
    {
        List<TemporaryPcmReadException>? failures = null;
        // 旧音の読取り失敗は、次の音の開始・停止の成否とは別に画面へ渡します。
        try { await Task.Run(() => action(failure => (failures ??= []).Add(failure)), token); }
        finally
        {
            if (failures != null)
            {
                foreach (TemporaryPcmReadException failure in failures) { InvalidateUnreadableSong(failure); }
            }
        }
    }

    private async Task ReleaseRetiredSongPcmAsync(Task prior)
    {
        await prior;
        // 素材の再生を維持できる場合を除き、旧曲の音声解放を確認するまでPCMを回収へ渡しません。
        if (output.HoldsAudio && listening != materials) { return; }
        while (retiredSongPcm.Count > 0)
        {
            DuplicateAudioTemporaryWorkspace released = retiredSongPcm[^1];
            await Task.Run(released.Dispose);
            retiredSongPcm.Remove(released);
        }
    }

    private static string Describe(DuplicateAudioPreviewPair pair)
    {
        var lines = new List<string>();
        if (pair.A.Failure is { } common && pair.B.Failure == common && pair.A.Detail == pair.B.Detail)
        {
            lines.Add("A / B · " + DescribeFailure(common, pair.A.Detail));
        }
        else
        {
            if (pair.A.Failure is { } a) { lines.Add("A · " + DescribeFailure(a, pair.A.Detail)); }
            if (pair.B.Failure is { } b) { lines.Add("B · " + DescribeFailure(b, pair.B.Detail)); }
        }
        foreach (IGrouping<(bool A, bool B, DuplicateAudioInputIssueKind Kind), (bool A, bool B, DuplicateAudioInputIssue Issue)> group in pair.ReportedInputs().GroupBy(item => (item.A, item.B, item.Issue.Kind)))
        {
            (bool a, bool b, DuplicateAudioInputIssueKind kind) = group.Key;
            string side = a && b ? "A / B" : a ? "A" : "B";
            string message = kind switch
            {
                DuplicateAudioInputIssueKind.Missing => Strings.AudioInspectionOmittedMissing,
                DuplicateAudioInputIssueKind.Unreadable => Strings.AudioInspectionOmittedUnreadable,
                _ => Strings.AudioInspectionMissingKept
            };
            IEnumerable<string> names = group.Select(item => item.Issue.Name);
            if (kind == DuplicateAudioInputIssueKind.MissingKeptFormat) { names = names.Select(name => name + (a ? ".wav" : ".ogg")); }
            lines.Add(side + " · " + Format(message, string.Join(", ", names.Distinct(StringComparer.Ordinal))));
        }
        if (pair.A.SizeChanged || pair.B.SizeChanged) { lines.Add(Strings.AudioInspectionChanged); }
        if (pair.Waves.Residual is { } residual)
        {
            if (residual.Rms > 0 || !residual.SameLength || residual.Resampled)
            {
                lines.Add(Format(Strings.AudioInspectionDelta, Db(residual.Rms)));
            }
            if (!residual.SameLength)
            {
                string tail = Format(Strings.AudioInspectionTail, Math.Abs(DuplicateAudioWaveforms.Seconds(pair.A.Audio)
                    - DuplicateAudioWaveforms.Seconds(pair.B.Audio)), Db(residual.TailPeak));
                lines.Add(residual.TailPeak > 0 ? tail + " (" + DuplicateAudioDeck.Clock(residual.TailAtSeconds) + ")" : tail);
            }
        }
        return string.Join(Environment.NewLine, lines);
    }

    private static string DescribeFailure(Exception failure, bool preparing) => failure is DuplicateAudioPreviewException known
        ? DescribeFailure(known.Reason, known.Detail)
        : preparing ? Strings.AudioInspectionPrepareFailed : Strings.AudioInspectionPlaybackFailed;

    private static string DescribeFailure(DuplicateAudioPreviewFailure reason, string? path) => (reason switch
    {
        DuplicateAudioPreviewFailure.Busy => Strings.AudioInspectionBusy,
        DuplicateAudioPreviewFailure.Placement => Strings.AudioInspectionPlacement,
        DuplicateAudioPreviewFailure.MissingResource => Strings.AudioInspectionMissing,
        DuplicateAudioPreviewFailure.NoAudio => Strings.AudioInspectionNoAudio,
        DuplicateAudioPreviewFailure.TooLong => Strings.AudioInspectionTooLong,
        DuplicateAudioPreviewFailure.TemporaryUnavailable => Strings.AudioInspectionTemporary,
        _ => Strings.AudioInspectionPrepareFailed
    }) + (string.IsNullOrEmpty(path) ? string.Empty : " " + path);

    private static string Format(string message, params object[] args) => string.Format(CultureInfo.CurrentCulture, message, args);
    private static string FormatNumber(double? number) => number?.ToString("0.###", CultureInfo.CurrentCulture) ?? DuplicateMergeAudioDiagnosticPresentation.MissingValue;
    private static string Db(double amplitude) => amplitude == 0 ? "−∞" : FormatNumber(20 * Math.Log10(amplitude));
    private static bool PathEquals(string a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    internal sealed record ChartRow(ChartFile Chart)
    {
        public string Title => Chart.Title;
        public string Path => Chart.Path;
        public string FileName => System.IO.Path.GetFileName(Chart.Path);
    }

    internal sealed record PairRow(DuplicateAudioInspectionTarget Target, DuplicateMergeAudioPairDiagnostic Pair, int GroupIndex)
    {
        public string Name => Pair.Name;
        public string Folder => Target.Folder;
        public string FolderName => FolderLabel(Folder);
        public string WavOrigin => FolderLabel(Pair.WavFolder);
        public string OggOrigin => FolderLabel(Pair.OggFolder);
        public string WavPath => Pair.WavPath;
        public string OggPath => Pair.OggPath;

        private static string FolderLabel(string folder)
        {
            string label = System.IO.Path.GetFileName(folder.TrimEnd('\\', '/'));
            return label.Length == 0 ? folder : label;
        }

        public bool IsNonEquivalent => Pair.Measurement.Result == DuplicateMergeAudioPairResult.NonEquivalent;
        public bool IsReadFailure => Pair.Measurement.Result == DuplicateMergeAudioPairResult.ReadFailure;
        public int Priority => IsNonEquivalent ? 0 : IsReadFailure ? 1 : 2;
        public string Result => (IsNonEquivalent ? "! " : IsReadFailure ? "? " : "") + DuplicateMergeAudioDiagnosticPresentation.ResultName(Pair.Measurement.Result);
        public string Reason => DuplicateMergeAudioDiagnosticPresentation.ReasonName(Pair.Measurement.Reason);
        public string Hint => DuplicateMergeAudioDiagnosticPresentation.FormatHints(Pair.Measurement.Hints);

    }
}
