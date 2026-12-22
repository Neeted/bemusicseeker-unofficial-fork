#nullable enable
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using BeMusicSeeker.Models;
using BeMusicSeeker.ViewModels;
using Ribbit.Logging;

namespace BeMusicSeeker.Views;

/// <summary>一つのメイン画面の非モーダル詳細窓と、先に閉じた窓の音声回収を所有します。</summary>
internal sealed class DuplicateAudioInspectionWindowManager(Window owner)
{
    private readonly DuplicateAudioTemporaryStorage storage = new();
    private readonly List<Task> temporaryRetries = [];
    private Task<Exception?> closingWork = Task.FromResult<Exception?>(null);
    private DuplicateAudioInspectionWindow? closedWindow;
    private bool shuttingDown;
    private int latestRequest;

    /// <summary>現在表示している詳細窓。音声の後片付け中は窓を再利用しません。</summary>
    internal DuplicateAudioInspectionWindow? ActiveWindow { get; private set; }

    /// <summary>表示ホストが窓の表示条件を設定する場合の接続先。Showと後片付けはこの管理主体が所有します。</summary>
    internal Action<Window>? PrepareWindowForShow { get; set; }

    /// <summary>既存の窓へ選択対象を渡すか、閉じた窓の回収後に一つだけ表示します。</summary>
    internal Task OpenAsync(MainWindowViewModel viewModel, IReadOnlyList<DuplicateAudioInspectionTarget> targets)
        => OpenAsync(targets, budget => new DuplicateAudioInspectionWindow(viewModel.CreateAudioInspectionPreview(budget),
            viewModel.CaptureAudioInspectionSettings, () => viewModel.PlaybackPanel.HasNowPlayingChart));

    /// <summary>前の窓の音声と未回収の一時領域の確認後に、ホスト用の詳細窓を表示します。</summary>
    internal async Task OpenAsync(IReadOnlyList<DuplicateAudioInspectionTarget> targets,
        Func<DuplicateAudioTemporaryStorage, DuplicateAudioInspectionWindow> createWindow)
    {
        if (shuttingDown) { return; }
        int request = ++latestRequest;
        await closingWork;
        if (shuttingDown || request != latestRequest) { return; }
        if (closedWindow is { } failed)
        {
            Exception? failure = await (closingWork = FinishCloseAsync(failed, failed.RetryOutputReleaseAsync()));
            if (shuttingDown || request != latestRequest) { return; }
            if (failure != null) { throw new InvalidOperationException("The previous inspection audio session is still owned.", failure); }
        }
        var retry = Task.Run(storage.RetryPending);
        temporaryRetries.Add(retry);
        try { await retry; }
        finally { temporaryRetries.Remove(retry); }
        if (shuttingDown || request != latestRequest) { return; }
        if (ActiveWindow is { } open)
        {
            open.ShowTargets(targets);
            if (owner.IsActive) { open.Activate(); }
            return;
        }

        DuplicateAudioInspectionWindow window = createWindow(storage);
        window.Owner = owner;
        // 非アクティブな所有者からの開始では別のアプリのフォーカスを奪わない。
        window.ShowActivated = owner.IsActive;
        ActiveWindow = window;
        window.Closed += WindowClosed;
        try
        {
            PrepareWindowForShow?.Invoke(window);
            if (!ReferenceEquals(ActiveWindow, window)) { return; }
            window.Show();
            if (ReferenceEquals(ActiveWindow, window)) { window.ShowTargets(targets); }
        }
        catch
        {
            window.Close();
            throw;
        }
    }

    /// <summary>新規要求を閉じ、進行中の作業に取消を伝えます。UIを同期的に待たせません。</summary>
    internal void BeginShutdown()
    {
        shuttingDown = true;
        ActiveWindow?.Close();
    }

    /// <summary>新規表示を受付けず、閉鎖の音声処理と、再表示で開始済みの一時領域の回収だけの終端を待ちます。</summary>
    internal async Task CompleteShutdownAsync()
    {
        BeginShutdown();
        try { await Task.WhenAll(closingWork, Task.WhenAll(temporaryRetries)); }
        catch (Exception failure) { NLogWrapper.FileLogger?.Error(failure, "Duplicate audio inspection cleanup"); }
    }

    private void WindowClosed(object? sender, EventArgs args)
    {
        if (sender is DuplicateAudioInspectionWindow window)
        {
            window.Closed -= WindowClosed;
            ++latestRequest; // 閉じる前に受け付けた再表示は、回収待ちから戻っても窓を作り直さない。
            ActiveWindow = null;
            closedWindow = window;
            closingWork = FinishCloseAsync(window, window.WorkCompletion);
        }
    }

    private async Task<Exception?> FinishCloseAsync(DuplicateAudioInspectionWindow window, Task work)
    {
        try
        {
            await work;
            if (ReferenceEquals(closedWindow, window)) { closedWindow = null; }
            return null;
        }
        catch (Exception failure)
        {
            // 解放に失敗した窓を手放さず、再度開くときに回収を再試行します。アプリ終了時は全体のnative終了に引き継ぎます。
            NLogWrapper.FileLogger?.Error(failure, "Duplicate audio inspection cleanup");
            return failure;
        }
    }
}
