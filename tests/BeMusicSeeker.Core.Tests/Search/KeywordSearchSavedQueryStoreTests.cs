using System.Text;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.ViewModels;

namespace BeMusicSeeker.Tests;

/// <summary>
/// 履歴とお気に入りの保存時機・表示先投影・失敗時の状態を検証します。
/// </summary>
[TestClass]
public sealed class KeywordSearchSavedQueryStoreTests
{
    /// <summary>既に25件あるお気に入りへ追加して先頭に保存し、大小文字だけが異なる再追加は書込みを増やさないことを確認し、件数制限や重複保存を検出します。</summary>
    [TestMethod]
    public void KsaFavorites_UnlimitedNewestPinFirstAndCaseInsensitiveIdentity()
    {
        TestSettingsStore store = new()
        {
            KeywordSearchFavorites = KeywordSearchFavoritesStore.Serialize(
                Enumerable.Range(1, 25).Select(index => "title:" + index))
        };
        KeywordSearchSavedQueryOwner owner = CreateOwner(store, KeywordSearchSavedQueryScope.Normal);

        Assert.AreEqual(25, owner.Favorites.Count);
        Assert.AreEqual("title:1", owner.Favorites[0]);

        KeywordSearchSavedQueryMutationResult added = owner.TryAddFavorite("  title:new  ");
        Assert.IsTrue(added.Succeeded);
        Assert.AreEqual("title:new", owner.Favorites[0]);
        Assert.AreEqual(26, KeywordSearchFavoritesStore.Deserialize(store.KeywordSearchFavorites).Count);

        int setterCount = store.KeywordSearchFavoritesSetterCount;
        KeywordSearchSavedQueryMutationResult duplicate = owner.TryAddFavorite("TITLE:NEW");
        Assert.IsTrue(duplicate.Succeeded);
        Assert.IsFalse(duplicate.Changed);
        Assert.AreEqual(setterCount, store.KeywordSearchFavoritesSetterCount);
        Assert.AreEqual("title:new", owner.Favorites[0]);
    }

    /// <summary>両保存範囲で反対のregex文字クラスを共存させ、pin・解除・削除・再構築を確認し、全文大小文字無視による別式の削除や表示抑制を検出します。</summary>
    [TestMethod]
    public void KsaFavorites_RegexIdentitySurvivesPinUnpinDeleteAndReconstructionInBothScopes()
    {
        foreach (KeywordSearchSavedQueryScope scope in Enum.GetValues<KeywordSearchSavedQueryScope>())
        {
            TestSettingsStore store = new();
            KeywordSearchSavedQueryOwner owner = CreateOwner(store, scope);
            GridKeywordSearchContext context = scope == KeywordSearchSavedQueryScope.Normal
                ? GridKeywordSearchContext.ChartList
                : GridKeywordSearchContext.PlaylistSummary;
            const string digit = @"re:\d";
            const string nonDigit = @"re:\D";
            Assert.IsTrue(owner.TryCommitHistory(digit).Succeeded);
            Assert.IsTrue(owner.TryCommitHistory(nonDigit).Succeeded);
            CollectionAssert.AreEqual(new[] { nonDigit, digit }, owner.History.ToArray());

            Assert.IsTrue(owner.TryAddFavorite(@"RE:\d").Succeeded);
            Assert.IsTrue(owner.TryAddFavorite(nonDigit).Succeeded);
            CollectionAssert.AreEqual(new[] { nonDigit, @"RE:\d" }, owner.Favorites.ToArray());
            Assert.IsTrue(owner.TryRemoveFavorite(@"RE:\D").Succeeded);
            CollectionAssert.AreEqual(new[] { @"RE:\d" }, owner.Favorites.ToArray());
            CollectionAssert.AreEqual(new[] { nonDigit, digit }, owner.History.ToArray());
            CollectionAssert.AreEqual(new[] { nonDigit }, owner.GetProjectedHistory(context).ToArray());
            CollectionAssert.AreEqual(new[] { @"RE:\d" }, owner.GetProjectedFavorites(context).ToArray());

            Assert.IsTrue(owner.TryRemoveFavorite(digit).Succeeded);
            CollectionAssert.AreEqual(new[] { nonDigit, digit }, owner.GetProjectedHistory(context).ToArray());
            Assert.IsTrue(owner.TryDeleteHistory(@" RE:\d ").Succeeded);
            CollectionAssert.AreEqual(new[] { nonDigit }, owner.History.ToArray());

            KeywordSearchSavedQueryOwner restored = CreateOwner(store, scope);
            CollectionAssert.AreEqual(new[] { nonDigit }, restored.History.ToArray());
            CollectionAssert.AreEqual(new[] { nonDigit }, restored.GetProjectedHistory(context).ToArray());
            Assert.AreEqual(0, restored.Favorites.Count);
        }
    }

    /// <summary>memo検索は譜面一覧で隠し詳細で表示し、元の履歴とお気に入りは残すことを確認し、画面非対応の保存式を削除する誤りを検出します。</summary>
    [TestMethod]
    public void KsaContextProjection_HidesIncompatibleNamedFieldsWithoutDeletingBackingRows()
    {
        TestSettingsStore store = new()
        {
            KeywordSearchHistory = KeywordSearchHistoryStore.Serialize(["memo:playlist-note", "title:chart"]),
            KeywordSearchFavorites = KeywordSearchFavoritesStore.Serialize(["memo:favorite-note"])
        };
        KeywordSearchSavedQueryOwner owner = CreateOwner(store, KeywordSearchSavedQueryScope.Normal);

        CollectionAssert.AreEqual(
            new[] { "title:chart" },
            owner.GetProjectedHistory(GridKeywordSearchContext.ChartList).ToArray());
        CollectionAssert.AreEqual(
            new[] { "memo:playlist-note", "title:chart" },
            owner.GetProjectedHistory(GridKeywordSearchContext.PlaylistDetail).ToArray());
        Assert.AreEqual(2, owner.History.Count);
        Assert.AreEqual(1, owner.Favorites.Count);
        Assert.AreEqual(0, owner.GetProjectedFavorites(GridKeywordSearchContext.ChartList).Count);
        Assert.AreEqual(1, owner.GetProjectedFavorites(GridKeywordSearchContext.PlaylistDetail).Count);
    }

    /// <summary>通常部分だけ大小文字を無視して重複を先頭へ移し、regex本体・空白・式順・別名は原文で区別することを確認し、過剰な正規化と部分文字列によるre誤認を検出します。</summary>
    [TestMethod]
    public void KsaHistory_AddEntryUsesSyntaxIdentityAndPreservesOtherOrder()
    {
        (string first, string second, bool same)[] cases =
        [
            ("songtitle", " SONGTITLE ", true),
            ("title:songtitle", "TITLE:SONGTITLE", true),
            (@"title:re:\d", @"TITLE:RE:\d", true),
            (@"re:\d", @"re:\D", false),
            (@"title:re:\w", @"title:re:\W", false),
            ("re:a", "re:A", false),
            ("re:[a", "re:[A", false),
            (@"word title:re:\d -artist:Alpha", @"WORD TITLE:RE:\d -ARTIST:ALPHA", true),
            (@"word title:re:\d -artist:Alpha", @"WORD TITLE:RE:\D -ARTIST:ALPHA", false),
            ("\"re:a\"", "\"RE:A\"", true),
            ("title:\"re:a\"", "TITLE:\"RE:A\"", true),
            (@"title:alpha|re:\d", @"TITLE:ALPHA|RE:\D", true),
            (@"title:re:alpha|\d", @"TITLE:RE:alpha|\D", false),
            (@"C:\re:\d", @"c:\RE:\D", true),
            (@"-C:\re:\d", @"-c:\RE:\D", true),
            (@"-re:\d", @"-RE:\D", false),
            (@"-title:re:\d", @"-TITLE:RE:\d", true),
            ("-\"re:a\"", "-\"RE:A\"", true),
            ("title:alpha  artist:beta", "TITLE:ALPHA\r\nARTIST:BETA", true),
            ("title:alpha artist:beta", "title:alpha  artist:beta", false),
            ("title:alpha\tartist:beta", "title:alpha artist:beta", false),
            ("title:alpha artist:beta", "artist:beta title:alpha", false),
            ("playlist:alpha", "ref:alpha", false),
            ("re:a", "re:[a]", false),
            ("title:alpha", "title:\"alpha\"", false),
            (@"re:""\d""", @"RE:""\D""", false),
            (@"title:""a\""re:b""", @"TITLE:""A\""RE:B""", true)
        ];
        foreach ((string first, string second, bool same) in cases)
        {
            // 入力順を反転しても同じ同一性となり、新しい表記だけが先頭へ移る。
            foreach ((string existing, string added) in new[] { (first, second), (second, first) })
            {
                string[] updated = [.. KeywordSearchHistoryStore.AddEntry(["before", existing, "after"], added)];
                string normalizedAdded = added.Replace('\r', ' ').Replace('\n', ' ').Trim();
                string normalizedExisting = existing.Replace('\r', ' ').Replace('\n', ' ').Trim();
                string[] expected = same
                    ? [normalizedAdded, "before", "after"]
                    : [normalizedAdded, "before", normalizedExisting, "after"];
                CollectionAssert.AreEqual(expected, updated, $"{existing} / {added}");
            }
        }
    }

    /// <summary>独立した旧Base64行から不正行・通常重複を除きregex大小と原文整形・上限を保持して復元し、通常式の削除と両serializerの出力を確認して保存互換の退行を検出します。</summary>
    [TestMethod]
    public void KsaStores_LegacyRowsPreserveRegexIdentityAndLineNormalization()
    {
        string[] rawEntries =
        [
            "  songtitle\r\n ", "SONGTITLE", @"title:re:\d", @"TITLE:RE:\D",
            " title:alpha\r\nartist:beta ", "TITLE:ALPHA  ARTIST:BETA",
            @"re:[a", @"re:[A", "\t", .. Enumerable.Range(0, 23).Select(index => "title:" + index)
        ];
        string serialized = "not-base64\n" + string.Join("\n", rawEntries.Select(
            entry => Convert.ToBase64String(Encoding.UTF8.GetBytes(entry))));
        string[] expected =
        [
            "songtitle", @"title:re:\d", @"TITLE:RE:\D", "title:alpha  artist:beta",
            @"re:[a", @"re:[A", .. Enumerable.Range(0, 23).Select(index => "title:" + index)
        ];
        CollectionAssert.AreEqual(expected.Take(20).ToArray(), KeywordSearchHistoryStore.Deserialize(serialized).ToArray());
        CollectionAssert.AreEqual(expected, KeywordSearchFavoritesStore.Deserialize(serialized).ToArray());

        string[] historyOutput = KeywordSearchHistoryStore.Serialize(rawEntries)
            .Split(Environment.NewLine).Select(line => Encoding.UTF8.GetString(Convert.FromBase64String(line))).ToArray();
        string[] favoritesOutput = KeywordSearchFavoritesStore.Serialize(rawEntries)
            .Split(Environment.NewLine).Select(line => Encoding.UTF8.GetString(Convert.FromBase64String(line))).ToArray();
        CollectionAssert.AreEqual(expected.Take(20).ToArray(), historyOutput);
        CollectionAssert.AreEqual(expected, favoritesOutput);

        TestSettingsStore store = new() { KeywordSearchHistory = serialized };
        KeywordSearchSavedQueryOwner owner = CreateOwner(store, KeywordSearchSavedQueryScope.Normal);
        Assert.IsTrue(owner.TryDeleteHistory("  SONGTITLE  ").Succeeded);
        CollectionAssert.AreEqual(expected.Take(20).Skip(1).ToArray(), owner.History.ToArray());
    }

    /// <summary>両範囲のお気に入り変更をすぐ公開し、実ファイルの保存に失敗しても採用済みの値を維持します。再試行ではお気に入りだけが保存され、両範囲の履歴追加は終了時に保存されることを確認します。</summary>
    [TestMethod]
    public async Task KsaPersistence_FavoritesRetryAndHistorySessionSaveAreIndependentInBothScopes()
    {
        using var files = new SettingsFiles();
        Settings settings = TestSettingsFactory.OpenSettings(files.Path);
        settings.Commit(
            (nameof(Settings.KeywordSearchFavorites), KeywordSearchFavoritesStore.Serialize(["title:old"])),
            (nameof(Settings.PlaylistSummaryKeywordSearchFavorites), KeywordSearchFavoritesStore.Serialize(["output:old"])));
        KeywordSearchSavedQueryOwner normal = CreateOwner(settings, KeywordSearchSavedQueryScope.Normal);
        KeywordSearchSavedQueryOwner summary = CreateOwner(settings, KeywordSearchSavedQueryScope.PlaylistSummary);

        File.SetAttributes(files.Path, FileAttributes.ReadOnly);
        Assert.IsTrue(normal.TryCommitHistory("title:searched").Succeeded);
        Assert.IsTrue(summary.TryCommitHistory("output:searched").Succeeded);
        Assert.IsTrue(normal.TryAddFavorite("title:pinned").Succeeded);
        Assert.IsTrue(summary.TryAddFavorite("output:pinned").Succeeded);
        Assert.IsTrue(normal.TryRemoveFavorite("title:old").Succeeded);
        Assert.IsTrue(summary.TryRemoveFavorite("output:old").Succeeded);
        CollectionAssert.AreEqual(new[] { "title:searched" }, normal.History.ToArray());
        CollectionAssert.AreEqual(new[] { "output:searched" }, summary.History.ToArray());
        CollectionAssert.AreEqual(new[] { "title:pinned" }, normal.Favorites.ToArray());
        CollectionAssert.AreEqual(new[] { "output:pinned" }, summary.Favorites.ToArray());

        Assert.IsFalse(await settings.Deferred.FlushAsync());
        Assert.IsTrue(settings.Deferred.HasFailure);
        CollectionAssert.AreEqual(new[] { "title:pinned" }, normal.Favorites.ToArray());
        CollectionAssert.AreEqual(new[] { "output:pinned" }, summary.Favorites.ToArray());
        Settings afterFailure = TestSettingsFactory.OpenSettings(files.Path);
        CollectionAssert.AreEqual(
            new[] { "title:old" }, KeywordSearchFavoritesStore.Deserialize(afterFailure.KeywordSearchFavorites).ToArray());
        CollectionAssert.AreEqual(
            new[] { "output:old" }, KeywordSearchFavoritesStore.Deserialize(afterFailure.PlaylistSummaryKeywordSearchFavorites).ToArray());

        File.SetAttributes(files.Path, FileAttributes.Normal);
        Assert.IsTrue(await settings.Deferred.FlushAsync());
        Settings afterRetry = TestSettingsFactory.OpenSettings(files.Path);
        Assert.AreEqual(0, KeywordSearchHistoryStore.Deserialize(afterRetry.KeywordSearchHistory).Count);
        Assert.AreEqual(0, KeywordSearchHistoryStore.Deserialize(afterRetry.PlaylistSummaryKeywordSearchHistory).Count);
        CollectionAssert.AreEqual(
            new[] { "title:pinned" }, KeywordSearchFavoritesStore.Deserialize(afterRetry.KeywordSearchFavorites).ToArray());
        CollectionAssert.AreEqual(
            new[] { "output:pinned" }, KeywordSearchFavoritesStore.Deserialize(afterRetry.PlaylistSummaryKeywordSearchFavorites).ToArray());

        settings.SaveSessionState();
        Settings afterSessionSave = TestSettingsFactory.OpenSettings(files.Path);
        CollectionAssert.AreEqual(
            new[] { "title:searched" }, CreateOwner(afterSessionSave, KeywordSearchSavedQueryScope.Normal).History.ToArray());
        CollectionAssert.AreEqual(
            new[] { "output:searched" }, CreateOwner(afterSessionSave, KeywordSearchSavedQueryScope.PlaylistSummary).History.ToArray());
    }

    /// <summary>お気に入りの保存先が未指定なら構築を拒否することを確認し、履歴の保存先へ暗黙に代用して保存範囲を混ぜる誤りを検出します。</summary>
    [TestMethod]
    public void KsaPersistence_RequiresExplicitFavoritesSettingsDependency()
    {
        TestSettingsStore historyStore = new();

        Assert.ThrowsExactly<ArgumentNullException>(() => new KeywordSearchSavedQueryOwner(
            KeywordSearchSavedQueryScope.Normal,
            historyStore,
            null));
    }

    /// <summary>両範囲の明示削除で実ファイルの保存失敗時に一覧・投影・通知を維持し、成功後は対象だけが媒体から消え、終了時保存で復活しないことを確認します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void KsaPersistence_HistoryDeletionRequiresSaveAndSurvivesSessionSave(bool summary)
    {
        KeywordSearchSavedQueryScope scope = summary
            ? KeywordSearchSavedQueryScope.PlaylistSummary
            : KeywordSearchSavedQueryScope.Normal;
        KeywordSearchSavedQueryScope otherScope = summary
            ? KeywordSearchSavedQueryScope.Normal
            : KeywordSearchSavedQueryScope.PlaylistSummary;
        GridKeywordSearchContext context = summary
            ? GridKeywordSearchContext.PlaylistSummary
            : GridKeywordSearchContext.ChartList;
        string name = summary ? nameof(Settings.PlaylistSummaryKeywordSearchHistory) : nameof(Settings.KeywordSearchHistory);
        string otherName = summary ? nameof(Settings.KeywordSearchHistory) : nameof(Settings.PlaylistSummaryKeywordSearchHistory);
        string favoritesName = summary
            ? nameof(Settings.PlaylistSummaryKeywordSearchFavorites)
            : nameof(Settings.KeywordSearchFavorites);
        using var files = new SettingsFiles();
        Settings settings = TestSettingsFactory.OpenSettings(files.Path);
        settings.Commit(
            (name, KeywordSearchHistoryStore.Serialize(["delete", "retain"])),
            (otherName, KeywordSearchHistoryStore.Serialize(["delete", "other"])),
            (favoritesName, KeywordSearchFavoritesStore.Serialize(["pin"])));
        KeywordSearchSavedQueryOwner owner = CreateOwner(settings, scope);
        Assert.IsTrue(owner.TryCommitHistory("pending").Succeeded);
        KeywordSearchSavedQueryState previous = owner.State;
        byte[] before = File.ReadAllBytes(files.Path);
        int stateChanged = 0;
        int propertyChanged = 0;
        owner.StateChanged += (_, _) => stateChanged++;
        owner.PropertyChanged += (_, _) => propertyChanged++;

        File.SetAttributes(files.Path, FileAttributes.ReadOnly);
        KeywordSearchSavedQueryMutationResult failure = owner.TryDeleteHistory(" DELETE ");

        Assert.IsFalse(failure.Succeeded);
        Assert.IsInstanceOfType<PortableSettingsException>(failure.Exception);
        Assert.AreSame(previous, owner.State);
        CollectionAssert.AreEqual(new[] { "pending", "delete", "retain" }, owner.GetProjectedHistory(context).ToArray());
        CollectionAssert.AreEqual(new[] { "pin" }, owner.GetProjectedFavorites(context).ToArray());
        CollectionAssert.AreEqual(before, File.ReadAllBytes(files.Path));
        Assert.AreEqual(0, stateChanged);
        Assert.AreEqual(0, propertyChanged);

        File.SetAttributes(files.Path, FileAttributes.Normal);
        Assert.IsTrue(owner.TryDeleteHistory(" DELETE ").Succeeded);

        CollectionAssert.AreEqual(new[] { "pending", "retain" }, owner.History.ToArray());
        Assert.AreEqual(1, stateChanged);
        Settings afterDelete = TestSettingsFactory.OpenSettings(files.Path);
        CollectionAssert.AreEqual(new[] { "retain" }, CreateOwner(afterDelete, scope).History.ToArray());
        CollectionAssert.AreEqual(new[] { "delete", "other" }, CreateOwner(afterDelete, otherScope).History.ToArray());

        settings.SaveSessionState();
        KeywordSearchSavedQueryOwner restored = CreateOwner(TestSettingsFactory.OpenSettings(files.Path), scope);
        CollectionAssert.AreEqual(new[] { "pending", "retain" }, restored.History.ToArray());
        CollectionAssert.AreEqual(new[] { "pin" }, restored.Favorites.ToArray());
    }

    private static KeywordSearchSavedQueryOwner CreateOwner(TestSettingsStore store, KeywordSearchSavedQueryScope scope)
    {
        return new KeywordSearchSavedQueryOwner(scope, store, store);
    }

    private static KeywordSearchSavedQueryOwner CreateOwner(Settings settings, KeywordSearchSavedQueryScope scope)
    {
        var store = new SettingsKeywordSearchHistorySettingsStore(() => settings);
        return new KeywordSearchSavedQueryOwner(scope, store, store);
    }

    private sealed class TestSettingsStore : IKeywordSearchHistorySettingsStore, IKeywordSearchFavoritesSettingsStore
    {
        private string keywordSearchFavorites = string.Empty;

        public int KeywordSearchFavoritesSetterCount { get; private set; }

        public string KeywordSearchHistory { get; set; } = string.Empty;

        public string PlaylistSummaryKeywordSearchHistory { get; set; } = string.Empty;

        public string KeywordSearchFavorites
        {
            get => keywordSearchFavorites;
            set
            {
                KeywordSearchFavoritesSetterCount++;
                keywordSearchFavorites = value;
            }
        }

        public string PlaylistSummaryKeywordSearchFavorites { get; set; } = string.Empty;

        public void DeleteHistory(KeywordSearchSavedQueryScope scope, string normalizedQuery, string sessionHistory)
        {
            if (scope == KeywordSearchSavedQueryScope.PlaylistSummary)
            {
                PlaylistSummaryKeywordSearchHistory = sessionHistory;
            }
            else
            {
                KeywordSearchHistory = sessionHistory;
            }
        }
    }
}
