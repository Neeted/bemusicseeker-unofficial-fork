using System.Collections.Concurrent;
using System.ComponentModel;
using BeMusicSeeker.Models;

namespace BeMusicSeeker.TestSupport.Components;

/// <summary>製品の再生開始境界（ReadyとCompletion）を代替し、受け付けた命令を記録します。</summary>
internal sealed class FakeBmsPlayer : IBMSPlayer
{
    public event PropertyChangedEventHandler? PropertyChanged;

    private TimeSpan duration;

    public TimeSpan Duration
    {
        get
        {
            if (ThrowOnTelemetryRead)
            {
                throw new InvalidOperationException("telemetry read failure");
            }
            return duration;
        }
        set => duration = value;
    }

    public bool ThrowOnTelemetryRead { get; set; }

    public TimeSpan CurrentTime { get; set; }

    public TimeSpan StopTime { get; set; }

    public TimeSpan BmsDuration { get; set; }

    public TimeSpan MusicDuration { get; set; }

    public int CurrentVoices { get; set; }

    public int MaxVoices { get; set; }

    public int NoteDensity { get; set; }

    public int NoteDensityMax { get; set; }

    public int Bpm { get; set; }

    public int MinBpm { get; set; }

    public int MaxBpm { get; set; }

    public double Total { get; set; }

    public int Combo { get; set; }

    public int Notes { get; set; }

    public int Measure { get; set; }

    public int LastMeasure { get; set; }

    public int CloseProcessCount { get; private set; }

    /// <summary>指定すると、開始の呼出しが命令を記録した後に同期で失敗します。</summary>
    public Exception? PlayStartException { get; set; }

    internal Task Ready { get; set; } = Task.CompletedTask;

    internal Task Completion { get; set; } = Task.CompletedTask;

    internal bool LastAllowPreload { get; private set; }

    internal ConcurrentQueue<NextSongPreloadInput> Preloads { get; } = new();

    internal ConcurrentQueue<string> Starts { get; } = new();

    internal Func<Task>? CloseCompletion { get; set; }

    internal Func<string, PlaybackStartOperation>? BeginOperation { get; set; }

    internal TaskCompletionSource<string> StartObserved { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal string? NextSongPath { get; private set; }

    /// <summary>直近の開始が受け取った、演奏中の故障の通知先です。</summary>
    internal Action<Exception>? PlaybackFailureHandler { get; private set; }

    public Action? BeforePlayStart { get; set; }

    public Action? BeforeClose { get; set; }

    public Action<object, EventArgs>? ExitHandler { get; private set; }

    public ConcurrentQueue<string> Commands { get; } = new();

    private readonly ConcurrentDictionary<string, int> commandCounts = new(
        StringComparer.Ordinal);
    private readonly ConcurrentDictionary<
        (string Command, int Occurrence),
        TaskCompletionSource<object?>> commandSignals = new();

    internal Task WaitForCommandAsync(string command)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        int expectedOccurrence = commandCounts.TryGetValue(command, out int currentOccurrence)
            ? currentOccurrence + 1
            : 1;
        (string command, int expectedOccurrence) key = (command, expectedOccurrence);
        if (commandCounts.TryGetValue(command, out currentOccurrence)
            && currentOccurrence >= expectedOccurrence)
        {
            return Task.CompletedTask;
        }

        TaskCompletionSource<object?> signal = commandSignals.GetOrAdd(
            key,
            static _ => new TaskCompletionSource<object?>(
                TaskCreationOptions.RunContinuationsAsynchronously));
        if (commandCounts.TryGetValue(command, out currentOccurrence)
            && currentOccurrence >= expectedOccurrence)
        {
            signal.TrySetResult(null);
        }
        return signal.Task;
    }

    public void Raise(string propertyName)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    public PlaybackStartOperation BeginStart(string path, Action<object, EventArgs>? onExit, bool allowPreload,
        Action<Exception>? onPlaybackFailure = null, Func<PlaybackPanelAudioSnapshot>? capturePanelAudio = null)
    {
        RecordCommand("PlayStart:" + path);
        ExitHandler = onExit;
        PlaybackFailureHandler = onPlaybackFailure;
        BeforePlayStart?.Invoke();
        if (PlayStartException != null)
        {
            throw PlayStartException;
        }
        NextSongPath = null;
        LastAllowPreload = allowPreload;
        Starts.Enqueue(path);
        StartObserved.TrySetResult(path);
        return BeginOperation?.Invoke(path) ?? new PlaybackStartOperation(Ready, Completion);
    }

    public Task PrepareNextAsync(NextSongPreloadInput input, Action<Exception> onFailure)
    {
        NextSongPath = input.Path;
        Preloads.Enqueue(input);
        return Task.CompletedTask;
    }

    public Task CloseAsync()
    {
        NextSongPath = null;
        CloseProcessCount++;
        RecordCommand("Close");
        BeforeClose?.Invoke();
        return CloseCompletion?.Invoke() ?? Task.CompletedTask;
    }

    public void RestartPlayingBMSfile() => RecordCommand("Restart");

    /// <summary>指定すると、一時停止の切替が命令を記録した後にこの例外で失敗します。</summary>
    public Exception? PauseToggleException { get; set; }

    public void PausePlayingBMSfileToggle()
    {
        RecordCommand("Pause");
        if (PauseToggleException != null)
        {
            throw PauseToggleException;
        }
    }

    public void FastForwardPlayingBMSfileStart() => RecordCommand("FastForwardStart");

    public void FastForwardPlayingBMSfileEnd() => RecordCommand("FastForwardEnd");

    public void FastBackwardPlayingBMSfileStart() => RecordCommand("FastBackwardStart");

    public void FastBackwardPlayingBMSfileEnd() => RecordCommand("FastBackwardEnd");

    internal int LastVolume { get; private set; }
    public void VolumeChanged(int volume) { LastVolume = volume; RecordCommand("VolumeChanged"); }

    private void RecordCommand(string command)
    {
        Commands.Enqueue(command);
        int occurrence = commandCounts.AddOrUpdate(command, 1, static (_, count) => count + 1);
        if (commandSignals.TryGetValue((command, occurrence), out TaskCompletionSource<object?>? signal))
        {
            signal!.TrySetResult(null);
        }
    }
}
