using System.ComponentModel;
using System.Threading;
using BeMusicSeeker.Models;

namespace BeMusicSeeker.ViewModels;

public sealed partial class PlaybackPanelViewModel
{
    /// <summary>
    /// 内蔵再生の一続きで、パネルを自動で開閉するかを判断するための記録です。<see cref="sessionGate"/> で保護します。
    /// 一続きの開始時の設定を保持し、途中の設定変更は次の一続きから適用します。
    /// </summary>
    private sealed class AutoPanelSequence(bool enabled)
    {
        /// <summary>一続きの開始時に「自動でパネルを開閉する」がオンだったかどうかです。</summary>
        internal bool Enabled { get; } = enabled;

        /// <summary>シークバーを表示する条件を初めて満たし、開く判断を済ませたかどうかです。曲の切替では繰り返しません。</summary>
        internal bool Triggered { get; set; }

        /// <summary>この一続きで、閉じていたパネルを自動で開いたかどうかです。</summary>
        internal bool OpenedByAuto { get; set; }

        /// <summary>利用者の開閉、または外部プレイヤーの面の要求が開閉に関わり、以後は自動で閉じないかどうかです。</summary>
        internal bool UserControlled { get; private set; }

        internal void MarkUserControlled() => UserControlled = true;
    }

    private AutoPanelSequence autoPanelSequence;

    private void OnAutoPanelPropertyChanged(object sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ShowSeekBar)) { TryAutoOpenPanel(); }
    }

    /// <summary>
    /// 内蔵プレイヤーの現在曲があるかどうかから、一続きの開始と終端を判断します。
    /// 曲の切替や再始動では現在曲が途切れないため同じ一続きとして扱い、停止・失敗・内蔵以外の方式への切替で終端にします。
    /// </summary>
    private void SyncAutoPanelSequence()
    {
        lock (sessionGate)
        {
            bool active = !shutdownStarted && NowPlayingChart != null && ControlsPlayerKind == PlaybackPlayerKind.Internal;
            if (active)
            {
                if (autoPanelSequence != null) { return; }
                autoPanelSequence = new AutoPanelSequence(playbackSettings.AutoTogglePlayerPanel);
                TryAutoOpenPanel();
            }
            else if (autoPanelSequence is { } finished)
            {
                autoPanelSequence = null;
                if (ShouldCloseAutoOpenedPanel(finished)) { ApplyPanelState(PlayerPanelState | PlayerPanelState.TITLE_SMALL); }
            }
        }
    }

    /// <summary>一続きの中でシークバーを表示する条件を初めて満たしたとき、閉じているパネルを開きます。</summary>
    private void TryAutoOpenPanel()
    {
        lock (sessionGate)
        {
            if (autoPanelSequence is not { Enabled: true, Triggered: false } sequence || shutdownStarted || !ShowSeekBar) { return; }
            sequence.Triggered = true;
            if (sequence.UserControlled || !PlayerPanelState.HasFlag(PlayerPanelState.TITLE_SMALL)) { return; }
            sequence.OpenedByAuto = true;
            ApplyPanelState(PlayerPanelState & ~PlayerPanelState.TITLE_SMALL);
        }
    }

    private bool ShouldCloseAutoOpenedPanel(AutoPanelSequence sequence) =>
        sequence is { OpenedByAuto: true, UserControlled: false }
        && playbackSettings.AutoTogglePlayerPanel
        && !PlayerPanelState.HasFlag(PlayerPanelState.TITLE_SMALL);

    /// <summary>
    /// 自動で開いた一続きの途中で終了する場合は、一続きの終わりとして閉じた状態を保存します。
    /// 終了中の画面へ遷移を起こさないため、保存値だけを更新します。
    /// </summary>
    /// <remarks>
    /// <see cref="sessionGate"/> は通常のプレイヤー操作の間も保持されるため、UIの終了受付では取得しません。
    /// 呼出し前に終了フラグを立てて新しい一続きの開始と自動で開く判断を止め、記録は原子的に取り出します。
    /// </remarks>
    private void CloseAutoOpenedPanelForShutdown()
    {
        AutoPanelSequence sequence = Interlocked.Exchange(ref autoPanelSequence, null);
        if (sequence != null && ShouldCloseAutoOpenedPanel(sequence))
        {
            playbackSettings.PlayerPanelState |= PlayerPanelState.TITLE_SMALL;
        }
    }
}
