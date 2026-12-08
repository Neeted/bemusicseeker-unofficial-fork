using System;
using System.Threading.Tasks;
using System.Windows;
using BeMusicSeeker.Properties;
using BeMusicSeeker.ViewModels;

namespace BeMusicSeeker.Views.Dialogs;

/// <summary>
/// Adapts the application dialog route to playback-specific interactions.
/// </summary>
internal sealed class WpfPlaybackDialogService : IPlaybackDialogService
{
    private readonly IUiDialogService dialogs;

    internal WpfPlaybackDialogService(IUiDialogService dialogs)
    {
        this.dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
    }

    /// <inheritdoc />
    public async Task NotifyTemporaryPlaybackRequiresInternalPlayerAsync()
    {
        UiDialogResult result = await dialogs.ShowMessageAsync(UiMessageRequest.CreateWarning(
            Resources.Playback_external_requires_internal, Resources.Warning)).ConfigureAwait(false);
        UiDialogRoute.ThrowIfNotShown(result, "Temporary playback requires internal player");
    }

    /// <inheritdoc />
    public async Task NotifyTemporaryFilesRemainAsync(string directory)
    {
        UiDialogResult result = await dialogs.ShowMessageAsync(new UiMessageRequest(
            string.Format(Resources.Msg_warn_preview_temporary_files_remain, directory),
            Resources.Warning, MessageBoxButton.OK, MessageBoxImage.Exclamation, MessageBoxResult.OK))
            .ConfigureAwait(false);
        if (result.Status is UiDialogStatus.Accepted or UiDialogStatus.CancelledByUser or UiDialogStatus.ClosedByUser)
        {
            return;
        }
        throw result.Exception ?? new InvalidOperationException("Temporary playback cleanup notification was not shown: " + result.Status);
    }

    /// <inheritdoc />
    public async Task NotifyLibraryOperationBusyAsync()
    {
        UiDialogResult result = await dialogs.ShowMessageAsync(UiMessageRequest.CreateWarning(
            Resources.Warn_LibraryOperationBusy, Resources.Warning)).ConfigureAwait(false);
        if (result.Status is UiDialogStatus.Accepted or UiDialogStatus.CancelledByUser or UiDialogStatus.ClosedByUser)
        {
            return;
        }
        throw result.Exception ?? new InvalidOperationException("Playback library operation busy notification was not shown: " + result.Status);
    }

    public void NotifyPlaybackFailure(Exception exception)
    {
        if (exception == null)
        {
            throw new ArgumentNullException(nameof(exception));
        }

        UiDialogResult result = dialogs
            .ShowMessageAsync(new UiMessageRequest(
                Resources.Msg_failed_play,
                Resources.Error,
                MessageBoxButton.OK,
                MessageBoxImage.Hand,
                MessageBoxResult.OK))
            .GetAwaiter()
            .GetResult();
        if (result.Status is UiDialogStatus.Accepted or UiDialogStatus.CancelledByUser or UiDialogStatus.ClosedByUser)
        {
            return;
        }
        throw result.Exception ?? new InvalidOperationException("Playback failure notification was not shown: " + result.Status);
    }

    /// <inheritdoc />
    public void NotifySettingsSaveFailure(Exception exception)
    {
        UiDialogResult result = dialogs.ShowMessageAsync(new UiMessageRequest(
            SettingsFailureMessage.Format(exception), Resources.Error, MessageBoxButton.OK,
            MessageBoxImage.Hand, MessageBoxResult.OK)).GetAwaiter().GetResult();
        if (result.Status is UiDialogStatus.Accepted or UiDialogStatus.CancelledByUser or UiDialogStatus.ClosedByUser) { return; }
        throw result.Exception ?? new InvalidOperationException("Playback settings save failure notification was not shown: " + result.Status);
    }
}
