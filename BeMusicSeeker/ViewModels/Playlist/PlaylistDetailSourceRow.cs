using System;
using System.Globalization;
using System.Linq;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;

namespace BeMusicSeeker.ViewModels;

/// <summary>
/// プレイリスト詳細の行の本体候補の判定です。値の順が <c>BASE</c> 列の並べ替えの順（昇順で Available、None、Owned）になります。
/// </summary>
internal enum PlaylistBaseCandidateState
{
    /// <summary>未所持で、本体フォルダを所持していると推定できる候補が一件以上あります。</summary>
    Available = 0,
    /// <summary>未所持で、候補がありません（題名の比較キーが空の項目、未構築の索引を含む）。</summary>
    None = 1,
    /// <summary>所持しています。</summary>
    Owned = 2
}

/// <summary>
/// プレイリスト詳細表示の source snapshot 1 行分を表します。
/// keyword/mode/sort 用の軽量な元データとして保持し、UI へは <see cref="PlaylistDetailRow"/> を生成して渡します。
/// </summary>
internal sealed class PlaylistDetailSourceRow
{

    /// <summary>
    /// プレイリストエントリ本体です。
    /// </summary>
    internal BMSTableEntry Entry { get; }

    private readonly ChartFile resolvedChartSnapshot;
    private readonly ResourceHealthWarningProjection resourceHealthProjection;
    private readonly bool hasResourceHealthProjection;

    /// <summary>reader または確定結果から受け取った entry 値です。Entry は識別にだけ使います。</summary>
    internal PlaylistEntryValue EntryValue { get; private set; }
    /// <summary>表 owner が確定した基準順です。</summary>
    internal long EntryOrder { get; private set; }
    /// <summary>投影前の所持 current です。</summary>
    internal ChartFile OwnedCurrent => resolvedChartSnapshot;
    /// <summary>候補再解決の依存キーです。MD5 がある場合は SHA-256 へ広げません。</summary>
    internal PlaylistEntryLookupKey LookupKey => !string.IsNullOrWhiteSpace(EntryValue.Md5)
        ? new(PlaylistEntryLookupKeyKind.Md5, EntryValue.Md5)
        : new(PlaylistEntryLookupKeyKind.Sha256, EntryValue.Sha256);

    /// <summary>この所属行の表示と検索に共通する現在成績です。</summary>
    internal ChartScoreSnapshot ScoreSnapshot => Chart?.Score ?? ChartScoreSnapshot.MissingChart;

    /// <summary>
    /// 実体譜面を所持しているかどうかです。
    /// </summary>
    internal bool IsOwned => HasOwnedChart(Chart);

    internal string Title { get; }

    internal string Artist { get; }

    internal string genre => FirstNonEmpty(Chart?.Genre);

    internal int? mode => Chart?.Mode;

    internal string tag => Chart?.Tag ?? string.Empty;

    internal Uri Url => EntryValue.EffectiveUrl;

    internal Uri Url_diff => EntryValue.EffectiveUrlDiff;

    internal string name_diff => EntryValue.NameDiff ?? string.Empty;

    internal bool HasZeroNoteMismatchWarning => Chart?.Warnings?.Any(warning => warning.Kind == ChartWarningKind.ZeroNoteMismatch) ?? false;

    internal bool HasHighlightedWarning => ChartWarningProjectionFormatter.HasHighlightedWarning(Chart, resourceHealthProjection, hasResourceHealthProjection);

    internal string DisplayWarning => ChartWarningProjectionFormatter.BuildDisplayText(Chart, resourceHealthProjection, hasResourceHealthProjection);

    internal string WarningDigestText => ChartWarningProjectionFormatter.BuildDigestText(Chart, resourceHealthProjection, hasResourceHealthProjection);

    internal string WarningTooltipText => ChartWarningProjectionFormatter.BuildTooltipText(Chart, resourceHealthProjection, hasResourceHealthProjection);

    internal string comment => EntryValue.Comment ?? string.Empty;

    internal string memo => EntryValue.Memo ?? string.Empty;

    /// <summary>所属項目の追加日時（<c>adddate</c>）です。保存値をそのまま返し、並べ替えは秒未満も含めて比べます。</summary>
    internal DateTime AddDate => EntryValue.AddDate;

    internal string hash { get; }

    internal string sha256 { get; private set; }

    internal string Folder { get; }

    internal string path { get; }

    internal string instl_dst => Chart?.InstallDestination ?? string.Empty;

    internal string InstallDestinationTitle => Chart?.InstallDestinationTitle ?? string.Empty;

    internal string InstallDestinationArtist => Chart?.InstallDestinationArtist ?? string.Empty;

    internal int? WAVHealth => Chart?.WAVHealth;

    internal int? BGAHealth => Chart?.BGAHealth;

    internal int? MovieHealth => Chart?.MovieHealth;

    internal string encoding => Chart?.EncodingName ?? string.Empty;

    internal string RefTablesSymbols { get; private set; }

    internal string RefTablesNames { get; private set; }

    internal ClearType clear => ScoreSnapshot.Clear;

    internal RankType rank => ScoreSnapshot.Rank;

    internal string ClearDisplayText => ScoreDisplayTextFormatter.FormatClear(clear);

    internal string RankDisplayText => ScoreDisplayTextFormatter.FormatRank(rank);

    internal double? rate => ScoreSnapshot.Rate;

    internal double? rateDouble => ScoreSnapshot.RateDouble;

    internal int? score => ScoreSnapshot.Score;

    internal int? totalnotes => ScoreSnapshot.TotalNotes;

    internal int? maxcombo => ScoreSnapshot.MaxCombo;

    internal int? minbp => ScoreSnapshot.MinBp;

    /// <summary>所持の有無に応じた解析ノーツ数と BP から求める、丸め前の割合です。</summary>
    internal double? BpRatio => ScoreSnapshot.GetBpRatio(ChartInfo?.notes);

    internal string rankingString => ScoreSnapshot.RankingString;

    internal DateTime? rankingLastupdate => ScoreSnapshot.RankingLastUpdate;

    internal string lr2_bmsid => EntryValue.Lr2BmsId ?? string.Empty;

    internal double? EntryLevelSortKey => EntryValue.Level;

    internal string Level { get; private set; }

    internal ChartFile Chart { get; private set; }

    internal BeMusicSeeker.Models.ChartDetails EntryChartInfo { get; private set; }

    internal BeMusicSeeker.Models.ChartDetails ChartInfo => Chart?.ChartInfo ?? EntryChartInfo;

    internal bool HasEntryChartInfoDependency => resolvedChartSnapshot == null
        || string.IsNullOrWhiteSpace(resolvedChartSnapshot.Path);

    private ChartInfoDisplaySnapshot ChartInfoDisplay => new(ChartInfo);

    internal string ChartLevelText => ChartInfoDisplay.ChartLevelText;

    internal double? ChartLevelSortKey => ChartInfoDisplay.ChartLevelSortKey;

    internal bool ChartLevelUndefined => ChartInfoDisplay.ChartLevelUndefined;

    internal string ChartDifficultyText => ChartInfoDisplay.ChartDifficultyText;

    internal int? ChartDifficultySortKey => ChartInfoDisplay.ChartDifficultySortKey;

    internal string ChartDifficultyColorKey => ChartInfoDisplay.ChartDifficultyColorKey;

    internal bool ChartDifficultyUndefined => ChartInfoDisplay.ChartDifficultyUndefined;

    internal string ChartMainBpmText => ChartInfoDisplay.ChartMainBpmText;

    internal double? ChartMainBpmSortKey => ChartInfoDisplay.ChartMainBpmSortKey;

    internal string ChartMaxBpmText => ChartInfoDisplay.ChartMaxBpmText;

    internal double? ChartMaxBpmSortKey => ChartInfoDisplay.ChartMaxBpmSortKey;

    internal string ChartMinBpmText => ChartInfoDisplay.ChartMinBpmText;

    internal double? ChartMinBpmSortKey => ChartInfoDisplay.ChartMinBpmSortKey;

    internal string ChartDurationText => ChartInfoDisplay.ChartDurationText;

    internal int? ChartDurationSortKey => ChartInfoDisplay.ChartDurationSortKey;

    internal string ChartJudgeText => ChartInfoDisplay.ChartJudgeText;

    internal int? ChartJudgeSortKey => ChartInfoDisplay.ChartJudgeSortKey;

    internal string ChartJudgeColorKey => ChartInfoDisplay.ChartJudgeColorKey;

    internal string ChartJudgePercentText => ChartInfoDisplay.ChartJudgePercentText;

    internal string ChartFeatureText => ChartInfoDisplay.ChartFeatureText;

    internal int? ChartFeatureSortKey => ChartInfoDisplay.ChartFeatureSortKey;

    internal int? ChartNotes => ChartInfoDisplay.ChartNotes;

    internal int? ChartLongNotes => ChartInfoDisplay.ChartLongNotes;

    internal int? ChartScratchNotes => ChartInfoDisplay.ChartScratchNotes;

    internal string ChartTotalText => ChartInfoDisplay.ChartTotalText;

    internal double? ChartTotalSortKey => ChartInfoDisplay.ChartTotalSortKey;

    internal bool ChartTotalUndefined => ChartInfoDisplay.ChartTotalUndefined;

    internal string ChartTotalPerNoteText => ChartInfoDisplay.ChartTotalPerNoteText;

    internal double? ChartTotalPerNoteSortKey => ChartInfoDisplay.ChartTotalPerNoteSortKey;

    internal string ChartDensityText => ChartInfoDisplay.ChartDensityText;

    internal double? ChartDensitySortKey => ChartInfoDisplay.ChartDensitySortKey;

    internal string ChartPeakDensityText => ChartInfoDisplay.ChartPeakDensityText;

    internal double? ChartPeakDensitySortKey => ChartInfoDisplay.ChartPeakDensitySortKey;

    internal string ChartEndDensityText => ChartInfoDisplay.ChartEndDensityText;

    internal double? ChartEndDensitySortKey => ChartInfoDisplay.ChartEndDensitySortKey;

    internal int? ChartSoflanCount => ChartInfoDisplay.ChartSoflanCount;

    /// <summary>
    /// 捕捉したentry、所持譜面、成績と参照から詳細の元行を作ります。提供関数は作成中に一度だけ読み、行は保持しません。
    /// 約10万行を一度に作るため、作成後の複製で値を足さず、ここで全て確定します。譜面と項目の値から求まる列は写しを持ちません。
    /// </summary>
    /// <param name="referenceInput">参照表示を引く共有の捕捉値。指定すると <paramref name="playlistReferenceDisplayProvider"/> より優先します。</param>
    /// <param name="resourceHealthProjection">専門の管理主体から捕捉した警告。null なら譜面が持つ警告だけを使います。</param>
    internal PlaylistDetailSourceRow(
        BMSTableEntry entry,
        ChartFile resolvedChart,
        ChartScoreSnapshot scoreSnapshot = null,
        BeMusicSeeker.Models.ChartDetails entryChartInfo = null,
        Func<ChartFile, PlaylistReferenceDisplay> playlistReferenceDisplayProvider = null,
        Func<ChartFile, bool, ChartFileTransientState> chartTransientStateProvider = null,
        Func<ChartFile, BeMusicSeeker.Models.ChartDetails> chartInfoProjectionProvider = null,
        LibraryChartRef resolvedChartRef = null,
        PlaylistEntryValue entryValue = null,
        long entryOrder = 0,
        ChartListReferenceInput referenceInput = null,
        ResourceHealthWarningProjection resourceHealthProjection = null)
    {
        Entry = entry ?? throw new ArgumentNullException(nameof(entry));
        resolvedChartSnapshot = resolvedChart;
        EntryValue = entryValue ?? entry.CaptureValue();
        EntryOrder = entryOrder;
        EntryChartInfo = entryChartInfo;
        this.resourceHealthProjection = resourceHealthProjection;
        hasResourceHealthProjection = resourceHealthProjection != null;
        ChartFile chart = resolvedChart == null
            ? CreateEntryChartFile(scoreSnapshot)
            : CreateOwnedChartFile(resolvedChart, chartInfoProjectionProvider?.Invoke(resolvedChart), scoreSnapshot, chartTransientStateProvider);
        Chart = chart;
        Title = FirstNonEmpty(chart?.Title, EntryValue.Title);
        Artist = FirstNonEmpty(chart?.Artist, EntryValue.Artist);
        hash = FirstNonEmpty(chart?.Md5, EntryValue.Md5);
        sha256 = FirstNonEmpty(chart?.Sha256, EntryValue.Sha256, entryChartInfo?.sha256);
        Folder = FirstNonEmpty(EntryValue.Folder, chart?.Folder);
        path = FirstNonEmpty(chart?.Path);
        PlaylistReferenceDisplay playlistReferenceDisplay = referenceInput != null
            ? referenceInput.Resolve(hash, sha256)
            : playlistReferenceDisplayProvider?.Invoke(Chart) ?? PlaylistReferenceDisplay.Empty;
        RefTablesSymbols = playlistReferenceDisplay.Symbols;
        RefTablesNames = playlistReferenceDisplay.Names;
        Level = EntryValue.Level?.ToString("R", CultureInfo.InvariantCulture) ?? Chart?.LevelText ?? string.Empty;
        BaseCandidateState = IsOwned ? PlaylistBaseCandidateState.Owned : PlaylistBaseCandidateState.None;
    }

    /// <summary>
    /// 本体候補の判定です。表示・並べ替え・絞込みはこの値だけを読み、索引へ問い合わせません。
    /// 作成直後は所持なら <see cref="PlaylistBaseCandidateState.Owned"/>、未所持なら <see cref="PlaylistBaseCandidateState.None"/> で、
    /// 索引に照らした値は <see cref="WithBaseCandidate"/> と <see cref="WithBaseCandidateIndex"/> が与えます。複製は判定と比較キーを引き継ぎます。
    /// </summary>
    internal PlaylistBaseCandidateState BaseCandidateState { get; private set; }

    /// <summary>
    /// 項目側の本体候補の比較キー（正規化した題名・作者）です。未所持で題名キーが空でない行だけが持ちます。
    /// 元行を作るときに一度だけ作り、複製・照合・メニュー・ツールチップでは正規化せずにこの値を使います。
    /// </summary>
    internal (string Title, string Artist)? BaseCandidateKey { get; private set; }

    /// <summary>比較キーと、その索引に照らした判定を持つ複製を返します。元行を作った直後に一度だけ使います。</summary>
    /// <param name="key">項目側の比較キー。所持行や題名キーが空の項目では null。</param>
    /// <param name="index">判定に使う索引。null（未構築）なら未所持行は <see cref="PlaylistBaseCandidateState.None"/> です。</param>
    internal PlaylistDetailSourceRow WithBaseCandidate((string Title, string Artist)? key, CatalogBaseCandidateIndex index)
    {
        var copy = (PlaylistDetailSourceRow)MemberwiseClone();
        copy.BaseCandidateKey = IsOwned ? null : key;
        copy.BaseCandidateState = copy.ResolveBaseCandidateState(index);
        return copy;
    }

    /// <summary>指定した索引に照らした判定を、複製を作らずに返します。所持行は索引によらず <see cref="PlaylistBaseCandidateState.Owned"/> です。</summary>
    internal PlaylistBaseCandidateState ResolveBaseCandidateState(CatalogBaseCandidateIndex index)
    {
        if (IsOwned) { return PlaylistBaseCandidateState.Owned; }
        return index != null && BaseCandidateKey is (string title, string artist) && index.HasAny(title, artist)
            ? PlaylistBaseCandidateState.Available
            : PlaylistBaseCandidateState.None;
    }

    /// <summary>指定した索引に照らして判定を引き直します。判定が変わらなければ自身を返し、変わるときだけ複製します。正規化はしません。</summary>
    internal PlaylistDetailSourceRow WithBaseCandidateIndex(CatalogBaseCandidateIndex index)
    {
        PlaylistBaseCandidateState state = ResolveBaseCandidateState(index);
        if (state == BaseCandidateState) { return this; }
        var copy = (PlaylistDetailSourceRow)MemberwiseClone();
        copy.BaseCandidateState = state;
        return copy;
    }

    /// <summary>行が持つ比較キーで、現在の索引から本体候補を最大5件返します。所持行・比較キーのない行・読取り口のない行では空です。</summary>
    internal System.Collections.Generic.IReadOnlyList<BaseCandidate> FindBaseCandidates()
        => !IsOwned && BaseCandidateKey is (string title, string artist) && BaseCandidateProvider != null
            ? BaseCandidateProvider(title, artist)
            : [];

    private bool SetEntryChartInfo(BeMusicSeeker.Models.ChartDetails chartInfo)
    {
        if (!HasEntryChartInfoDependency || ReferenceEquals(EntryChartInfo, chartInfo))
        {
            return false;
        }
        EntryChartInfo = chartInfo;
        if (string.IsNullOrWhiteSpace(sha256) && !string.IsNullOrWhiteSpace(chartInfo?.sha256))
        {
            sha256 = chartInfo.sha256;
        }
        Chart = ChartFileProjection.WithChartInfo(Chart, chartInfo);
        return true;
    }

    /// <summary>同じentryの確定編集属性だけを置換し、遅延中の所持・参照投影を保持します。lookupや所属を変更する差分には使いません。</summary>
    internal PlaylistDetailSourceRow WithEditedValues(PlaylistEntryValue value)
    {
        var copy = (PlaylistDetailSourceRow)MemberwiseClone();
        copy.EntryValue = EntryValue with
        {
            Level = value.Level,
            Url = value.Url,
            UrlDiff = value.UrlDiff,
            EffectiveUrl = value.EffectiveUrl,
            EffectiveUrlDiff = value.EffectiveUrlDiff,
            Comment = value.Comment,
            Memo = value.Memo
        };
        if (resolvedChartSnapshot == null) { copy.Chart = copy.CreateEntryChartFile(ScoreSnapshot); }
        copy.Level = value.Level?.ToString("R", CultureInfo.InvariantCulture) ?? copy.Chart?.LevelText ?? string.Empty;
        return copy;
    }

    /// <summary>確定編集属性だけが現在の入力へ反映済みかを比較し、同値保存で不要な投影を繰り返しません。</summary>
    internal bool HasEditedValues(PlaylistEntryValue value)
        => EntryValue.Level == value.Level && Equals(EntryValue.Url, value.Url) && Equals(EntryValue.UrlDiff, value.UrlDiff)
            && Equals(EntryValue.EffectiveUrl, value.EffectiveUrl) && Equals(EntryValue.EffectiveUrlDiff, value.EffectiveUrlDiff)
            && EntryValue.Comment == value.Comment && EntryValue.Memo == value.Memo;

    internal PlaylistDetailSourceRow WithEntryChartInfo(BeMusicSeeker.Models.ChartDetails chartInfo)
    {
        var copy = (PlaylistDetailSourceRow)MemberwiseClone();
        copy.SetEntryChartInfo(chartInfo);
        return copy;
    }

    /// <summary>同じ捕捉入力の参照表示だけを置換し、検索・並べ替えへ渡します。</summary>
    internal PlaylistDetailSourceRow WithReferenceDisplay(ChartListReferenceInput input)
    {
        PlaylistReferenceDisplay display = input.Resolve(hash, sha256);
        var next = (PlaylistDetailSourceRow)MemberwiseClone();
        next.RefTablesSymbols = display.Symbols;
        next.RefTablesNames = display.Names;
        return next;
    }

    /// <summary>
    /// 譜面詳細と、解決したキーで照合済みの個人成績・順位を、一つの元行の差替えで更新します。
    /// </summary>
    /// <param name="chartInfo">更新された entry chart_info。</param>
    /// <param name="scoreSnapshot">現在の個人成績と順位。null は記録なしとして採用し、コピー元の旧スコアを消去します。</param>
    /// <returns>更新後の source row。</returns>
    internal PlaylistDetailSourceRow WithEntryChartInfoAndScore(
        BeMusicSeeker.Models.ChartDetails chartInfo,
        ChartScoreSnapshot scoreSnapshot)
    {
        var copy = (PlaylistDetailSourceRow)MemberwiseClone();
        copy.SetEntryChartInfo(chartInfo);
        copy.Chart = ChartFileProjection.WithScore(copy.Chart, scoreSnapshot ?? ChartScoreSnapshot.NoScore(copy.Chart?.Path));
        return copy;
    }

    /// <summary>表示行生成時にstatus読取りへ渡す、現在の再生状態のdelegateです。</summary>
    internal Func<ChartFile, ChartFileStatus> PlaybackStatusProvider { get; set; }

    /// <summary>メニューとツールチップが候補を引く、現在の索引の読取り口です。題名・作者の比較キーから所持フォルダを返します。判定の算出には使いません。</summary>
    internal Func<string, string, System.Collections.Generic.IReadOnlyList<BaseCandidate>> BaseCandidateProvider { get; set; }

    /// <summary>UI表示用の行を生成し、再生状態へ接続します。</summary>
    internal PlaylistDetailRow CreateViewRow()
    {
        var row = new PlaylistDetailRow(this);
        row.SetPlaybackStatusProvider(PlaybackStatusProvider);
        return row;
    }

    /// <summary>所持譜面へ、現在の譜面情報と成績を一回の複製で重ね、一時状態があるときだけさらに重ねます。</summary>
    private static ChartFile CreateOwnedChartFile(ChartFile source, BeMusicSeeker.Models.ChartDetails chartInfo, ChartScoreSnapshot score,
        Func<ChartFile, bool, ChartFileTransientState> transientStateProvider)
    {
        ChartFile chart = ChartFileProjection.WithChartInfoAndScore(source, chartInfo ?? source.ChartInfo, score ?? source.Score);
        return ChartFileProjection.WithTransientState(chart, transientStateProvider?.Invoke(chart, true));
    }

    /// <summary>未所持の項目の値から、表示用の譜面を作ります。</summary>
    private ChartFile CreateEntryChartFile(ChartScoreSnapshot score)
    {
        ChartFile chart = ChartFileProjection.FromBmsMetadata(
            path,
            FirstNonEmpty(hash, EntryValue?.Md5),
            FirstNonEmpty(sha256, EntryValue?.Sha256, EntryChartInfo?.sha256),
            FirstNonEmpty(Title, EntryValue?.Title),
            FirstNonEmpty(Artist, EntryValue?.Artist),
            string.Empty,
            FirstNonEmpty(Folder, EntryValue?.Folder),
            string.Empty,
            EntryValue?.Level,
            null,
            EntryChartInfo);
        return ChartFileProjection.WithChartInfoAndScore(chart, EntryChartInfo, score ?? chart.Score);
    }

    /// <summary>詳細と表一括取得で共通の所持判定を行います。</summary>
    internal static bool HasOwnedChart(ChartFile chart)
    {
        return !string.IsNullOrWhiteSpace(chart?.Path)
            && !string.IsNullOrWhiteSpace(chart?.Md5);
    }

    private static string FirstNonEmpty(params ReadOnlySpan<string> candidates)
    {
        foreach (string candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate))
            {
                return candidate;
            }
        }
        return string.Empty;
    }
}
