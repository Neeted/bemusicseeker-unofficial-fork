using System;
using System.ComponentModel;

namespace BeMusicSeeker.Models;

/// <summary>再生パネルが状態を所有する内蔵プレイヤーの操作と状態です。開始・次曲の準備・停止は <see cref="INextSongPreloadPlayer"/> が定めます。</summary>
internal interface IBMSPlayer : INotifyPropertyChanged, INextSongPreloadPlayer
{
    TimeSpan Duration { get; }

    TimeSpan CurrentTime { get; set; }

    TimeSpan StopTime { get; }

    TimeSpan BmsDuration { get; }

    TimeSpan MusicDuration { get; }

    int CurrentVoices { get; }

    int MaxVoices { get; }

    int NoteDensity { get; }

    int NoteDensityMax { get; }

    int Bpm { get; }

    int MinBpm { get; }

    int MaxBpm { get; }

    double Total { get; }

    int Combo { get; }

    int Notes { get; }

    int Measure { get; }

    int LastMeasure { get; }

    void RestartPlayingBMSfile();

    void PausePlayingBMSfileToggle();

    void FastForwardPlayingBMSfileStart();

    void FastForwardPlayingBMSfileEnd();

    void FastBackwardPlayingBMSfileStart();

    void FastBackwardPlayingBMSfileEnd();

    /// <summary>指定した音量を現在再生へ反映します。保存済みの次回再生条件は変更しません。</summary>
    /// <param name="volume">0から100の現在再生用音量。</param>
    void VolumeChanged(int volume);
}
