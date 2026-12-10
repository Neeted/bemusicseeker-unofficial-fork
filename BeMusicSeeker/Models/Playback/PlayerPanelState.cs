using System;

namespace BeMusicSeeker.Models;

/// <summary>
/// 再生パネルの開閉を表します。拡大時の表示は <see cref="PlayerPanelExpandedView"/> が別に持ちます。
/// 設定として永続化される値で、Models の設定窓口と画面の両方が使うため、Models に置きます。
/// 設定には列挙子名、または数値の文字列で保存され、未知のビットも保持するため、名前・数値・[Flags] を変えません。
/// 旧版が持っていたプレイヤー面の指定（値 2 と 4 のビット）は既存設定の正規化で取り除くため、この型には含みません。
/// </summary>
[Flags]
public enum PlayerPanelState
{
    /// <summary>パネルを開いた状態です。値 0 も正規の値で、未初期化を表しません。</summary>
    TITLE_LARGE = 0,

    /// <summary>パネルを閉じた小型表示のフラグです。</summary>
    TITLE_SMALL = 1,
}
