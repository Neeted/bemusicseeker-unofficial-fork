using System;

namespace BeMusicSeeker.Models;

/// <summary>一譜面のLR2IR本人順位、参加人数、順位データの更新日時です。</summary>
/// <param name="Rank">同点を同順位とした本人順位。本人不在の場合は-1です。</param>
/// <param name="PlayersNum">順位付けに使用した有効行数です。</param>
/// <param name="LastUpdate">順位データの更新日時です。</param>
internal readonly record struct Lr2IrRanking(int Rank, int PlayersNum, DateTime LastUpdate);
