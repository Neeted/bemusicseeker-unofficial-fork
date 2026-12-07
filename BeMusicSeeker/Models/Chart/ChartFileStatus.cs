using System;

namespace BeMusicSeeker.Models;

/// <summary>一覧とプレイリストの表示行で使う再生・検索の状態です。</summary>
[Flags]
internal enum ChartFileStatus
{
    NONE = 0,
    PLAY = 1,
    LOADING = 2,
    PAUSE = 4,
    FORWARD = 8,
    BACKWARD = 0x10,
    PLAYALL = 0x1F,
    SEARCHING = 0x400
}
