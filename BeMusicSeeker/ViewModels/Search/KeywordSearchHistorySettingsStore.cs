using System;
using System.Collections.Generic;
using System.Linq;
using BeMusicSeeker.Properties;

namespace BeMusicSeeker.ViewModels;

/// <summary>
/// 検索範囲ごとに終了時保存の履歴と明示削除の保存を提供します。
/// </summary>
internal interface IKeywordSearchHistorySettingsStore
{
    /// <summary>通常範囲の終了時保存用履歴です。</summary>
    string KeywordSearchHistory { get; set; }

    /// <summary>プレイリスト一覧範囲の終了時保存用履歴です。</summary>
    string PlaylistSummaryKeywordSearchHistory { get; set; }

    /// <summary>対象を保存済みの履歴から削除し、成功後に終了時保存用の履歴を更新します。</summary>
    void DeleteHistory(KeywordSearchSavedQueryScope scope, string normalizedQuery, string sessionHistory);
}

/// <summary>
/// 検索範囲ごとに即時採用・遅延保存するお気に入りを提供します。
/// </summary>
internal interface IKeywordSearchFavoritesSettingsStore
{
    /// <summary>通常範囲のお気に入りです。</summary>
    string KeywordSearchFavorites { get; set; }

    /// <summary>プレイリスト一覧範囲のお気に入りです。</summary>
    string PlaylistSummaryKeywordSearchFavorites { get; set; }
}

/// <summary>
/// 検索履歴とお気に入りを既存の設定と保存方式へ接続します。
/// </summary>
internal sealed class SettingsKeywordSearchHistorySettingsStore : IKeywordSearchHistorySettingsStore, IKeywordSearchFavoritesSettingsStore
{
    private readonly Func<Settings> settingsProvider;

    /// <summary>
    /// 現在の設定セッションに履歴とお気に入りを接続します。
    /// </summary>
    /// <param name="settingsProvider">有効な設定を返す窓口です。</param>
    internal SettingsKeywordSearchHistorySettingsStore(Func<Settings> settingsProvider)
    {
        this.settingsProvider = settingsProvider
            ?? throw new ArgumentNullException(nameof(settingsProvider));
    }

    /// <inheritdoc />
    public string KeywordSearchHistory
    {
        get => settingsProvider().KeywordSearchHistory;
        set => settingsProvider().KeywordSearchHistory = value;
    }

    /// <inheritdoc />
    public string PlaylistSummaryKeywordSearchHistory
    {
        get => settingsProvider().PlaylistSummaryKeywordSearchHistory;
        set => settingsProvider().PlaylistSummaryKeywordSearchHistory = value;
    }

    /// <inheritdoc />
    public void DeleteHistory(KeywordSearchSavedQueryScope scope, string normalizedQuery, string sessionHistory)
    {
        Settings settings = settingsProvider();
        string name = scope == KeywordSearchSavedQueryScope.PlaylistSummary
            ? nameof(Settings.PlaylistSummaryKeywordSearchHistory)
            : nameof(Settings.KeywordSearchHistory);
        string persistedHistory = string.Empty;
        settings.PersistTransformedStrings((_, serialized) =>
        {
            IReadOnlyList<string> saved = KeywordSearchHistoryStore.Deserialize(serialized);
            string[] remaining = [.. saved.Where(query =>
                !KeywordSearchSavedQueryComparer.Instance.Equals(query, normalizedQuery))];
            persistedHistory = remaining.Length == saved.Count
                ? serialized
                : KeywordSearchHistoryStore.Serialize(remaining);
            return persistedHistory;
        }, name);

        // 終了時の保存にも削除を反映し、未保存の追加や順序変更は終了時までメモリに保持します。
        if (string.Equals(sessionHistory, persistedHistory, StringComparison.Ordinal))
        {
            settings.Publish((name, sessionHistory));
        }
        else
        {
            settings[name] = sessionHistory;
        }
    }

    /// <inheritdoc />
    public string KeywordSearchFavorites
    {
        get => settingsProvider().KeywordSearchFavorites;
        set => settingsProvider().Apply((nameof(Settings.KeywordSearchFavorites), value));
    }

    /// <inheritdoc />
    public string PlaylistSummaryKeywordSearchFavorites
    {
        get => settingsProvider().PlaylistSummaryKeywordSearchFavorites;
        set => settingsProvider().Apply((nameof(Settings.PlaylistSummaryKeywordSearchFavorites), value));
    }
}
