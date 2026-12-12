#nullable enable
using System.Windows.Documents;
using BeMusicSeeker.ViewModels;
using Ribbit.BMS;

namespace BeMusicSeeker.Views;

public partial class PlaybackPanelView
{
    private PlaybackLoopAdorner? practiceLoopAdorner;
    private AdornerLayer? practiceLoopLayer;

    private void UpdatePracticeLoopAdorner(PlaybackPanelViewModel? panel)
    {
        BMSPlaybackPracticeState state = panel?.PracticeState ?? BMSPlaybackPracticeState.Empty;
        if (state.LoopStart == null && state.LoopEnd == null)
        {
            if (practiceLoopAdorner != null)
            {
                practiceLoopLayer?.Remove(practiceLoopAdorner);
                practiceLoopLayer = null;
                practiceLoopAdorner = null;
                InvalidateNativeSeekOverlay();
            }
            return;
        }

        if (practiceLoopAdorner == null)
        {
            practiceLoopLayer = AdornerLayer.GetAdornerLayer(sliderPlayer);
            if (practiceLoopLayer == null)
            {
                return;
            }
            practiceLoopAdorner = new PlaybackLoopAdorner(sliderPlayer);
            practiceLoopLayer.Add(practiceLoopAdorner);
        }
        if (panel != null)
        {
            practiceLoopAdorner.UpdateRange(state.LoopStart, state.LoopEnd, panel.CurrentlyPlayingDuration, state.IsLoopEnabled);
            InvalidateNativeSeekOverlay();
        }
    }
}
