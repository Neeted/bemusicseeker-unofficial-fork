using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using BeMusicSeeker.Properties;
using Livet;
using Ribbit.BMS;

namespace BeMusicSeeker.ViewModels;

public partial class SettingsDialogViewModel
{
    private ObservableCollection<AudioCandidateRow> audioCandidateRows;

    /// <summary>音源の実ファイルを試す順に並べた候補です。</summary>
    public IEnumerable<AudioCandidateRow> AudioCandidates => audioCandidateRows ??= new(
        AudioCandidateOrder.Parse(ApplicationSettings.AudioCandidateOrder).Kinds.Select(kind => new AudioCandidateRow(this, kind)));

    /// <summary>既定と異なる順序を使っており、既定へ戻せるかを返します。</summary>
    public bool CanResetAudioCandidateOrder
        => !AudioCandidateOrder.Parse(ApplicationSettings.AudioCandidateOrder).Equals(AudioCandidateOrder.Default);

    /// <summary>候補を上下に一つ移し、順序を即時に適用して遅延保存します。</summary>
    internal void MoveAudioCandidate(AudioCandidateRow row, bool up)
    {
        int index = audioCandidateRows?.IndexOf(row) ?? -1;
        int destination = index + (up ? -1 : 1);
        if (index < 0 || destination < 0 || destination >= audioCandidateRows.Count)
        {
            return;
        }

        AudioCandidateKind[] order = [.. audioCandidateRows.Select(item => item.Kind)];
        (order[index], order[destination]) = (order[destination], order[index]);
        ApplyAudioCandidateOrder(order);
    }

    /// <summary>候補を既定の順序に戻し、即時に適用して遅延保存します。</summary>
    internal void ResetAudioCandidateOrder() => ApplyAudioCandidateOrder(AudioCandidateOrder.Default.Kinds);

    private void ApplyAudioCandidateOrder(IReadOnlyList<AudioCandidateKind> order)
    {
        ApplySetting((nameof(Settings.AudioCandidateOrder), string.Join(',', order)));
        if (audioCandidateRows != null)
        {
            // 行を作り直さずに移し、一覧の選択を保ちます。
            for (int index = 0; index < order.Count; index++)
            {
                int current = audioCandidateRows.IndexOf(audioCandidateRows.Single(row => row.Kind == order[index]));
                if (current != index) { audioCandidateRows.Move(current, index); }
            }
            foreach (AudioCandidateRow row in audioCandidateRows) { row.RaiseMoveAvailabilityChanged(); }
        }
        RaisePropertyChanged(nameof(CanResetAudioCandidateOrder));
    }

    /// <summary>設定画面を開き直したとき、照合順の確定値を表示します。</summary>
    private void ClearAudioCandidateRows()
    {
        if (audioCandidateRows == null) { return; }
        audioCandidateRows = null;
        RaisePropertyChanged(nameof(AudioCandidates));
        RaisePropertyChanged(nameof(CanResetAudioCandidateOrder));
    }

    /// <summary>表示言語の変更で、候補の名前を更新します。</summary>
    private void RaiseAudioCandidateNamesChanged()
    {
        foreach (AudioCandidateRow row in audioCandidateRows ?? []) { row.RaiseDisplayNameChanged(); }
    }

    /// <summary>照合順の候補一つの名前と、上下操作の可否を表示します。</summary>
    public sealed class AudioCandidateRow : ViewModel
    {
        private readonly SettingsDialogViewModel owner;

        internal AudioCandidateRow(SettingsDialogViewModel owner, AudioCandidateKind kind)
        {
            this.owner = owner;
            Kind = kind;
        }

        /// <summary>行が表す候補の種類です。</summary>
        internal AudioCandidateKind Kind { get; }

        /// <summary>表示言語に対応する候補の名前です。拡張子は言語によらず同じ表記です。</summary>
        public string DisplayName => Kind == AudioCandidateKind.Written
            ? BeMusicSeeker.Properties.Resources.AudioCandidateOrder_written
            : "." + Kind.ToString().ToLowerInvariant();

        /// <summary>行を一つ上に移動できるかを返します。</summary>
        public bool CanMoveUp => owner.audioCandidateRows?.IndexOf(this) > 0;

        /// <summary>行を一つ下に移動できるかを返します。</summary>
        public bool CanMoveDown => owner.audioCandidateRows is { } rows && rows.IndexOf(this) is int index
            && index >= 0 && index < rows.Count - 1;

        /// <summary>移動後の上下ボタンの操作可否を通知します。</summary>
        internal void RaiseMoveAvailabilityChanged()
        {
            RaisePropertyChanged(nameof(CanMoveUp));
            RaisePropertyChanged(nameof(CanMoveDown));
        }

        /// <summary>表示言語変更時に候補の名前を更新します。</summary>
        internal void RaiseDisplayNameChanged() => RaisePropertyChanged(nameof(DisplayName));
    }
}
