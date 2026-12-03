using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using BeMusicSeeker.Models;

namespace BeMusicSeeker.ViewModels;

internal sealed partial class PlaylistCollectionWorkflow
{
    private readonly object progressSync = new();
    private readonly Dictionary<string, PlaylistCollectionActivity> activities = new(StringComparer.Ordinal);
    private long activitySequence;
    private long revision;
    private long publishedAt;
    private int completed;
    private bool isFinalizing;

    // 通知先は任意の処理を行えるため、状態の書き換えと配送を別の境界にします。
    private void PublishProgress(Action update, bool throttle = false)
    {
        if (reportProgress == null) { return; }
        PlaylistCollectionProgress progress;
        lock (progressSync)
        {
            update();
            long now = Stopwatch.GetTimestamp();
            if (throttle && Stopwatch.GetElapsedTime(publishedAt, now) < TimeSpan.FromMilliseconds(250)) { return; }
            publishedAt = now;
            progress = new PlaylistCollectionProgress(++revision, completed, activities.Values.ToArray(), isFinalizing);
        }
        reportProgress(progress);
    }

    private void SetOutcome(Target target, Outcome outcome)
    {
        if (target.Outcome == outcome) { return; }
        bool wasCompleted = IsCompleted(target.Outcome);
        target.Outcome = outcome;
        bool isCompleted = IsCompleted(outcome);
        if (wasCompleted != isCompleted) { PublishProgress(() => completed += isCompleted ? 1 : -1, throttle: true); }
    }

    private static bool IsCompleted(Outcome outcome) => outcome is not (Outcome.Unfinished or Outcome.Pending);

    private Activity BeginActivity(PlaylistCollectionStage stage, string source, string displayName, long? total = null, bool finalizing = false)
    {
        if (selected == null || reportProgress == null) { return null; }
        string key = Interlocked.Increment(ref activitySequence).ToString(CultureInfo.InvariantCulture);
        var activity = new Activity(this, new PlaylistCollectionActivity(key, stage, source, displayName, 0, total));
        PublishProgress(() =>
        {
            isFinalizing |= finalizing;
            activities.Add(key, activity.Value);
        });
        return activity;
    }

    private sealed class Activity(PlaylistCollectionWorkflow owner, PlaylistCollectionActivity value) : IDisposable
    {
        private long lastPublishedAt = Stopwatch.GetTimestamp();

        internal PlaylistCollectionActivity Value { get; private set; } = value;

        internal void Change(PlaylistCollectionStage stage, string displayName, long bytes = 0, long? total = null)
        {
            Value = Value with { Stage = stage, DisplayName = displayName, ReceivedBytes = bytes, TotalBytes = total };
            owner.PublishProgress(() => owner.activities[Value.Key] = Value);
        }

        internal void ReportBytes(long bytes, long? total)
        {
            long now = Stopwatch.GetTimestamp();
            if (Stopwatch.GetElapsedTime(lastPublishedAt, now) < TimeSpan.FromMilliseconds(250)) { return; }
            lastPublishedAt = now;
            Change(Value.Stage, Value.DisplayName, bytes, total);
        }

        public void Dispose() => owner.PublishProgress(() => owner.activities.Remove(Value.Key));
    }
}
