namespace BeMusicSeeker.Models;

/// <summary>
/// 再生パネルを開いたときの表示を表します。保存された要求であり、実際の表示は <see cref="PlayerPanelSurface"/> が決めます。
/// 設定には列挙子名の文字列で保存されるため、名前を変えません。
/// </summary>
public enum PlayerPanelExpandedView
{
    /// <summary>プレイヤー面を表示できるときは、その面を表示します。表示できないときは画像と曲名を表示します。</summary>
    BMS_PLAYER = 0,

    /// <summary>プレイヤー面を使わず、画像と曲名だけを表示します。</summary>
    SOUND_ONLY = 1,
}

/// <summary>
/// 開閉と拡大時の表示の要求から決まる、再生パネルの実際の表示面を表します。
/// </summary>
public enum PlayerPanelSurface
{
    /// <summary>閉じた状態の、画像の小型表示です。</summary>
    CompactImage,

    /// <summary>開いた状態の、画像と曲名の表示です。</summary>
    TitleImage,

    /// <summary>開いた状態の、内蔵または外部プレイヤーの面です。</summary>
    PlayerSurface,
}

/// <summary>
/// 保存された要求と、プレイヤー面を表示できるかどうかから、実際の表示面を決めます。
/// </summary>
public static class PlayerPanelSurfaces
{
    /// <summary>実際の表示面を決めます。保存された要求は書き換えません。</summary>
    /// <param name="state">パネルの開閉の要求。</param>
    /// <param name="expandedView">拡大時の表示の要求。</param>
    /// <param name="playerSurfaceAvailable">プレイヤー面を今表示できるかどうか。</param>
    public static PlayerPanelSurface Resolve(PlayerPanelState state, PlayerPanelExpandedView expandedView, bool playerSurfaceAvailable) =>
        state.HasFlag(PlayerPanelState.TITLE_SMALL) ? PlayerPanelSurface.CompactImage
        : expandedView == PlayerPanelExpandedView.BMS_PLAYER && playerSurfaceAvailable ? PlayerPanelSurface.PlayerSurface
        : PlayerPanelSurface.TitleImage;
}
