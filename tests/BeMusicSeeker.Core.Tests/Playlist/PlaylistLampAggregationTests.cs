using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;

namespace BeMusicSeeker.Tests;


/// <summary>所属・所持状態とスコア情報を区別したランプ集計を検証する。</summary>
/// <remarks>集計入力を直接渡して分母・カテゴリ・一覧要求の判断を網羅する。DB捕捉と実ウィンドウ接続は情報源・表示テストへ分担する。</remarks>
[TestClass]
public sealed class PlaylistLampAggregationTests
{
    private static readonly DateTime PlaylistUpdatedAt = new(2026, 8, 28, 1, 2, 3, DateTimeKind.Utc);

    private static readonly DateTime ScoreUpdatedAt = new(2026, 8, 28, 2, 3, 4, DateTimeKind.Utc);

    /// <summary>
    /// BMZの各指標を独立に数え、プレイ未確認の所属を未プレイに含めず、記録済みの0点はFと平均EX率に入れます。
    /// 欠損のNP・Fへの置換、判明した件数による分母の縮小、MD5での代替照合を検出します。
    /// </summary>
    [TestMethod]
    public void Aggregate_BmzCountsKnownIndicatorsAndKeepsAllMembershipsInDenominators()
    {
        var scores = new PlaylistLampScoreSnapshot(
            ActiveScoreSource.Bmz, ScoreTableLoadStatus.Loaded, 1, 1, ScoreUpdatedAt,
            scoresByHash: new Dictionary<string, PlaylistLampScore>
            {
                ["md5"] = Score("md5", "", ClearType.HARD, RankType.AAA, perfect: 100)
            },
            scoresBySha256: new Dictionary<string, PlaylistLampScore>
            {
                ["lamp-only"] = PlaylistLampScore.FromBmzObservation("lamp-only", ClearType.L_ASSIST, null, null),
                ["ex-only"] = PlaylistLampScore.FromBmzObservation("ex-only", null, 160, 100),
                ["observed"] = PlaylistLampScore.FromBmzObservation("observed", null, null, null),
                ["zero"] = PlaylistLampScore.FromBmzObservation("zero", ClearType.NO_PLAY, 0, 100),
                ["unknown"] = PlaylistLampScore.UnknownHistory
            });
        PlaylistLampAggregationResult result = Aggregate("bmz", ["folder", "other"],
            [
                Entry("folder", "lamp-only", true, sha256: "lamp-only"),
                Entry("folder", "ex-only", false, sha256: "ex-only"),
                Entry("folder", "observed", false, sha256: "observed"),
                Entry("folder", "zero", true, sha256: "zero"),
                Entry("folder", "unknown", true, sha256: "unknown"),
                Entry("other", "unplayed", false, md5: "md5")
            ],
            scores);

        Assert.AreEqual(6, result.Statistics.TotalCount);
        Assert.AreEqual(4, result.Statistics.PlayedCount);
        Assert.AreEqual(1, result.Statistics.UnplayedCount);
        Assert.AreEqual(4d / 6d, result.Statistics.PlayRate);
        Assert.AreEqual(1d / 6d, result.Statistics.ClearRate);
        Assert.AreEqual(0.4d, result.Statistics.AverageExRate);
        Assert.AreEqual(3, result.ClearSegments.Sum(segment => segment.Count));
        Assert.AreEqual(3, result.RankSegments.Sum(segment => segment.Count));
        Assert.AreEqual(2, result.ClearSegments.Single(segment => segment.ClearCategory == PlaylistLampClearCategory.NP).Count);
        Assert.AreEqual(1, result.RankSegments.Single(segment => segment.RankCategory == PlaylistLampRankCategory.NP).Count);
        Assert.AreEqual(1, result.RankSegments.Single(segment => segment.RankCategory == PlaylistLampRankCategory.F).Count);

        PlaylistLampFolderRow folder = result.FolderRows.Single(row => row.FolderName == "folder");
        Assert.AreEqual(1, folder.ClearSegments.Single(segment => segment.ClearCategory == PlaylistLampClearCategory.ASSIST).Count);
        PlaylistLampSegment rank = folder.RankSegments.Single(segment => segment.RankCategory == PlaylistLampRankCategory.AA);
        Assert.AreEqual(1, rank.Count);
        Assert.AreEqual(5, rank.Denominator);
        Assert.AreEqual(20d, rank.Percentage);
        Assert.IsTrue(result.RankSegments.All(segment => segment.Denominator == 6));
    }

    /// <summary>同じ実譜面の別保存所属は成績を各一件と数え、同一所属の再配送だけを除きます。80%二所属と20%一所属の平均を60%に保ちます。</summary>
    [TestMethod]
    public void Aggregate_WeightsSavedMembershipsRatherThanResolvedCharts()
    {
        PlaylistLampScore first = Score("first", "first", ClearType.HARD, RankType.AAA, perfect: 80);
        PlaylistLampScore other = Score("other", "other", ClearType.CLEAR, RankType.C, perfect: 20);
        var one = new PlaylistLampEntrySnapshot("folder", "original-md5", true, md5: "first", resolvedMd5: "first", resolvedSha256: "first");
        var two = new PlaylistLampEntrySnapshot("folder", "original-sha", true, sha256: "first", resolvedMd5: "first", resolvedSha256: "first");
        PlaylistLampAggregationResult result = Aggregate("saved-memberships", ["folder"],
            [one, two, one, Entry("folder", "other", true, sha256: "other")], CreateScoreSnapshot(ActiveScoreSource.Beatoraja, first, other));
        Assert.AreEqual(3, result.Statistics.TotalCount);
        Assert.AreEqual(3, result.Statistics.OwnedCount);
        Assert.AreEqual(3, result.Statistics.PlayedCount);
        Assert.AreEqual(0.6, result.Statistics.AverageExRate ?? throw new AssertFailedException("保存所属の成績平均がありません。"), 0.0001);
        Assert.AreEqual(2, Count(result.ClearSegments, PlaylistLampClearCategory.HARD));
    }

    /// <summary>所持と未所持にスコア有無を交差させ、総数を分母にプレイ率・クリア率とスコア対象のEX率平均を計算する。未所持の除外や平均分母の混同を検出する。</summary>
    [TestMethod]
    public void Aggregate_countsScoresForOwnedAndUnownedEntriesWithTotalDenominators()
    {
        PlaylistLampScore ownedScore = Score("owned-scored", "owned-scored", ClearType.HARD, RankType.AAA, perfect: 100);
        PlaylistLampScore unownedScore = Score("unowned-scored", "unowned-scored", ClearType.CLEAR, RankType.C, perfect: 50);
        PlaylistLampScoreSnapshot scoreSnapshot = CreateScoreSnapshot(ActiveScoreSource.Beatoraja, ownedScore, unownedScore);
        PlaylistLampEntrySnapshot[] entries = new[]
        {
            Entry("folder", "owned-scored", owned: true, sha256: ownedScore.Sha256),
            Entry("folder", "unowned-scored", owned: false, sha256: unownedScore.Sha256),
            Entry("folder", "owned-no-score", owned: true, sha256: "owned-no-score"),
            Entry("folder", "unowned-no-score", owned: false, sha256: "unowned-no-score")
        };

        PlaylistLampAggregationResult result = Aggregate("matrix", ["folder"], entries, scoreSnapshot);

        Assert.AreEqual(4, result.Statistics.TotalCount);
        Assert.AreEqual(2, result.Statistics.OwnedCount);
        Assert.AreEqual(2, result.Statistics.MissingCount);
        Assert.AreEqual(2, result.Statistics.PlayedCount);
        Assert.AreEqual(2, result.Statistics.UnplayedCount);
        Assert.AreEqual(0.5, result.Statistics.PlayRate!.Value, 0.0001);
        Assert.AreEqual(0.75, result.Statistics.AverageExRate!.Value, 0.0001);
        Assert.AreEqual(0.5, result.Statistics.ClearRate!.Value, 0.0001);
        Assert.AreEqual(1, Count(result.ClearSegments, PlaylistLampClearCategory.HARD));
        Assert.AreEqual(1, Count(result.ClearSegments, PlaylistLampClearCategory.NORMAL));
        Assert.AreEqual(2, Count(result.ClearSegments, PlaylistLampClearCategory.NP));
        Assert.AreEqual(1, Count(result.RankSegments, PlaylistLampRankCategory.AAA));
        Assert.AreEqual(1, Count(result.RankSegments, PlaylistLampRankCategory.C));
        Assert.AreEqual(2, Count(result.RankSegments, PlaylistLampRankCategory.NP));
    }

    /// <summary>過去日のFAILED・EASY・未プレイを集計し、現在の所持数・更新日時を維持しながらスコアの割合とカテゴリだけを変える。過去スコアへの切替で所属まで変える誤りを検出する。</summary>
    [TestMethod]
    public void Aggregate_historicalScoresChangeOnlyScoreDependentStatistics()
    {
        var failed = PlaylistLampScore.FromExScore(
            "historical-a",
            "historical-a",
            ClearType.FAILED,
            0,
            100);
        var easy = PlaylistLampScore.FromExScore(
            "historical-b",
            "historical-b",
            ClearType.EASY,
            200,
            100);
        var noPlay = PlaylistLampScore.FromExScore(
            "historical-c",
            "historical-c",
            ClearType.NO_PLAY,
            0,
            100);
        PlaylistLampScoreSnapshot snapshot = CreateScoreSnapshot(
            ActiveScoreSource.Beatoraja,
            failed,
            easy,
            noPlay);
        var request = new PlaylistLampAggregationRequest(
            "historical-playlist",
            ["folder"],
            [
                Entry("folder", "a", owned: true, sha256: failed.Sha256),
                Entry("folder", "b", owned: false, sha256: easy.Sha256),
                Entry("folder", "c", owned: true, sha256: noPlay.Sha256)
            ],
            snapshot,
            PlaylistUpdatedAt,
            query: new PlaylistLampViewerQuery("historical-playlist", new DateTime(2026, 8, 27)),
            historicalStatus: PlaylistLampHistoricalSnapshotStatus.Available);

        PlaylistLampAggregationResult result = new PlaylistLampAggregationService().Aggregate(request);

        Assert.AreEqual(3, result.Statistics.TotalCount);
        Assert.AreEqual(2, result.Statistics.OwnedCount);
        Assert.AreEqual(1, result.Statistics.MissingCount);
        Assert.AreEqual(2, result.Statistics.PlayedCount);
        Assert.AreEqual(1, result.Statistics.UnplayedCount);
        Assert.AreEqual(2.0 / 3.0, result.Statistics.PlayRate!.Value, 0.0001);
        Assert.AreEqual(0.5, result.Statistics.AverageExRate!.Value, 0.0001);
        Assert.AreEqual(1.0 / 3.0, result.Statistics.ClearRate!.Value, 0.0001);
        Assert.AreEqual(PlaylistLampViewerState.Ready, result.State);
        Assert.AreEqual(PlaylistUpdatedAt, result.Statistics.PlaylistLastUpdated);
        Assert.AreEqual(PlaylistLampHistoricalSnapshotStatus.Available, result.HistoricalStatus);
        Assert.AreEqual(new DateTime(2026, 8, 27), result.Query.SelectedLocalDate);
        Assert.AreEqual(1, Count(result.ClearSegments, PlaylistLampClearCategory.EASY));
        Assert.AreEqual(1, Count(result.ClearSegments, PlaylistLampClearCategory.FAILED));
        Assert.AreEqual(1, Count(result.ClearSegments, PlaylistLampClearCategory.NP));
        Assert.AreEqual(1, Count(result.RankSegments, PlaylistLampRankCategory.AAA));
        Assert.AreEqual(1, Count(result.RankSegments, PlaylistLampRankCategory.F));
        Assert.AreEqual(1, Count(result.RankSegments, PlaylistLampRankCategory.NP));
    }

    /// <summary>競合するハッシュに異なるスコアを置き、beatorajaは解決SHA・エントリSHA・chart_info、LR2は解決MD5を優先する。情報源を跨いだ検索や補完優先順位の逆転を検出する。</summary>
    [TestMethod]
    public void Aggregate_usesSourceSpecificHashPriorityIncludingChartInfoFallback()
    {
        PlaylistLampScore resolvedShaScore = Score("resolved-md5", "resolved-sha", ClearType.HARD, RankType.AA);
        PlaylistLampScore entryShaScore = Score("entry-md5", "entry-sha", ClearType.EASY, RankType.B);
        PlaylistLampScore chartInfoShaScore = Score("info-md5", "info-sha", ClearType.FC, RankType.C);
        PlaylistLampScoreSnapshot beatoraja = CreateScoreSnapshot(
            ActiveScoreSource.Beatoraja,
            resolvedShaScore,
            entryShaScore,
            chartInfoShaScore);
        PlaylistLampEntrySnapshot[] beatorajaEntries = new[]
        {
            Entry("folder", "resolved", owned: false, md5: "entry-md5", sha256: "entry-sha", resolvedSha256: "resolved-sha", chartInfoSha256: "info-sha"),
            Entry("folder", "entry", owned: false, md5: "entry-md5-2", sha256: "entry-sha", chartInfoSha256: "info-sha"),
            Entry("folder", "chart-info", owned: false, md5: "entry-md5-3", chartInfoSha256: "info-sha")
        };

        PlaylistLampAggregationResult beatorajaResult = Aggregate("beatoraja-priority", ["folder"], beatorajaEntries, beatoraja);

        Assert.AreEqual(1, Count(beatorajaResult.ClearSegments, PlaylistLampClearCategory.HARD));
        Assert.AreEqual(1, Count(beatorajaResult.ClearSegments, PlaylistLampClearCategory.EASY));
        Assert.AreEqual(1, Count(beatorajaResult.ClearSegments, PlaylistLampClearCategory.FC));

        PlaylistLampScore resolvedMd5Score = Score("resolved-md5", "", ClearType.HARD, RankType.AA);
        PlaylistLampScore entryMd5Score = Score("entry-md5", "", ClearType.EASY, RankType.B);
        PlaylistLampScoreSnapshot lr2 = CreateScoreSnapshot(ActiveScoreSource.Lr2, resolvedMd5Score, entryMd5Score);
        PlaylistLampEntrySnapshot[] lr2Entries = new[]
        {
            Entry("folder", "lr2", owned: false, md5: "entry-md5", resolvedMd5: "resolved-md5")
        };

        PlaylistLampAggregationResult lr2Result = Aggregate("lr2-priority", ["folder"], lr2Entries, lr2);

        Assert.AreEqual(1, Count(lr2Result.ClearSegments, PlaylistLampClearCategory.HARD));
        Assert.AreEqual(0, Count(lr2Result.ClearSegments, PlaylistLampClearCategory.EASY));
    }

    /// <summary>NO_PLAYとNO_SONGはINVALIDランクでも両グラフのNPに含め、プレイ済みへ数えない。スコア行の存在だけでプレイ済みと扱う誤りを検出する。</summary>
    [TestMethod]
    public void Aggregate_mapsRawNoPlayAndNoSongScoresToNpWithoutCountingPlayed()
    {
        PlaylistLampScore noPlay = Score("no-play", "no-play", ClearType.NO_PLAY, RankType.INVALID);
        PlaylistLampScore noSong = Score("no-song", "no-song", ClearType.NO_SONG, RankType.INVALID);
        PlaylistLampAggregationResult result = Aggregate(
            "raw-no-score",
            ["folder"],
            [
                Entry("folder", "no-play", owned: false, sha256: "no-play"),
                Entry("folder", "no-song", owned: false, sha256: "no-song")
            ],
            CreateScoreSnapshot(ActiveScoreSource.Beatoraja, noPlay, noSong));

        Assert.AreEqual(0, result.Statistics.PlayedCount);
        Assert.AreEqual(2, result.Statistics.UnplayedCount);
        Assert.AreEqual(2, Count(result.ClearSegments, PlaylistLampClearCategory.NP));
        Assert.AreEqual(2, Count(result.RankSegments, PlaylistLampRankCategory.NP));
    }

    /// <summary>フォルダ内の重複・削除・ダミーを除外し、実フォルダ名[NO SONG]を含む順と空行・件数・成績を維持する。異なるフォルダの同一譜面や特殊表示名と同じ実所属を落とす誤りを検出する。</summary>
    [TestMethod]
    public void Aggregate_usesCanonicalFolderOrderKeepsEmptyAndExcludesNonRealEntries()
    {
        PlaylistLampScoreSnapshot scoreSnapshot = CreateScoreSnapshot(
            ActiveScoreSource.Beatoraja,
            new PlaylistLampScore(
                "",
                "a",
                ClearType.PA,
                RankType.MAX,
                100,
                0,
                100));
        PlaylistLampEntrySnapshot[] entries = new[]
        {
            Entry("z", "chart-1", owned: true, sha256: "a"),
            Entry("z", "chart-1", owned: false, sha256: "a"),
            Entry("a", "chart-1", owned: true, sha256: "a"),
            Entry("a", "chart-2", owned: false, sha256: "b"),
            Entry("empty", "dummy", owned: false, md5: BMSTableEntry.DUMMY_MD5_FOR_EMPTY_FOLDER, isDummy: true),
            Entry("z", "removed", owned: true, sha256: "a", isRemoved: true),
            Entry("[NO SONG]", "chart-1", owned: true, sha256: "a")
        };
        var request = new PlaylistLampAggregationRequest(
            "42",
            ["z", "[NO SONG]", "a", "empty"],
            entries,
            scoreSnapshot,
            PlaylistUpdatedAt);

        PlaylistLampAggregationResult result = new PlaylistLampAggregationService().Aggregate(request);

        Assert.AreEqual(PlaylistLampViewerState.Ready, result.State);
        CollectionAssert.AreEqual(new[] { "z", "[NO SONG]", "a", "empty" }, result.FolderRows.Select(row => row.FolderName).ToArray());
        Assert.AreEqual(4, result.Statistics.TotalCount);
        Assert.AreEqual(3, result.Statistics.OwnedCount);
        Assert.AreEqual(1, result.Statistics.MissingCount);
        Assert.AreEqual(3, result.Statistics.PlayedCount);
        Assert.AreEqual(1, result.Statistics.UnplayedCount);
        Assert.AreEqual(1, result.FolderRows[0].Count);
        Assert.AreEqual(1, result.FolderRows[1].Count);
        Assert.AreEqual(2, result.FolderRows[2].Count);
        Assert.AreEqual(0, result.FolderRows[3].Count);
        Assert.AreEqual(1, Count(result.FolderRows[0].ClearSegments, PlaylistLampClearCategory.PERFECT));
        Assert.AreEqual(1, Count(result.FolderRows[1].ClearSegments, PlaylistLampClearCategory.PERFECT));
        Assert.AreEqual(1, Count(result.FolderRows[2].ClearSegments, PlaylistLampClearCategory.PERFECT));
        Assert.AreEqual(1, Count(result.FolderRows[2].ClearSegments, PlaylistLampClearCategory.NP));
        Assert.AreEqual(3, Count(result.ClearSegments, PlaylistLampClearCategory.PERFECT));
        Assert.AreEqual(1, Count(result.ClearSegments, PlaylistLampClearCategory.NP));
        Assert.AreEqual(3, Count(result.RankSegments, PlaylistLampRankCategory.AAA));
        Assert.AreEqual(1, Count(result.RankSegments, PlaylistLampRankCategory.NP));
        Assert.AreEqual(4, result.ClearSegments.Sum(segment => segment.Count));
        Assert.AreEqual(4, result.RankSegments.Sum(segment => segment.Count));
    }

    /// <summary>beatorajaのPA・CLEAR・補助クリアとMAXランクを表示カテゴリへ対応させ、良い成績からNPまでの並びを維持する。別名の誤分類と積上げ区間の意味順の逆転を検出する。</summary>
    [TestMethod]
    public void Aggregate_mapsBeatorajaClearValuesAndDjRanksInContractOrder()
    {
        PlaylistLampScore[] scores = new[]
        {
            Score("pa", "pa", ClearType.PA, RankType.MAX),
            Score("clear", "clear", ClearType.CLEAR, RankType.AA),
            Score("invalid", "invalid", ClearType.INVALID, RankType.A),
            Score("assist", "assist", ClearType.L_ASSIST, RankType.B),
            Score("exhard", "exhard", ClearType.EX_HARD, RankType.C),
            Score("max", "max", ClearType.MAX, RankType.D)
        };
        PlaylistLampScoreSnapshot snapshot = CreateScoreSnapshot(ActiveScoreSource.Beatoraja, scores);
        PlaylistLampEntrySnapshot[] entries = scores.Select((score, index) => Entry("folder", "chart-" + index, true, sha256: score.Sha256)).ToArray();
        PlaylistLampAggregationResult result = Aggregate("beatoraja", ["folder"], entries, snapshot);

        Assert.AreEqual(1, Count(result.ClearSegments, PlaylistLampClearCategory.PERFECT));
        Assert.AreEqual(1, Count(result.ClearSegments, PlaylistLampClearCategory.NORMAL));
        Assert.AreEqual(2, Count(result.ClearSegments, PlaylistLampClearCategory.ASSIST));
        Assert.AreEqual(1, Count(result.ClearSegments, PlaylistLampClearCategory.EXHARD));
        Assert.AreEqual(1, Count(result.ClearSegments, PlaylistLampClearCategory.MAX));
        CollectionAssert.AreEqual(
            new[] { "MAX", "PERFECT", "FC", "EXHARD", "HARD", "NORMAL", "EASY", "ASSIST", "FAILED", "NP" },
            result.ClearSegments.Select(segment => segment.ClearCategory!.Value.ToString()).ToArray());
        CollectionAssert.AreEqual(
            new[] { "AAA", "AA", "A", "B", "C", "D", "E", "F", "NP" },
            result.RankSegments.Select(segment => segment.RankCategory!.Value.ToString()).ToArray());
        Assert.AreEqual(1, Count(result.RankSegments, PlaylistLampRankCategory.AAA));
        Assert.AreEqual(1, Count(result.RankSegments, PlaylistLampRankCategory.AA));
        Assert.AreEqual(1, Count(result.RankSegments, PlaylistLampRankCategory.A));
    }

    /// <summary>LR2ではMAXをFC、EX_HARDをHARD、PAをPERFECTへ集約し、独自のMAX・EXHARD件数を作らない。情報源に適さないクリア区分の表示を検出する。</summary>
    [TestMethod]
    public void Aggregate_lr2DoesNotExposeMaxOrExhardAndUsesStorageEquivalentBuckets()
    {
        PlaylistLampScore[] scores = new[]
        {
            Score("max", "", ClearType.MAX, RankType.AAA),
            Score("exhard", "", ClearType.EX_HARD, RankType.AAA),
            Score("pa", "", ClearType.PA, RankType.AAA)
        };
        PlaylistLampScoreSnapshot snapshot = CreateScoreSnapshot(ActiveScoreSource.Lr2, scores);
        PlaylistLampAggregationResult result = Aggregate(
            "lr2",
            ["folder"],
            scores.Select(score => Entry("folder", score.Hash, true, md5: score.Hash)).ToArray(),
            snapshot);

        Assert.AreEqual(0, Count(result.ClearSegments, PlaylistLampClearCategory.MAX));
        Assert.AreEqual(0, Count(result.ClearSegments, PlaylistLampClearCategory.EXHARD));
        Assert.AreEqual(1, Count(result.ClearSegments, PlaylistLampClearCategory.FC));
        Assert.AreEqual(1, Count(result.ClearSegments, PlaylistLampClearCategory.HARD));
        Assert.AreEqual(1, Count(result.ClearSegments, PlaylistLampClearCategory.PERFECT));
        Assert.AreEqual(3, result.ClearSegments.Sum(segment => segment.Count));
    }

    /// <summary>4件中1クリア・2スコアと異なるEX率から、フォルダ割合・所持率・算術平均を独立に計算する。所持数やスコア数を割合の分母へ誤用する処理を検出する。</summary>
    [TestMethod]
    public void Aggregate_usesFolderDenominatorAndCalculatesUnequalExRates()
    {
        PlaylistLampScore[] scores = new[]
        {
            Score("one", "one", ClearType.CLEAR, RankType.A, perfect: 100, totalNotes: 100),
            Score("two", "two", ClearType.FAILED, RankType.B, perfect: 50, totalNotes: 100)
        };
        PlaylistLampScoreSnapshot snapshot = CreateScoreSnapshot(ActiveScoreSource.Beatoraja, scores);
        PlaylistLampEntrySnapshot[] entries = new[]
        {
            Entry("folder", "one", true, sha256: "one"),
            Entry("folder", "two", true, sha256: "two"),
            Entry("folder", "three", true, sha256: "three"),
            Entry("folder", "missing", false, sha256: "missing")
        };
        PlaylistLampAggregationResult result = Aggregate("stats", ["folder"], entries, snapshot);

        Assert.AreEqual(4, result.FolderRows[0].Count);
        Assert.AreEqual(25.0, result.FolderRows[0].ClearSegments.Single(segment => segment.ClearCategory == PlaylistLampClearCategory.NORMAL).Percentage!.Value, 0.0001);
        Assert.AreEqual(75.0, result.Statistics.OwnershipRate!.Value * 100.0, 0.0001);
        Assert.AreEqual(2, result.Statistics.PlayedCount);
        Assert.AreEqual(2, result.Statistics.UnplayedCount);
        Assert.AreEqual(0.5, result.Statistics.PlayRate!.Value, 0.0001);
        Assert.AreEqual(0.75, result.Statistics.AverageExRate!.Value, 0.0001);
        Assert.AreEqual(0.25, result.Statistics.ClearRate!.Value, 0.0001);
        Assert.AreEqual(2, Count(result.ClearSegments, PlaylistLampClearCategory.NP));
    }

    /// <summary>205件中1件の正の区間は割合と対象プレイリスト・フォルダ・カテゴリを持ち、0件は幅と一覧要求を持たない。小割合の切捨てと空区間の誤受付を検出する。</summary>
    [TestMethod]
    public void Aggregate_zeroAndOneOf205CategoriesHaveSafeWidthAndInvocationSemantics()
    {
        PlaylistLampScore score = Score("one", "one", ClearType.CLEAR, RankType.A);
        PlaylistLampScoreSnapshot snapshot = CreateScoreSnapshot(ActiveScoreSource.Beatoraja, score);
        PlaylistLampEntrySnapshot[] entries = Enumerable.Range(0, 205)
            .Select(index => Entry("folder", "chart-" + index, true, sha256: index == 0 ? "one" : "other-" + index))
            .ToArray();
        PlaylistLampAggregationResult result = Aggregate("205", ["folder"], entries, snapshot);
        PlaylistLampSegment globalNormal = result.ClearSegments.Single(segment => segment.ClearCategory == PlaylistLampClearCategory.NORMAL);
        PlaylistLampSegment normal = result.FolderRows[0].ClearSegments.Single(segment => segment.ClearCategory == PlaylistLampClearCategory.NORMAL);
        PlaylistLampSegment failed = result.FolderRows[0].ClearSegments.Single(segment => segment.ClearCategory == PlaylistLampClearCategory.FAILED);

        Assert.AreEqual(205, normal.Denominator);
        Assert.AreEqual(1, normal.Count);
        Assert.AreEqual(100.0 / 205.0, normal.Percentage!.Value, 0.0001);
        Assert.AreEqual(normal.Percentage!.Value, normal.PositiveWidthPercentage!.Value, 0.0001);
        Assert.IsTrue(normal.IsInvokable);
        Assert.AreEqual(normal.Count, globalNormal.Count);
        Assert.IsNull(failed.PositiveWidthPercentage);
        Assert.IsFalse(failed.IsInvokable);
        PlaylistLampSegmentInvocationRequest invocation = normal.CreateInvocationRequest("205");
        Assert.IsNotNull(invocation);
        Assert.AreEqual("205", invocation.PlaylistId);
        Assert.AreEqual("folder", invocation.FolderName);
        Assert.AreEqual(PlaylistLampClearCategory.NORMAL, invocation.ClearCategory);
        Assert.IsNull(failed.CreateInvocationRequest("205"));
    }

    /// <summary>スコア未設定と読取り失敗の両方で所持数を維持し、スコア統計を利用不可としてグラフ操作を禁止する。障害を全件未プレイや0%へ隠す誤りを検出する。</summary>
    [TestMethod]
    public void Aggregate_scoreSourceNoneOrFailedKeepsOwnershipButDoesNotInventNpOrGraphData()
    {
        PlaylistLampEntrySnapshot[] entries = new[]
        {
            Entry("folder", "owned", true, md5: "owned"),
            Entry("folder", "missing", false, md5: "missing")
        };
        // 未設定は情報源なし、失敗は設定済みLR2の読取り障害として同じ利用不可規則を確認する。
        foreach (ScoreTableLoadStatus status in new[] { ScoreTableLoadStatus.NotConfigured, ScoreTableLoadStatus.Failed })
        {
            var snapshot = new PlaylistLampScoreSnapshot(
                status == ScoreTableLoadStatus.Failed ? ActiveScoreSource.Lr2 : ActiveScoreSource.None,
                status,
                7,
                8,
                null,
                failureMessage: status == ScoreTableLoadStatus.Failed ? "load failed" : null);
            PlaylistLampAggregationResult result = Aggregate("degraded", ["folder"], entries, snapshot);

            Assert.AreEqual(2, result.Statistics.TotalCount);
            Assert.AreEqual(1, result.Statistics.OwnedCount);
            Assert.AreEqual(1, result.Statistics.MissingCount);
            Assert.IsFalse(result.ScoreDataAvailable);
            Assert.IsNull(result.Statistics.PlayedCount);
            Assert.IsNull(result.Statistics.UnplayedCount);
            Assert.IsNull(result.Statistics.PlayRate);
            Assert.IsNull(result.Statistics.ClearRate);
            Assert.IsFalse(result.IsSegmentInvocationEnabled);
            Assert.AreEqual(0, result.ClearSegments.Sum(segment => segment.Count));
            Assert.IsFalse(result.ClearSegments.Any(segment => segment.IsInvokable));
        }
    }

    /// <summary>エントリが空でも実名[NO SONG]を含む通常フォルダの順と0件行を維持し、割合を利用不可にする。名前による空行の消失やゼロ分母を0%と扱う誤りを検出する。</summary>
    [TestMethod]
    public void Aggregate_emptyPlaylistPreservesOrdinaryFoldersAndLeavesRatesUnavailable()
    {
        PlaylistLampScoreSnapshot snapshot = CreateScoreSnapshot(ActiveScoreSource.Lr2);
        PlaylistLampAggregationResult result = Aggregate("empty", ["first", "[NO SONG]"], [], snapshot);

        Assert.AreEqual(PlaylistLampViewerState.Empty, result.State);
        CollectionAssert.AreEqual(new[] { "first", "[NO SONG]" }, result.FolderRows.Select(row => row.FolderName).ToArray());
        Assert.AreEqual(0, result.Statistics.TotalCount);
        Assert.IsTrue(result.FolderRows.All(row => row.Count == 0));
        Assert.IsNull(result.Statistics.OwnershipRate);
        Assert.IsNull(result.Statistics.PlayRate);
        Assert.IsNull(result.Statistics.AverageExRate);
        Assert.IsNull(result.Statistics.ClearRate);
        Assert.IsTrue(result.ClearSegments.All(segment => segment.Count == 0 && segment.Percentage == null));
    }

    private static PlaylistLampAggregationResult Aggregate(
        string playlistId,
        IEnumerable<string> folders,
        IEnumerable<PlaylistLampEntrySnapshot> entries,
        PlaylistLampScoreSnapshot scoreSnapshot)
    {
        return new PlaylistLampAggregationService().Aggregate(new PlaylistLampAggregationRequest(
            playlistId,
            folders,
            entries,
            scoreSnapshot,
            PlaylistUpdatedAt));
    }

    private static PlaylistLampEntrySnapshot Entry(
        string folder,
        string identity,
        bool owned,
        string? md5 = null,
        string? sha256 = null,
        bool isRemoved = false,
        bool isDummy = false,
        string? resolvedMd5 = null,
        string? resolvedSha256 = null,
        string? chartInfoSha256 = null)
    {
        return new PlaylistLampEntrySnapshot(
            folder,
            identity,
            owned,
            md5,
            sha256,
            owned ? "C:/charts/" + identity + ".bms" : null,
            resolvedMd5,
            resolvedSha256,
            isRemoved,
            isDummy,
            chartInfoSha256);
    }

    private static PlaylistLampScore Score(
        string hash,
        string sha256,
        ClearType clear,
        RankType rank,
        int perfect = 0,
        int totalNotes = 100)
    {
        return new PlaylistLampScore(hash, sha256, clear, rank, perfect, 0, totalNotes);
    }

    private static PlaylistLampScoreSnapshot CreateScoreSnapshot(
        ActiveScoreSource source,
        params PlaylistLampScore[] scores)
    {
        var byHash = new Dictionary<string, PlaylistLampScore>(StringComparer.OrdinalIgnoreCase);
        var bySha256 = new Dictionary<string, PlaylistLampScore>(StringComparer.OrdinalIgnoreCase);
        foreach (PlaylistLampScore score in scores ?? [])
        {
            if (!string.IsNullOrWhiteSpace(score.Hash))
            {
                byHash[score.Hash] = score;
            }
            if (!string.IsNullOrWhiteSpace(score.Sha256))
            {
                bySha256[score.Sha256] = score;
            }
        }
        return new PlaylistLampScoreSnapshot(
            source,
            ScoreTableLoadStatus.Loaded,
            1,
            1,
            ScoreUpdatedAt,
            byHash,
            bySha256);
    }

    private static int Count(IEnumerable<PlaylistLampSegment> segments, PlaylistLampClearCategory category)
    {
        return segments.Single(segment => segment.ClearCategory == category).Count;
    }

    private static int Count(IEnumerable<PlaylistLampSegment> segments, PlaylistLampRankCategory category)
    {
        return segments.Single(segment => segment.RankCategory == category).Count;
    }

}
