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
using System.Windows.Interop;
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
    private SeekPause? seekPause;
    private IReadOnlyList<PairRow> rows = [];
    private int targetsWithoutDiagnostics;

    private static readonly Func<string> BusyMessage = () => Strings.AudioInspectionBusy;

    /// <summary>マウスでのシークで一時停止した試聴。後続の受付が入ると失効し、その試聴は再開しません。</summary>
    private sealed class SeekPause(DuplicateAudioDeck deck, CancellationTokenSource request, DuplicateAudioPreviewPair? pair, bool sideB)
    {
        internal DuplicateAudioDeck Deck { get; } = deck;
        /// <summary>一時停止として出力を解放する受付。</summary>
        internal CancellationTokenSource Request { get; } = request;
        internal DuplicateAudioPreviewPair? Pair { get; } = pair;
        internal bool SideB { get; } = sideB;
        /// <summary>解放の完了前にシークを終えたため、受付の終端で再開することを示します。</summary>
        internal bool ResumeAtEnd { get; set; }
    }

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
        Header(itemColumn, nameof(Strings.AudioInspectionItem));
        ConnectDeck(materials);
        ConnectDeck(song);
        ResourceService.Current.PropertyChanged += ResourcesChanged;
    }

    /// <summary>閉鎖後も音声終了と取消済みの実作業の回収を表すTaskです。</summary>
    internal Task WorkCompletion => work;

    /// <summary>選択行の診断を入れ替えます。検査・クリップボード書込みは行いません。</summary>
    internal void ShowTargets(IReadOnlyList<DuplicateAudioInspectionTarget> targets)
    {
        updatingRows = true;
        try
        {
            PairRow[] shown = targets.SelectMany((target, index) => target.Diagnostics.Select(pair => new PairRow(target, pair, index)))
                .OrderBy(row => row.Priority)
                .ThenBy(row => row.GroupIndex)
                .ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(row => row.Pair.WavPath, StringComparer.OrdinalIgnoreCase)
                .ThenBy(row => row.Pair.OggPath, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            rows = shown;
            pairs.ItemsSource = shown;
            resultColumn.SortDirection = ListSortDirection.Ascending;
            pairs.SelectedIndex = shown.Length == 0 ? -1 : 0;
            targetsWithoutDiagnostics = targets.Count(target => target.Diagnostics.Count == 0);
            UpdateNoDiagnostics();
            noDiagnostics.Visibility = targetsWithoutDiagnostics > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        finally { updatingRows = false; }
        SelectPair();
    }

    private void UpdateNoDiagnostics() => noDiagnostics.Text = Format(Strings.AudioInspectionNoDiagnostics, targetsWithoutDiagnostics);

    private void ResourcesChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (!string.IsNullOrEmpty(args.PropertyName) && args.PropertyName != nameof(ResourceService.Resources)) { return; }
        if (Dispatcher.CheckAccess()) { RefreshLanguage(); }
        else { Dispatcher.BeginInvoke(new Action(RefreshLanguage)); }
    }

    /// <summary>
    /// コードで組み立てた文言を、保持している検査結果と準備結果から現在の表示言語で作り直します。
    /// 検査・読込み・合成・試聴の受付は発行せず、選択・再生位置・表の並び順も変えません。
    /// </summary>
    private void RefreshLanguage()
    {
        if (closed) { return; }
        // 行を差し替えると選択とスクロールを失い、文言の列で並べた順も即座に変わるため、行の変更通知だけで更新します。
        foreach (PairRow row in rows) { row.NotifyLanguageChanged(); }
        UpdateNoDiagnostics();
        if (pairs.SelectedItem is PairRow selected) { ShowDiagnostic(selected); }
        UpdateMaterialSummary();
        UpdateSongSummary();
        materials.RefreshLanguage();
        song.RefreshLanguage();
    }

    private static void Header(DataGridColumn column, string name) => BindingOperations.SetBinding(column, DataGridColumn.HeaderProperty,
        new Binding("Resources." + name) { Source = ResourceService.Current, Mode = BindingMode.OneWay });

    private void ConnectDeck(DuplicateAudioDeck deck)
    {
        deck.PlayRequested += useB =>
        {
            StartListening(deck, useB);
            Refresh();
        };
        deck.StopRequested += () =>
        {
            deck.SetPosition(0);
            if (listening == deck || deck == song && preparingChart) { Queue(deck); }
        };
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
        deck.SeekDragStarted += () =>
        {
            if (!ReferenceEquals(listening, deck) || current != null) { return; }
            bool sideB = listeningB;
            if (!CaptureListeningPosition(deck)) { return; }
            Queue(deck);
            if (current is { } request) { seekPause = new(deck, request, deck.Pair, sideB); }
        };
        deck.SeekDragCompleted += () =>
        {
            if (seekPause is not { } pause || !ReferenceEquals(pause.Deck, deck)) { return; }
            // 一時停止の解放中に離しても再開を取りこぼさないよう、その受付の終端まで待ちます。
            if (ReferenceEquals(current, pause.Request)) { pause.ResumeAtEnd = true; return; }
            seekPause = null;
            ResumeAfterSeek(pause);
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
                    // 終わった音声の時計ではなく、今指定された位置を次の開始点にする。
                    if (output.ReadClock().Ended) { Queue(deck); }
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
            materialTitle.Text = materialResult.Text = materialDetails.Text = materialPaths.Text = string.Empty;
            measurementGrid.ItemsSource = null;
            materials.ShowPair(null);
            UpdateMaterialSummary();
            materialToLoad = null;
            activeGroup = null;
            updatingRows = true;
            try { charts.ItemsSource = null; }
            finally { updatingRows = false; }
            ResetChart();
            Queue(materials);
            return;
        }

        materialTitle.Text = row.Name;
        ShowDiagnostic(row);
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
        UpdateMaterialSummary();
        materialToLoad = row;
        if (sameGroup && (preparingChart || pendingListening == song || current == null && listening == song))
        {
            // 曲の合成や試聴を取り替えず、音声の解放時に最新の一組だけを準備します。
            Refresh();
        }
        else { Queue(materials); }
    }

    private void ShowDiagnostic(PairRow row)
    {
        materialResult.Text = row.Result;
        materialResult.SetResourceReference(Control.ForegroundProperty, row.IsNonEquivalent ? "App.WarningTextBrush" : "App.TextBrush");
        ShowMeasurement(row.Pair);
    }

    /// <summary>
    /// 上段の要約を、上段に表示中の準備結果から作ります。未準備なら空にします。
    /// 検査の詳細には改行付きの全文を、波形の下の固定1行の欄には改行を区切りに替えた文字列を示します。
    /// </summary>
    private void UpdateMaterialSummary()
    {
        string full = materials.Pair is { } pair ? Describe(pair) : string.Empty;
        materialSummaryDetails.Text = full;
        // 上限超過など、一つの診断の中にも改行があるため、行ではなく全文の改行をまとめて置き換えます。
        materialSummary.Text = full.ReplaceLineEndings(" | ");
    }

    /// <summary>下段の要約を、下段に表示中の準備結果から作ります。未準備で試聴できないグループなら配置の案内を示します。</summary>
    private void UpdateSongSummary() => songSummary.Text = song.Pair is { } pair ? Describe(pair)
        : activeGroup is { CanPreview: false } ? Strings.AudioInspectionPlacement : string.Empty;

    private sealed record MeasurementRow(string Label, string Wav, string Ogg);

    private void ShowMeasurement(DuplicateMergeAudioPairDiagnostic pair)
    {
        DuplicateMergeAudioPairMeasurement m = pair.Measurement;
        DuplicateMergeAudioComparison? c = m.Comparison;
        string missing = DuplicateMergeAudioDiagnosticPresentation.MissingValue;
        string wavFormat = m.Wav.FormatTag == null ? missing : DuplicateMergeAudioDiagnosticPresentation.FormatWavFormat(m.Wav.FormatTag);
        measurementGrid.ItemsSource = new MeasurementRow[]
        {
            new(Strings.AudioInspectionDuration, Value(m.Wav.Seconds, " s"), Value(m.Ogg.Seconds, " s")),
            new(Strings.AudioInspectionRate, Value(m.Wav.SampleRate, " Hz"), Value(m.Ogg.SampleRate, " Hz")),
            new(Strings.AudioInspectionChannels, Value(m.Wav.Channels), Value(m.Ogg.Channels)),
            new(Strings.AudioInspectionSize, Value(m.Wav.FileBytes, " B"), Value(m.Ogg.FileBytes, " B")),
            new(Strings.AudioInspectionFrames, Value(m.Wav.Frames), Value(m.Ogg.Frames)),
            new(Strings.AudioInspectionFormat, wavFormat, "OGG"),
            new(Strings.AudioInspectionBitDepth, Value(m.Wav.BitsPerSample, " bit"), missing),
            new(Strings.AudioInspectionBitrate, missing, Value(m.Ogg.AverageKbps, " kbps"))
        };
        materialPaths.Text = "WAV · " + pair.WavPath + Environment.NewLine + "OGG · " + pair.OggPath;
        materialDetails.Text = string.Join(Environment.NewLine,
            Format(Strings.AudioInspectionLengthStats, Value(m.FrameDifference),
                m.ExcessSilent switch { true => Strings.DialogButtonYes, false => Strings.DialogButtonNo, null => missing }),
            Format(Strings.AudioInspectionLevelStats, Value(c?.Correlation), Value(c?.VolumeDb, " dB"), Value(c?.LowVolumeDb, " dB")),
            Format(Strings.AudioInspectionErrorStats, Value(c?.LowErrorRatio1k), Value(c?.LowErrorRatio4k), Value(c?.SegmentMinDb, " dB")));

        string Value(double? number, string unit = "") => number is double value
            ? value.ToString("#,0.###", CultureInfo.CurrentCulture) + unit : missing;
    }

    private async Task ReadMaterialAsync(PairRow row, CancellationToken token)
    {
        if (ordinaryPlaying()) { throw new DuplicateAudioPreviewException(DuplicateAudioPreviewFailure.Busy); }
        int quality = captureSettings().Player.SampleRateConversionQuality;
        DuplicateAudioPreviewPair result = await Task.Run(() => maker.ReadPair(row.Pair, quality, token), token);
        token.ThrowIfCancellationRequested();
        materials.ShowPair(result);
        UpdateMaterialSummary();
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
        UpdateSongSummary();
        changedSources.Visibility = Visibility.Collapsed;
        sourceText.Text = string.Empty;
    }

    private bool preparingChart;

    private void PrepareChart(bool sideB)
    {
        if (activeGroup is not { CanPreview: true } group || charts.SelectedItem is not ChartRow chart) { return; }
        if (!CaptureListeningPosition(materials)) { return; }
        (PlayerSettingsSnapshot Player, bool Smart, bool KeepProtected) settings = captureSettings();
        SetEmptySong();
        UpdateSongSummary();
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
            UpdateSongSummary();
            if (result.A is { Audio: not null, UsedPaths: { } left } && result.B is { Audio: not null, UsedPaths: { } right })
            {
                IEnumerable<string> changes = left.OrderBy(item => item.Key)
                    .Where(item => right.TryGetValue(item.Key, out string? other) && !PathEquals(item.Value, other))
                    .Select(item => "A · " + item.Value + Environment.NewLine + "B · " + right[item.Key])
                    .Distinct(StringComparer.OrdinalIgnoreCase);
                sourceText.Text = string.Join(Environment.NewLine, changes);
                changedSources.Visibility = sourceText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
        }, RequestKind.PrepareChart, sideB);
    }

    private void StartListening(DuplicateAudioDeck deck, bool sideB)
    {
        if (current != null) { return; }
        if (deck == song && NeedsChartPreparation)
        {
            PrepareChart(sideB);
            return;
        }
        if (deck == materials && materialToLoad != null)
        {
            if (ordinaryPlaying()) { deck.SetActionError(BusyMessage); return; }
            CaptureSongPositionBeforeSwitch();
            Queue(materials, playAfterPreparation: sideB);
            return;
        }
        if (deck.Pair is not { } pair || pair.GetSide(sideB).Audio is not { FrameCount: > 0 } pcm) { return; }
        double start = deck.Position;
        if (listening == deck && !HandleClock(deck, () => start = ReadListeningClock(switchingSide: listeningB != sideB).Position)) { return; }
        // 時計の更新間隔中に短い側の末尾を過ぎた場合も、現在の音を維持します。
        if (start >= DuplicateAudioWaveforms.Seconds(pcm))
        {
            if (listening == deck) { deck.SetPosition(start); }
            return;
        }
        if (ordinaryPlaying())
        {
            deck.SetActionError(BusyMessage);
            return;
        }
        if (listening == deck) { deck.SetPosition(start); }
        else if (deck == song && !CaptureListeningPosition(materials)) { return; }
        else if (deck == materials) { CaptureSongPositionBeforeSwitch(); }
        float gain = deck.GetGain(sideB);
        (FloatPcmFile File, float Gain)? gainWithoutCompanion =
            deck == song && listening == deck && listeningB != sideB && pair.GetSide(!sideB).Audio?.File is { } companion
                ? (companion, pair.Waves.OutputGain) : null;
        PlayerSettingsSnapshot settings = captureSettings().Player;
        Queue(deck, token => PlayOutputAsync(deck, sideB, pcm, settings, start, gain, token, gainWithoutCompanion), RequestKind.Play);
    }

    /// <summary>ドラッグで一時停止した同じ試聴を、離した位置から再開します。範囲外や失敗後は再開しません。</summary>
    private void ResumeAfterSeek(SeekPause pause)
    {
        DuplicateAudioDeck deck = pause.Deck;
        if (closed || current != null || listening != null || !ReferenceEquals(deck.Pair, pause.Pair) || deck.ActionError.Length != 0) { return; }
        StartListening(deck, pause.SideB);
        Refresh();
    }

    private void CaptureSongPositionBeforeSwitch()
    {
        if (listening != song) { return; }
        HandleClock(song, () => song.SetPosition(ReadListeningClock().Position), replacingOutput: true);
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
        deck.SideB = sideB;
        clock.Start();
    }

    private void Tick(object? sender, EventArgs args)
    {
        if (listening is not { } deck || current != null) { return; }
        HandleClock(deck, () =>
        {
            (double position, bool ended) = ReadListeningClock();
            deck.SetPosition(position);
            if (ended) { Queue(deck); }
        });
    }

    private (double Position, bool Ended) ReadListeningClock(bool switchingSide = false)
    {
        (double Position, bool Ended) reading = output.ReadClock(switchingSide);
        return reading.Ended ? (0, true) : reading;
    }

    private bool CaptureListeningPosition(DuplicateAudioDeck deck)
        => listening != deck || HandleClock(deck, () => deck.SetPosition(ReadListeningClock().Position));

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
                    if (failure is not TemporaryPcmReadException) { deck.SetActionError(FailureMessage(failure, preparing: false)); }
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
        UpdateSongSummary();
    }

    private bool NeedsChartPreparation => activeGroup?.CanPreview == true && charts.SelectedItem != null
        && song.Pair?.A.Audio is not { FrameCount: > 0 } && song.Pair?.B.Audio is not { FrameCount: > 0 };

    private enum RequestKind { Stop, PrepareChart, Play }

    private void Queue(DuplicateAudioDeck deck, Func<CancellationToken, Task>? action = null, RequestKind kind = RequestKind.Stop,
        bool? playAfterPreparation = null)
    {
        if (closed) { return; }
        current?.Cancel();
        seekPause = null;
        var request = new CancellationTokenSource();
        current = request;
        preparingChart = kind == RequestKind.PrepareChart;
        pendingListening = kind == RequestKind.Play ? deck : null;
        clock.Stop();
        Refresh();
        work = RunAsync(work, request, action, deck, kind, playAfterPreparation);
    }

    private async Task RunAsync(Task prior, CancellationTokenSource request, Func<CancellationToken, Task>? action,
        DuplicateAudioDeck deck, RequestKind kind, bool? playAfterPreparation)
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
            deck.ClearActionError();
            if (action != null)
            {
                bool preparing = kind == RequestKind.PrepareChart;
                bool succeeded = await TryStageAsync(deck, () => action(token), preparing);
                if (preparing && succeeded)
                {
                    preparingChart = false;
                    pendingListening = song;
                    await PlayPreparedAsync(song);
                }
            }
            if (token.IsCancellationRequested || listening != null || output.HoldsAudio || materialToLoad is not { } row) { return; }

            // この受付の実終端までに残った最新素材を一度だけ読む。閉鎖・選び直しは同じ取消で失効する。
            materialToLoad = null;
            preparingChart = false;
            pendingListening = null;
            Refresh();
            if (await TryStageAsync(materials, () => ReadMaterialAsync(row, token), preparing: true) && deck == materials)
            {
                await PlayPreparedAsync(materials);
            }
        }
        finally
        {
            if (ReferenceEquals(current, request))
            {
                current = null;
                preparingChart = false;
                pendingListening = null;
                if (seekPause is { ResumeAtEnd: true } pause && ReferenceEquals(pause.Request, request))
                {
                    seekPause = null;
                    ResumeAfterSeek(pause);
                }
                if (!closed) { Refresh(); }
            }
            request.Dispose();
        }

        async Task PlayPreparedAsync(DuplicateAudioDeck owner)
        {
            // 片側欠落で画面の選択が補正されても、再生するのは操作時に指定された側だけ。
            if (playAfterPreparation is not bool sideB || owner.Pair?.GetSide(sideB).Audio is not { FrameCount: > 0 } pcm) { return; }
            if (ordinaryPlaying()) { owner.SetActionError(BusyMessage); return; }
            Refresh();
            await TryStageAsync(owner, () => PlayOutputAsync(owner, sideB, pcm, captureSettings().Player,
                owner.Position, owner.GetGain(sideB), token));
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
                        owner.SetActionError(FailureMessage(failure, preparing));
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
        chartWork.Visibility = preparingChart ? Visibility.Visible : Visibility.Collapsed;
        materials.Refresh(listening == materials, busy, canPrepareForPlayback: materialToLoad != null);
        song.Refresh(listening == song, busy, NeedsChartPreparation, preparingChart);
    }

    private void WindowKeyDown(object sender, KeyEventArgs args)
    {
        if (args.Key == Key.Escape)
        {
            args.Handled = true;
            Close();
        }
    }

    /// <summary>内容に合わせた初期の高さを、ウィンドウを開くモニターの作業領域までに抑えます。</summary>
    protected override void OnSourceInitialized(EventArgs args)
    {
        base.OnSourceInitialized(args);
        nint handle = new WindowInteropHelper(Owner ?? this).Handle;
        if (handle == 0) { handle = new WindowInteropHelper(this).Handle; }
        MaxHeight = MonitorGeometry.WorkArea(handle).Height / MonitorGeometry.DpiScale(handle);
    }

    /// <summary>初期の高さを内容から決めた後は、利用者が変えた高さを内容の増減で変えないよう固定します。</summary>
    protected override void OnContentRendered(EventArgs args)
    {
        base.OnContentRendered(args);
        SizeToContent = SizeToContent.Manual;
        ClearValue(MaxHeightProperty);
    }

    /// <inheritdoc />
    protected override void OnClosed(EventArgs args)
    {
        closed = true;
        ResourceService.Current.PropertyChanged -= ResourcesChanged;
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
            lines.Add(Format(Strings.AudioInspectionDelta, Db(residual.Rms)));
            if (!residual.SameLength)
            {
                string tail = Format(Strings.AudioInspectionTail, Math.Abs(DuplicateAudioWaveforms.Seconds(pair.A.Audio)
                    - DuplicateAudioWaveforms.Seconds(pair.B.Audio)), Db(residual.TailPeak));
                lines.Add(residual.TailPeak > 0 ? tail + " (" + DuplicateAudioDeck.Clock(residual.TailAtSeconds) + ")" : tail);
            }
        }
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>失敗の種類と対象パスだけを捕捉し、表示言語の変更後も現在の言語で文言を作る関数を返します。</summary>
    private static Func<string> FailureMessage(Exception failure, bool preparing)
    {
        if (failure is DuplicateAudioPreviewException known)
        {
            DuplicateAudioPreviewFailure reason = known.Reason;
            string? detail = known.Detail;
            return () => DescribeFailure(reason, detail);
        }
        return preparing ? () => Strings.AudioInspectionPrepareFailed : () => Strings.AudioInspectionPlaybackFailed;
    }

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

    /// <summary>検査結果の一行です。表示言語の変更では行を差し替えず、文言の列だけ変更を通知します。</summary>
    internal sealed class PairRow(DuplicateAudioInspectionTarget target, DuplicateMergeAudioPairDiagnostic pair, int groupIndex)
        : INotifyPropertyChanged
    {
        private static readonly PropertyChangedEventArgs ResultChanged = new(nameof(Result));
        private static readonly PropertyChangedEventArgs ReasonChanged = new(nameof(Reason));
        private static readonly PropertyChangedEventArgs HintChanged = new(nameof(Hint));

        /// <inheritdoc />
        public event PropertyChangedEventHandler? PropertyChanged;

        public DuplicateAudioInspectionTarget Target { get; } = target;
        public DuplicateMergeAudioPairDiagnostic Pair { get; } = pair;
        public int GroupIndex { get; } = groupIndex;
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

        /// <summary>表示言語の変更後に、現在の言語で作る文言の列を表示し直させます。</summary>
        internal void NotifyLanguageChanged()
        {
            PropertyChanged?.Invoke(this, ResultChanged);
            PropertyChanged?.Invoke(this, ReasonChanged);
            PropertyChanged?.Invoke(this, HintChanged);
        }
    }
}
