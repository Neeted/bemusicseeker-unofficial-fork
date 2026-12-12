namespace BeMusicSeeker.Models.BmsLibraryInternal;

/// <summary>初期化後の順位キャッシュ更新を予約できる条件を判定します。</summary>
internal static class StartupRankingRefreshPolicy
{
    /// <summary>スコア更新を要求した初期化で、利用可能なLR2の順位キャッシュ更新を予約します。</summary>
    /// <param name="updateRequested">今回の初期化がスコア更新を要求したかどうか。</param>
    /// <param name="activeScoreSource">初期化が選択したスコアの取得元。</param>
    /// <param name="hasLr2ScoreDatabase">LR2スコアDBのパスが設定されているかどうか。</param>
    /// <param name="options">予約時に捕捉した設定。</param>
    /// <returns>予約条件を満たす場合は <see langword="true"/>。</returns>
    public static bool ShouldQueue(
        bool updateRequested,
        ActiveScoreSource activeScoreSource,
        bool hasLr2ScoreDatabase,
        BmsLibraryOptionsSnapshot options)
    {
        return updateRequested
            && activeScoreSource == ActiveScoreSource.Lr2
            && hasLr2ScoreDatabase
            && options.UpdateLr2IrRankingCacheOnStartup;
    }
}
