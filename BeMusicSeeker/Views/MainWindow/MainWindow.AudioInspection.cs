#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using BeMusicSeeker.Models;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views.Dialogs;
using Strings = BeMusicSeeker.Properties.Resources;


namespace BeMusicSeeker.Views;

public partial class MainWindow
{
    /// <summary>詳細窓の表示と寿命を管理する窓口です。</summary>
    internal DuplicateAudioInspectionWindowManager AudioInspectionWindows => audioInspectionWindows;

    private async void duplicateCandidateContextMenuShowDetailsClick(object sender, RoutedEventArgs e)
    {
        if (ShouldBlockStartupUiInteraction("duplicate_candidate_show_details") || DuplicateCandidateList is not { } list) { return; }
        try { await OpenAudioInspectionAsync(list.CaptureInspectionDetails(GetDuplicateCandidateMenuRows(sender))); }
        catch (Exception failure) { await NotifyMainWindowOperationFailureAsync(failure, "duplicateCandidateContextMenuShowDetailsClick"); }
    }

    private async void audioDuplicateCandidateContextMenuShowDetailsClick(object sender, RoutedEventArgs e)
    {
        if (ShouldBlockStartupUiInteraction("audio_duplicate_candidate_show_details") || AudioDuplicateCandidates is not { } list) { return; }
        try { await OpenAudioInspectionAsync(list.CaptureInspectionDetails(GetAudioDuplicateCandidateMenuRows(sender))); }
        catch (Exception failure) { await NotifyMainWindowOperationFailureAsync(failure, "audioDuplicateCandidateContextMenuShowDetailsClick"); }
    }

    private async Task OpenAudioInspectionAsync(IReadOnlyList<DuplicateAudioInspectionTarget> targets)
    {
        if (DataContext is not MainWindowViewModel viewModel || targets.Count == 0) { return; }
        if (!targets.Any(target => target.Diagnostics.Count != 0))
        {
            UiDialogResult notification = await dialogService.ShowMessageAsync(
                UiMessageRequest.CreateWarning(string.Format(Strings.AudioInspectionNoDiagnostics, targets.Count), Strings.Warning));
            UiDialogRoute.ThrowIfNotShown(notification, "Inspection details notification");
            return;
        }
        await audioInspectionWindows.OpenAsync(viewModel, targets);
    }
}
