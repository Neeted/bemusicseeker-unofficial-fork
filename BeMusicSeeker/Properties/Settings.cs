using System;
using System.CodeDom.Compiler;
using System.Configuration;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.Models.Utils;
using Ribbit.BMS;
using Ribbit.Media;
using Ribbit.Media.Audio;
using Ribbit.Windows;

namespace BeMusicSeeker.Properties;

[CompilerGenerated]
[GeneratedCode("Microsoft.VisualStudio.Editors.SettingsDesigner.SettingsSingleFileGenerator", "15.3.0.0")]
[SettingsProvider(typeof(PortableSettingsProvider))]
internal sealed class Settings : ApplicationSettingsBase
{
    /// <summary>この確定設定が所有する通常項目の保存と失敗通知です。</summary>
    internal DeferredSettingsWriter Deferred { get; }

    /// <summary>通常項目だけの組を実行中の値に採用して遅延保存に渡します。同期確定が必要な組は同じ保存境界を保ちます。</summary>
    internal void Apply(params (string Name, object Value)[] changes)
    {
        if (!changes.All(change => IsDeferredSetting(change.Name)))
        {
            Commit(changes);
            return;
        }

        (string Name, object Value)[] selected = changes.Where(change => !Equals(this[change.Name], change.Value)).ToArray();
        if (selected.Length == 0) { return; }
        Publish(selected);
        Deferred.MarkChanged(selected.Select(change => change.Name));
    }

    /// <summary>画面が変更した可変列を次回の保存に含めます。保存開始時に画面上で現在の列を捕捉します。</summary>
    internal void MarkColumnChanged(string name)
    {
        Type type = Properties[name].PropertyType;
        if (type != typeof(CustomTableColumnSettings) && type != typeof(PlaylistSummaryColumnSettings))
        {
            throw new ArgumentException("列設定の名前が必要です。", nameof(name));
        }
        Deferred.MarkChanged([name]);
    }

    private Action CaptureDeferredWrite(string[] names)
    {
        var provider = (PortableSettingsProvider)Properties[names[0]].Provider;
        return provider.CapturePatch(names.Select(name => new SettingsPropertyValue(Properties[name])
        {
            PropertyValue = this[name]
        }));
    }

    private static bool IsDeferredSetting(string name)
        => name is nameof(StartupSortCachePrewarmPriority)
            or nameof(TableListURL)
            or nameof(EnablePlaylistUrlCompletion)
            or nameof(OverwritePlaylistUrlsWithCompletion)
            or nameof(EnableStellaFullPlaylistUrlCompletion)
            or nameof(PlaylistMd5UrlMappingTsvUri)
            or nameof(PlaylistDefaultIgnoreFolderOutput)
            or nameof(uBMplayVolume)
            or nameof(InternalPlayerKeyVolume)
            or nameof(InternalPlayerBgmVolume)
            or nameof(InternalPlayerLinkSpeedAndPitch)
            or nameof(StandardCustomTableColumnSettings)
            or nameof(UnregisteredCustomTableColumnSettings)
            or nameof(ZeroNoteCustomTableColumnSettings)
            or nameof(PlaylistCustomTableColumnSettings)
            or nameof(FullScanCustomTableColumnSettings)
            or nameof(DuplicateCustomTableColumnSettings)
            or nameof(EncodingCustomTableColumnSettings)
            or nameof(InstallCustomTableColumnSettings)
            or nameof(ChartInfoParseErrorCustomTableColumnSettings)
            or nameof(PlayHistoryCustomTableColumnSettings)
            or nameof(LR2bodyResolution)
            or nameof(IsSaveLR2bodyWindowPosition)
            or nameof(PlayerPanelExpandedView)
            or nameof(AutoTogglePlayerPanel)
            or nameof(UseExternalPanelImage)
            or nameof(AppearanceTheme)
            or nameof(AppearanceFontFamily)
            or nameof(CustomTableFontFamily)
            or nameof(CustomTableFontSize)
            or nameof(CustomTableRowHeight)
            or nameof(CustomTableHeaderHeight)
            or nameof(StagefilePath)
            or nameof(UseOnlyShiftJISChars)
            or nameof(FolderNameFormat)
            or nameof(ShowRecommUpdatedMsg)
            or nameof(ScanBmsFilesOnStartup)
            or nameof(SkipInitPlaylistLoad)
            or nameof(PlaylistSummaryColumnsSettings)
            or nameof(StartupSelectInstallPending)
            or nameof(UpdateLr2IrRankingCacheOnStartup)
            or nameof(Encoder)
            or nameof(EncoderSampleRate)
            or nameof(EncoderFormat)
            or nameof(EncoderNormalization)
            or nameof(EncoderQuality)
            or nameof(EncoderAmplifier)
            or nameof(EncodeFileNameFormat)
            or nameof(PlayerDriver)
            or nameof(PlayerDevice)
            or nameof(PlayerSampleRate)
            or nameof(PlayerFormat)
            or nameof(PlayerBufferSize)
            or nameof(PlayerResamplingQuality)
            or nameof(InternalBmsPlaybackTimingMode)
            or nameof(PlayerMixerThreadCount)
            or nameof(PlayerDeviceName)
            or nameof(PlayerWASAPIParam)
            or nameof(Lang)
            or nameof(LangDisplayName)
            or nameof(PendingInstallEstimateMaxParallelPackages)
            or nameof(KeywordSearchFavorites)
            or nameof(PlaylistSummaryKeywordSearchFavorites)
            or nameof(PlaybackViewerPreferencesJson)
            or nameof(BmsCollectionConcurrency)
            or nameof(BmsCollectionSources)
            or nameof(ExternalTableSyncMaxConcurrency)
            or nameof(UrlDownloadMaxFileSizeMiB)
            or nameof(UrlDownloadPageLimitMiB)
            or nameof(UrlDownloadIdleTimeoutSeconds)
            or nameof(PlaylistUrlImportConcurrency)
            or nameof(UrlDownloadHostConcurrency)
            or nameof(BmsSearchRequestIntervalMilliseconds)
            or nameof(ExternalTableRequestTimeoutSeconds)
            or nameof(ExternalTableHtmlLimitMiB)
            or nameof(ExternalTableJsonLimitMiB);

    private static bool IsSessionSetting(string name)
        => name is nameof(AssemblyVersion)
            or nameof(FolderSkipPlayMode)
            or nameof(RepeatPlayMode)
            or nameof(SinglePlayMode)
            or nameof(WindowPlacement)
            or nameof(TreeViewWidth)
            or nameof(LR2bodyWindowPlacement)
            or nameof(PlayerPanelState)
            or nameof(KeywordSearchHistory)
            or nameof(PlaylistSummaryKeywordSearchHistory)
            or nameof(PlayHistorySelectedDisplayTargetIdentity);

    /// <summary>指定した項目だけを保存し、全保存の成功後に確定値を公開します。未確定入力はこのオブジェクトへ置きません。</summary>
    internal void Commit(params (string Name, object Value)[] changes)
    {
        SettingsPropertyValueCollection selected = [];
        foreach ((string name, object value) in changes)
        {
            if (!Equals(this[name], value))
            {
                selected.Add(new SettingsPropertyValue(Properties[name]) { PropertyValue = value });
            }
        }
        if (selected.Count == 0) { return; }
        Properties[selected.Cast<SettingsPropertyValue>().First().Name].Provider.SetPropertyValues(Context, selected);
        Publish(selected.Cast<SettingsPropertyValue>().Select(item => (item.Name, item.PropertyValue)).ToArray());
    }

    /// <summary>二媒体の保存担当が、対象項目を確定readerへ公開せず保存します。保存済み事実の所有と公開時機は呼出元が担当します。</summary>
    internal void Persist(params (string Name, object Value)[] changes)
    {
        if (changes.Length == 0) { return; }
        SettingsPropertyValueCollection selected = [];
        foreach ((string name, object value) in changes)
        { selected.Add(new SettingsPropertyValue(Properties[name]) { PropertyValue = value }); }
        Properties[changes[0].Name].Provider.SetPropertyValues(Context, selected);
    }

    /// <summary>指定した文字列項目の現在の保存値だけをproviderの保存区間内で変換します。公開readerの値は保存の代用にしません。</summary>
    internal void PersistTransformedStrings(Func<string, string, string> transform, params string[] names)
    {
        if (names.Length == 0) { return; }
        SettingsPropertyCollection selected = new();
        foreach (string name in names) { selected.Add(Properties[name]); }
        var provider = (PortableSettingsProvider)Properties[names[0]].Provider;
        provider.TransformPropertyValues(selected, transform);
    }

    /// <summary>必要な媒体が全部保存された後、対象だけを確定readerへ公開します。媒体の再読込みは行いません。</summary>
    internal void Publish(params (string Name, object Value)[] changes)
    {
        foreach ((string name, object value) in changes)
        {
            this[name] = value;
            PropertyValues[name].IsDirty = false;
        }
    }

    /// <summary>画面外で変更した項目だけを保存し、別のwrapperが保存した無関係な値を上書きしません。</summary>
    public override void Save() => SaveDirtySettings(sessionOnly: false);

    /// <summary>終了時に、履歴や画面位置などの状態項目のうち変更済みの値だけを保存します。</summary>
    internal void SaveSessionState() => SaveDirtySettings(sessionOnly: true);

    private void SaveDirtySettings(bool sessionOnly)
    {
        var saving = new System.ComponentModel.CancelEventArgs();
        OnSettingsSaving(this, saving);
        if (saving.Cancel) { return; }
        SettingsPropertyValueCollection selected = [];
        foreach (SettingsPropertyValue item in PropertyValues)
        {
            if (item.IsDirty && (!sessionOnly || IsSessionSetting(item.Name))) { selected.Add(item); }
        }
        if (selected.Count == 0) { return; }
        Properties[selected.Cast<SettingsPropertyValue>().First().Name].Provider.SetPropertyValues(Context, selected);
        foreach (SettingsPropertyValue item in selected) { item.IsDirty = false; }
    }

    internal const double DefaultTreeViewWidth = 250d;

    internal const double MinTreeViewWidth = 160d;

    internal const string DefaultAppearanceTheme = AppThemeService.Light;

    internal const double DefaultCustomTableFontSize = 11d;

    internal const double MinCustomTableFontSize = 8d;

    internal const double MaxCustomTableFontSize = 18d;

    internal const double DefaultCustomTableRowHeight = 19d;

    internal const double MinCustomTableRowHeight = 16d;

    internal const double MaxCustomTableRowHeight = 40d;

    internal const double DefaultCustomTableHeaderHeight = 22d;

    internal const double MinCustomTableHeaderHeight = 18d;

    internal const double MaxCustomTableHeaderHeight = 48d;

    internal const string DefaultTableListUrl = "https://script.google.com/macros/s/AKfycbzaQbcI9UZDcDlSHHl2NHilhmePrNrwxRdOFkmIXsfnbfksKKmAB3V65WZ8jPWU-7E/exec?table=tablelist";

    internal const string LegacyTableListUrl = "http://www.ribbit.xyz/bms/tables/table_info.json";

    private static Settings defaultInstance = (Settings)SettingsBase.Synchronized(new Settings());

    public static Settings Default => defaultInstance;

    /// <summary>次回起動時に準備するソートキャッシュの上限優先度です。0は準備なし、1～3は列定義の優先度を使います。</summary>
    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("1")]
    public int StartupSortCachePrewarmPriority
    {
        get => (int)this[nameof(StartupSortCachePrewarmPriority)];
        set => this[nameof(StartupSortCachePrewarmPriority)] = value;
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("True")]
    public bool OperationModeLR2DB
    {
        get
        {
            return (bool)this["OperationModeLR2DB"];
        }
        set
        {
            this["OperationModeLR2DB"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("")]
    public string LR2RootPath
    {
        get
        {
            return (string)this["LR2RootPath"];
        }
        set
        {
            this["LR2RootPath"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("")]
    public string LR2SongDBPath
    {
        get
        {
            return (string)this["LR2SongDBPath"];
        }
        set
        {
            this["LR2SongDBPath"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("")]
    public string LR2ConfigXmlPath
    {
        get
        {
            return (string)this["LR2ConfigXmlPath"];
        }
        set
        {
            this["LR2ConfigXmlPath"] = value;
        }
    }

    /// <summary>通常成績とプレイログの取得元。利用開始前に選択し、新規の設定ではLR2を使用します。</summary>
    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue(nameof(ActiveScoreSource.Lr2))]
    public ActiveScoreSource ScoreSource
    {
        get => (ActiveScoreSource)this[nameof(ScoreSource)];
        set
        {
            if (value is not (ActiveScoreSource.Lr2 or ActiveScoreSource.Beatoraja or ActiveScoreSource.Bmz)) { throw new ArgumentOutOfRangeException(nameof(value)); }
            this[nameof(ScoreSource)] = value;
        }
    }

    /// <summary>成績の取得に使う、利用者が確定したBMZ Playerのデータフォルダです。</summary>
    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("")]
    public string BmzDataDirectory
    {
        get => (string)this[nameof(BmzDataDirectory)];
        set => this[nameof(BmzDataDirectory)] = value;
    }

    /// <summary>データフォルダの中で利用者が確定したBMZ PlayerのプロファイルIDです。</summary>
    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("")]
    public string BmzProfileId
    {
        get => (string)this[nameof(BmzProfileId)];
        set => this[nameof(BmzProfileId)] = value;
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("")]
    public string BeatorajaRootPath
    {
        get
        {
            return (string)this["BeatorajaRootPath"];
        }
        set
        {
            this["BeatorajaRootPath"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("")]
    public string BeatorajaPlayerId
    {
        get
        {
            return (string)this["BeatorajaPlayerId"];
        }
        set
        {
            this["BeatorajaPlayerId"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("True")]
    public bool RegisterBeatorajaBmtUrls
    {
        get
        {
            return (bool)this["RegisterBeatorajaBmtUrls"];
        }
        set
        {
            this["RegisterBeatorajaBmtUrls"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("")]
    public string BeatorajaScoreDbPath
    {
        get
        {
            return (string)this["BeatorajaScoreDbPath"];
        }
        set
        {
            this["BeatorajaScoreDbPath"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("False")]
    public bool EnableBeatorajaBmtOutput
    {
        get
        {
            return (bool)this["EnableBeatorajaBmtOutput"];
        }
        set
        {
            this["EnableBeatorajaBmtOutput"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("False")]
    public bool KeepBeatorajaBmtFilesWhenOutputDisabled
    {
        get
        {
            return (bool)this["KeepBeatorajaBmtFilesWhenOutputDisabled"];
        }
        set
        {
            this["KeepBeatorajaBmtFilesWhenOutputDisabled"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("Original")]
    public string BeatorajaBmtHashOutputMode
    {
        get
        {
            return (string)this["BeatorajaBmtHashOutputMode"];
        }
        set
        {
            this["BeatorajaBmtHashOutputMode"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("")]
    public string BeatorajaBmtTablePath
    {
        get
        {
            return (string)this["BeatorajaBmtTablePath"];
        }
        set
        {
            this["BeatorajaBmtTablePath"] = value;
        }
    }

    /// <summary>従来方式では空の、追加外部プレイヤーの選択です。</summary>
    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("")]
    public string ExternalPlaybackPlayer
    {
        get => (string)this[nameof(ExternalPlaybackPlayer)];
        set => this[nameof(ExternalPlaybackPlayer)] = value;
    }

    /// <summary>mBMplayの実行ファイルのパスです。</summary>
    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("")]
    public string MbmplayExecutablePath
    {
        get => (string)this[nameof(MbmplayExecutablePath)];
        set => this[nameof(MbmplayExecutablePath)] = value;
    }

    /// <summary>mBMplayの再生引数テンプレートです。</summary>
    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("{filePath}")]
    public string MbmplayArguments
    {
        get => (string)this[nameof(MbmplayArguments)];
        set => this[nameof(MbmplayArguments)] = value;
    }

    /// <summary>bmson対応版のmBMplayへbmson譜面を渡すかを示します。</summary>
    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("False")]
    public bool MbmplayPlaysBmson
    {
        get => (bool)this[nameof(MbmplayPlaysBmson)];
        set => this[nameof(MbmplayPlaysBmson)] = value;
    }

    /// <summary>任意の外部プレイヤーの実行ファイルのパスです。</summary>
    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("")]
    public string CustomPlaybackExecutablePath
    {
        get => (string)this[nameof(CustomPlaybackExecutablePath)];
        set => this[nameof(CustomPlaybackExecutablePath)] = value;
    }

    /// <summary>任意の外部プレイヤーの再生引数テンプレートです。</summary>
    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("{filePath}")]
    public string CustomPlaybackArguments
    {
        get => (string)this[nameof(CustomPlaybackArguments)];
        set => this[nameof(CustomPlaybackArguments)] = value;
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("")]
    public string uBMplayPath
    {
        get
        {
            return (string)this["uBMplayPath"];
        }
        set
        {
            this["uBMplayPath"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("False")]
    public bool UsePlayeruBMplay
    {
        get
        {
            return (bool)this["UsePlayeruBMplay"];
        }
        set
        {
            this["UsePlayeruBMplay"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("")]
    public string BMSRootPath
    {
        get
        {
            return (string)this["BMSRootPath"];
        }
        set
        {
            this["BMSRootPath"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("")]
    public string StandaloneBmsRootPaths
    {
        get
        {
            return (string)this["StandaloneBmsRootPaths"];
        }
        set
        {
            this["StandaloneBmsRootPaths"] = value;
        }
    }

    /// <summary>関連性がなくても導入先候補に残すフォルダを、改行区切りで保存します。登録の変更は <see cref="BeMusicSeeker.Models.BmsRootRegistrationStore"/> だけが行います。</summary>
    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("")]
    public string SoundSetDirectories
    {
        get
        {
            return (string)this["SoundSetDirectories"];
        }
        set
        {
            this["SoundSetDirectories"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue(DefaultTableListUrl)]
    public Uri TableListURL
    {
        get
        {
            return (Uri)this["TableListURL"];
        }
        set
        {
            this["TableListURL"] = value;
        }
    }

    /// <summary>
    /// プレイリストの URL1/URL2 が空欄または既知のリンク切れサイトのときに、外部マッピングからランタイム補完を試みるかどうかを取得または設定します。
    /// </summary>
    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("True")]
    public bool EnablePlaylistUrlCompletion
    {
        get
        {
            return (bool)this["EnablePlaylistUrlCompletion"];
        }
        set
        {
            this["EnablePlaylistUrlCompletion"] = value;
        }
    }

    /// <summary>
    /// 補完値が見つかった場合に、既存の URL1/URL2 を画面表示上書きして補完値を優先するかどうかを取得または設定します。
    /// </summary>
    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("False")]
    public bool OverwritePlaylistUrlsWithCompletion
    {
        get
        {
            return (bool)this["OverwritePlaylistUrlsWithCompletion"];
        }
        set
        {
            this["OverwritePlaylistUrlsWithCompletion"] = value;
        }
    }

    /// <summary>
    /// Stella Uploader (Full) の URL1/URL2 対応をプレイリスト URL 補完に使うかどうかを取得または設定します。
    /// </summary>
    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("True")]
    public bool EnableStellaFullPlaylistUrlCompletion
    {
        get
        {
            return (bool)this["EnableStellaFullPlaylistUrlCompletion"];
        }
        set
        {
            this["EnableStellaFullPlaylistUrlCompletion"] = value;
        }
    }

    /// <summary>
    /// MD5 と URL の対応 TSV を取得する URI またはローカルファイルパスを取得または設定します。
    /// </summary>
    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("https://raw.githubusercontent.com/Neeted/bemusicseeker-unofficial-fork/main/bms-md5-url-map.tsv")]
    public string PlaylistMd5UrlMappingTsvUri
    {
        get
        {
            return (string)this["PlaylistMd5UrlMappingTsvUri"];
        }
        set
        {
            this["PlaylistMd5UrlMappingTsvUri"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("")]
    public string LR2CustomFolderOutputBaseDir
    {
        get
        {
            return (string)this["LR2CustomFolderOutputBaseDir"];
        }
        set
        {
            this["LR2CustomFolderOutputBaseDir"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("[]")]
    public string LR2CustomFolderAdditionalOutputBaseDirs
    {
        get
        {
            return (string)this["LR2CustomFolderAdditionalOutputBaseDirs"];
        }
        set
        {
            this["LR2CustomFolderAdditionalOutputBaseDirs"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("")]
    public string LR2CustomFolderOutputBaseDirRootType
    {
        get
        {
            return (string)this["LR2CustomFolderOutputBaseDirRootType"];
        }
        set
        {
            this["LR2CustomFolderOutputBaseDirRootType"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("102")]
    public int PlaylistDefaultIgnoreFolderOutput
    {
        get
        {
            return (int)this["PlaylistDefaultIgnoreFolderOutput"];
        }
        set
        {
            this["PlaylistDefaultIgnoreFolderOutput"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue(null)]
    public SerializableVersion AssemblyVersion
    {
        get
        {
            return (SerializableVersion)this["AssemblyVersion"];
        }
        set
        {
            this["AssemblyVersion"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("50")]
    public int uBMplayVolume
    {
        get
        {
            return (int)this["uBMplayVolume"];
        }
        set
        {
            this["uBMplayVolume"] = value;
        }
    }

    /// <summary>内蔵プレイヤーで全曲に共通するキー音の音量です。</summary>
    [UserScopedSetting]
    [DefaultSettingValue("100")]
    public int InternalPlayerKeyVolume => Math.Clamp((int)this[nameof(InternalPlayerKeyVolume)], 0, 100);

    /// <summary>内蔵プレイヤーで全曲に共通するBGMの音量です。</summary>
    [UserScopedSetting]
    [DefaultSettingValue("100")]
    public int InternalPlayerBgmVolume => Math.Clamp((int)this[nameof(InternalPlayerBgmVolume)], 0, 100);

    /// <summary>内蔵プレイヤーの速度と音程を連動させる保存済みの設定です。</summary>
    [UserScopedSetting]
    [DefaultSettingValue("False")]
    public bool InternalPlayerLinkSpeedAndPitch => (bool)this[nameof(InternalPlayerLinkSpeedAndPitch)];

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("True")]
    public bool FolderSkipPlayMode
    {
        get
        {
            return (bool)this["FolderSkipPlayMode"];
        }
        set
        {
            this["FolderSkipPlayMode"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("False")]
    public bool RepeatPlayMode
    {
        get
        {
            return (bool)this["RepeatPlayMode"];
        }
        set
        {
            this["RepeatPlayMode"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("False")]
    public bool SinglePlayMode
    {
        get
        {
            return (bool)this["SinglePlayMode"];
        }
        set
        {
            this["SinglePlayMode"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    public CustomTableColumnSettings StandardCustomTableColumnSettings
    {
        get
        {
            return (CustomTableColumnSettings)this["StandardCustomTableColumnSettings"];
        }
        set
        {
            this["StandardCustomTableColumnSettings"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    public CustomTableColumnSettings UnregisteredCustomTableColumnSettings
    {
        get
        {
            return (CustomTableColumnSettings)this["UnregisteredCustomTableColumnSettings"];
        }
        set
        {
            this["UnregisteredCustomTableColumnSettings"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    public CustomTableColumnSettings ZeroNoteCustomTableColumnSettings
    {
        get
        {
            return (CustomTableColumnSettings)this["ZeroNoteCustomTableColumnSettings"];
        }
        set
        {
            this["ZeroNoteCustomTableColumnSettings"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    public CustomTableColumnSettings PlaylistCustomTableColumnSettings
    {
        get
        {
            return (CustomTableColumnSettings)this["PlaylistCustomTableColumnSettings"];
        }
        set
        {
            this["PlaylistCustomTableColumnSettings"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    public CustomTableColumnSettings FullScanCustomTableColumnSettings
    {
        get
        {
            return (CustomTableColumnSettings)this["FullScanCustomTableColumnSettings"];
        }
        set
        {
            this["FullScanCustomTableColumnSettings"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    public CustomTableColumnSettings DuplicateCustomTableColumnSettings
    {
        get
        {
            return (CustomTableColumnSettings)this["DuplicateCustomTableColumnSettings"];
        }
        set
        {
            this["DuplicateCustomTableColumnSettings"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    public CustomTableColumnSettings EncodingCustomTableColumnSettings
    {
        get
        {
            return (CustomTableColumnSettings)this["EncodingCustomTableColumnSettings"];
        }
        set
        {
            this["EncodingCustomTableColumnSettings"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    public CustomTableColumnSettings InstallCustomTableColumnSettings
    {
        get
        {
            return (CustomTableColumnSettings)this["InstallCustomTableColumnSettings"];
        }
        set
        {
            this["InstallCustomTableColumnSettings"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    public CustomTableColumnSettings ChartInfoParseErrorCustomTableColumnSettings
    {
        get
        {
            return (CustomTableColumnSettings)this["ChartInfoParseErrorCustomTableColumnSettings"];
        }
        set
        {
            this["ChartInfoParseErrorCustomTableColumnSettings"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    public CustomTableColumnSettings PlayHistoryCustomTableColumnSettings
    {
        get
        {
            return (CustomTableColumnSettings)this["PlayHistoryCustomTableColumnSettings"];
        }
        set
        {
            this["PlayHistoryCustomTableColumnSettings"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("")]
    public string BMSInstallDir
    {
        get
        {
            return (string)this["BMSInstallDir"];
        }
        set
        {
            this["BMSInstallDir"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    public Win32API.WINDOWPLACEMENT WindowPlacement
    {
        get
        {
            return (Win32API.WINDOWPLACEMENT)this["WindowPlacement"];
        }
        set
        {
            this["WindowPlacement"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("250")]
    public double TreeViewWidth
    {
        get
        {
            return NormalizeTreeViewWidth((double)this["TreeViewWidth"]);
        }
        set
        {
            this["TreeViewWidth"] = NormalizeTreeViewWidth(value);
        }
    }

    internal static double NormalizeTreeViewWidth(double width)
    {
        if (double.IsNaN(width) || double.IsInfinity(width) || width < MinTreeViewWidth)
        {
            return DefaultTreeViewWidth;
        }
        return width;
    }

    internal static double NormalizeRange(double value, double minimum, double maximum, double defaultValue)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            return defaultValue;
        }
        return Math.Max(minimum, Math.Min(maximum, value));
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("False")]
    public bool UsePlayerLR2body
    {
        get
        {
            return (bool)this["UsePlayerLR2body"];
        }
        set
        {
            this["UsePlayerLR2body"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("640,360")]
    public Point LR2bodyResolution
    {
        get
        {
            return (Point)this["LR2bodyResolution"];
        }
        set
        {
            this["LR2bodyResolution"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    public Win32API.WINDOWPLACEMENT LR2bodyWindowPlacement
    {
        get
        {
            return (Win32API.WINDOWPLACEMENT)this["LR2bodyWindowPlacement"];
        }
        set
        {
            this["LR2bodyWindowPlacement"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("True")]
    public bool IsSaveLR2bodyWindowPosition
    {
        get
        {
            return (bool)this["IsSaveLR2bodyWindowPosition"];
        }
        set
        {
            this["IsSaveLR2bodyWindowPosition"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("")]
    public string BMIIDXViewPath
    {
        get
        {
            return (string)this["BMIIDXViewPath"];
        }
        set
        {
            this["BMIIDXViewPath"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("False")]
    public bool UsePlayerBMIIDXView
    {
        get
        {
            return (bool)this["UsePlayerBMIIDXView"];
        }
        set
        {
            this["UsePlayerBMIIDXView"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("False")]
    public bool IsLR2BackupEnabled
    {
        get
        {
            return (bool)this["IsLR2BackupEnabled"];
        }
        set
        {
            this["IsLR2BackupEnabled"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("All")]
    public Backup.Target LR2BackupTarget
    {
        get
        {
            return (Backup.Target)this["LR2BackupTarget"];
        }
        set
        {
            this["LR2BackupTarget"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("")]
    public string LR2BackupPath
    {
        get
        {
            return (string)this["LR2BackupPath"];
        }
        set
        {
            this["LR2BackupPath"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("7")]
    public int LR2BackupSpan
    {
        get
        {
            return (int)this["LR2BackupSpan"];
        }
        set
        {
            this["LR2BackupSpan"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("1")]
    public int LR2BackupNum
    {
        get
        {
            return (int)this["LR2BackupNum"];
        }
        set
        {
            this["LR2BackupNum"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("TITLE_SMALL")]
    public PlayerPanelState PlayerPanelState
    {
        get
        {
            return (PlayerPanelState)this["PlayerPanelState"];
        }
        set
        {
            this["PlayerPanelState"] = value;
        }
    }

    /// <summary>再生パネルを開いたときの表示です。パネルの開閉とは別に、項目ごとに即時保存します。</summary>
    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue(nameof(PlayerPanelExpandedView.BMS_PLAYER))]
    public PlayerPanelExpandedView PlayerPanelExpandedView
    {
        get => (PlayerPanelExpandedView)this[nameof(PlayerPanelExpandedView)];
        set => this[nameof(PlayerPanelExpandedView)] = value;
    }

    /// <summary>内蔵プレイヤーの再生の一続きに合わせて、再生パネルを自動で開閉するかどうかです。</summary>
    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("True")]
    public bool AutoTogglePlayerPanel
    {
        get => (bool)this[nameof(AutoTogglePlayerPanel)];
        set => this[nameof(AutoTogglePlayerPanel)] = value;
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("False")]
    public bool UseExternalPanelImage
    {
        get
        {
            return (bool)this["UseExternalPanelImage"];
        }
        set
        {
            this["UseExternalPanelImage"] = value;
        }
    }

    [UserScopedSetting]
    [DefaultSettingValue(DefaultAppearanceTheme)]
    public string AppearanceTheme
    {
        get
        {
            string rawTheme = (string)this["AppearanceTheme"];
            string normalizedTheme = AppThemeService.NormalizeTheme(rawTheme);
            if (!string.Equals(rawTheme, normalizedTheme, StringComparison.Ordinal))
            {
                this["AppearanceTheme"] = normalizedTheme;
            }
            return normalizedTheme;
        }
        set
        {
            this["AppearanceTheme"] = AppThemeService.NormalizeTheme(value);
        }
    }

    /// <summary>
    /// 通常UIに使うフォントファミリー名です。空文字は既定の Yu Gothic UI を表します。
    /// フォントの存在は検査せず、前後の空白だけを除いて保存します。
    /// </summary>
    [UserScopedSetting]
    [DefaultSettingValue("")]
    public string AppearanceFontFamily
    {
        get
        {
            return AppFontService.NormalizeFontFamilyName(this[nameof(AppearanceFontFamily)] as string);
        }
        set
        {
            this[nameof(AppearanceFontFamily)] = AppFontService.NormalizeFontFamilyName(value);
        }
    }

    /// <summary>
    /// 主画面の一覧に使うフォントファミリー名です。空文字は既定の Meiryo UI を表します。
    /// フォントの存在は検査せず、前後の空白だけを除いて保存します。
    /// </summary>
    [UserScopedSetting]
    [DefaultSettingValue("")]
    public string CustomTableFontFamily
    {
        get => AppFontService.NormalizeFontFamilyName(this[nameof(CustomTableFontFamily)] as string);
        set => this[nameof(CustomTableFontFamily)] = AppFontService.NormalizeFontFamilyName(value);
    }

    [UserScopedSetting]
    [DefaultSettingValue("11")]
    public double CustomTableFontSize
    {
        get
        {
            double value = NormalizeRange((double)this["CustomTableFontSize"], MinCustomTableFontSize, MaxCustomTableFontSize, DefaultCustomTableFontSize);
            if (!((double)this["CustomTableFontSize"]).Equals(value))
            {
                this["CustomTableFontSize"] = value;
            }
            return value;
        }
        set
        {
            this["CustomTableFontSize"] = NormalizeRange(value, MinCustomTableFontSize, MaxCustomTableFontSize, DefaultCustomTableFontSize);
        }
    }

    [UserScopedSetting]
    [DefaultSettingValue("19")]
    public double CustomTableRowHeight
    {
        get
        {
            double value = NormalizeRange((double)this["CustomTableRowHeight"], MinCustomTableRowHeight, MaxCustomTableRowHeight, DefaultCustomTableRowHeight);
            if (!((double)this["CustomTableRowHeight"]).Equals(value))
            {
                this["CustomTableRowHeight"] = value;
            }
            return value;
        }
        set
        {
            this["CustomTableRowHeight"] = NormalizeRange(value, MinCustomTableRowHeight, MaxCustomTableRowHeight, DefaultCustomTableRowHeight);
        }
    }

    [UserScopedSetting]
    [DefaultSettingValue("22")]
    public double CustomTableHeaderHeight
    {
        get
        {
            double value = NormalizeRange((double)this["CustomTableHeaderHeight"], MinCustomTableHeaderHeight, MaxCustomTableHeaderHeight, DefaultCustomTableHeaderHeight);
            if (!((double)this["CustomTableHeaderHeight"]).Equals(value))
            {
                this["CustomTableHeaderHeight"] = value;
            }
            return value;
        }
        set
        {
            this["CustomTableHeaderHeight"] = NormalizeRange(value, MinCustomTableHeaderHeight, MaxCustomTableHeaderHeight, DefaultCustomTableHeaderHeight);
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("")]
    public string StagefilePath
    {
        get
        {
            return (string)this["StagefilePath"];
        }
        set
        {
            this["StagefilePath"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("True")]
    public bool UseOnlyShiftJISChars
    {
        get
        {
            return (bool)this["UseOnlyShiftJISChars"];
        }
        set
        {
            this["UseOnlyShiftJISChars"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("[%ARTIST%] %TITLE%")]
    public string FolderNameFormat
    {
        get
        {
            return (string)this["FolderNameFormat"];
        }
        set
        {
            this["FolderNameFormat"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("True")]
    public bool ShowScoreViewerRegisterConfirmMsg
    {
        get
        {
            return (bool)this["ShowScoreViewerRegisterConfirmMsg"];
        }
        set
        {
            this["ShowScoreViewerRegisterConfirmMsg"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("True")]
    public bool ShowDiffBMSInstallConfirmMsg
    {
        get
        {
            return (bool)this["ShowDiffBMSInstallConfirmMsg"];
        }
        set
        {
            this["ShowDiffBMSInstallConfirmMsg"] = value;
        }
    }

    /// <summary>導入先未設定の保留パッケージを新規として導入する前に確認します。</summary>
    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("True")]
    public bool ShowNewPackageInstallConfirmMsg
    {
        get
        {
            return (bool)this["ShowNewPackageInstallConfirmMsg"];
        }
        set
        {
            this["ShowNewPackageInstallConfirmMsg"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("True")]
    public bool ShowDuplicateFileCheckConfirmMsg
    {
        get
        {
            return (bool)this["ShowDuplicateFileCheckConfirmMsg"];
        }
        set
        {
            this["ShowDuplicateFileCheckConfirmMsg"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("True")]
    public bool ShowRecommUpdatedMsg
    {
        get
        {
            return (bool)this["ShowRecommUpdatedMsg"];
        }
        set
        {
            this["ShowRecommUpdatedMsg"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("True")]
    public bool ScanBmsFilesOnStartup
    {
        get
        {
            return (bool)this["ScanBmsFilesOnStartup"];
        }
        set
        {
            this["ScanBmsFilesOnStartup"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("False")]
    public bool SkipInitPlaylistLoad
    {
        get
        {
            return (bool)this["SkipInitPlaylistLoad"];
        }
        set
        {
            this["SkipInitPlaylistLoad"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    public PlaylistSummaryColumnSettings PlaylistSummaryColumnsSettings
    {
        get
        {
            return (PlaylistSummaryColumnSettings)this["PlaylistSummaryColumnsSettings"];
        }
        set
        {
            this["PlaylistSummaryColumnsSettings"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("True")]
    public bool StartupSelectInstallPending
    {
        get
        {
            return (bool)this["StartupSelectInstallPending"];
        }
        set
        {
            this["StartupSelectInstallPending"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("False")]
    public bool UpdateLr2IrRankingCacheOnStartup
    {
        get
        {
            return (bool)this["UpdateLr2IrRankingCacheOnStartup"];
        }
        set
        {
            this["UpdateLr2IrRankingCacheOnStartup"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("0")]
    public EncoderType Encoder
    {
        get
        {
            return (EncoderType)this["Encoder"];
        }
        set
        {
            this["Encoder"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("0")]
    public SampleRate EncoderSampleRate
    {
        get
        {
            return (SampleRate)this["EncoderSampleRate"];
        }
        set
        {
            this["EncoderSampleRate"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("0")]
    public SampleFormat EncoderFormat
    {
        get
        {
            return (SampleFormat)this["EncoderFormat"];
        }
        set
        {
            this["EncoderFormat"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("0")]
    public BMSAutoPlayWriter.Normalization EncoderNormalization
    {
        get
        {
            return (BMSAutoPlayWriter.Normalization)this["EncoderNormalization"];
        }
        set
        {
            this["EncoderNormalization"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("0.8")]
    public float EncoderQuality
    {
        get
        {
            return (float)this["EncoderQuality"];
        }
        set
        {
            this["EncoderQuality"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("")]
    public string EncoderExeDir
    {
        get
        {
            return (string)this["EncoderExeDir"];
        }
        set
        {
            this["EncoderExeDir"] = value;
        }
    }

    /// <summary>管理一時領域を作る親フォルダーです。空は既定の場所（%TEMP%）を意味し、指定時は次回起動から使います。</summary>
    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("")]
    public string TempDirectoryPath
    {
        get
        {
            return (string)this["TempDirectoryPath"];
        }
        set
        {
            this["TempDirectoryPath"] = value;
        }
    }

    /// <summary>一時領域を自動で整理するかです。偽なら、終了時・起動時・保留の解除時にファイルを残し、利用者の手動削除に任せます。</summary>
    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("True")]
    public bool AutoCleanTempDirectory
    {
        get => (bool)this[nameof(AutoCleanTempDirectory)];
        set => this[nameof(AutoCleanTempDirectory)] = value;
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("1")]
    public float EncoderAmplifier
    {
        get
        {
            return (float)this["EncoderAmplifier"];
        }
        set
        {
            this["EncoderAmplifier"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("[%ARTIST%] %TITLE%")]
    public string EncodeFileNameFormat
    {
        get
        {
            return (string)this["EncodeFileNameFormat"];
        }
        set
        {
            this["EncodeFileNameFormat"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("1")]
    public BassAudioPlayer.DeviceDriver PlayerDriver
    {
        get
        {
            return (BassAudioPlayer.DeviceDriver)this["PlayerDriver"];
        }
        set
        {
            this["PlayerDriver"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("")]
    public string PlayerDevice
    {
        get
        {
            return (string)this["PlayerDevice"];
        }
        set
        {
            this["PlayerDevice"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("0")]
    public SampleRate PlayerSampleRate
    {
        get
        {
            return (SampleRate)this["PlayerSampleRate"];
        }
        set
        {
            this["PlayerSampleRate"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("0")]
    public SampleFormat PlayerFormat
    {
        get
        {
            return (SampleFormat)this["PlayerFormat"];
        }
        set
        {
            this["PlayerFormat"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("0")]
    public float PlayerBufferSize
    {
        get
        {
            return (float)this["PlayerBufferSize"];
        }
        set
        {
            this["PlayerBufferSize"] = value;
        }
    }

    /// <summary>音声サンプルレート変換の品質を取得または設定します。</summary>
    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("2")]
    public int PlayerResamplingQuality
    {
        get
        {
            return (int)this["PlayerResamplingQuality"];
        }
        set
        {
            this["PlayerResamplingQuality"] = value;
        }
    }

    /// <summary>内蔵プレイヤーが次のBMS系譜面の開始時に使う再生タイミングの方式です。</summary>
    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue(nameof(BmsPlaybackTimingMode.Standard))]
    public BmsPlaybackTimingMode InternalBmsPlaybackTimingMode
    {
        get => (BmsPlaybackTimingMode)this[nameof(InternalBmsPlaybackTimingMode)];
        set => this[nameof(InternalBmsPlaybackTimingMode)] = value;
    }

    /// <summary>通常再生とデバイステストで使うSRCミキサーthread数を取得または設定します。</summary>
    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("1")]
    public int PlayerMixerThreadCount
    {
        get
        {
            return (int)this["PlayerMixerThreadCount"];
        }
        set
        {
            this["PlayerMixerThreadCount"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("")]
    public string PlayerDeviceName
    {
        get
        {
            return (string)this["PlayerDeviceName"];
        }
        set
        {
            this["PlayerDeviceName"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("False")]
    public bool PlayerWASAPIParam
    {
        get
        {
            return (bool)this["PlayerWASAPIParam"];
        }
        set
        {
            this["PlayerWASAPIParam"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("ja-JP")]
    public string Lang
    {
        get
        {
            return (string)this["Lang"];
        }
        set
        {
            this["Lang"] = value;
        }
    }

    // 言語ドロップダウンの表示名を保持する（同一カルチャ名の重複対策）
    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("")]
    public string LangDisplayName
    {
        get
        {
            return (string)this["LangDisplayName"];
        }
        set
        {
            this["LangDisplayName"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("False")]
    public bool AutoInstall
    {
        get
        {
            return (bool)this["AutoInstall"];
        }
        set
        {
            this["AutoInstall"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("False")]
    public bool KeepInstallablePackagesPending
    {
        get
        {
            return (bool)this["KeepInstallablePackagesPending"];
        }
        set
        {
            this["KeepInstallablePackagesPending"] = value;
        }
    }

    /// <summary>
    /// GitHubのスター依頼の状態です。空は未終了、<c>Starred</c> と <c>Declined</c> は終了です。
    /// 未知の値は新しい版が書いた値として終了扱いにし、書き換えません（<see cref="SettingsGitHubStarPromptStore"/>）。
    /// </summary>
    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("")]
    public string GitHubStarPromptState
    {
        get => (string)this[nameof(GitHubStarPromptState)];
        set => this[nameof(GitHubStarPromptState)] = value;
    }

    /// <summary>GitHubのスター依頼のために数えた起動の回数です。前回の基準時点から数え、表示に必要な回数で頭打ちにします。</summary>
    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("0")]
    public int GitHubStarPromptStartupCount
    {
        get => (int)this[nameof(GitHubStarPromptStartupCount)];
        set => this[nameof(GitHubStarPromptStartupCount)] = value;
    }

    /// <summary>GitHubのスター依頼を次に表示できるUTCの日時です。InvariantCultureの往復形式（O）で保存し、空は未設定です。</summary>
    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("")]
    public string GitHubStarPromptNextEligibleUtc
    {
        get => (string)this[nameof(GitHubStarPromptNextEligibleUtc)];
        set => this[nameof(GitHubStarPromptNextEligibleUtc)] = value;
    }

    /// <summary>GitHubのスター依頼を表示した回数です。</summary>
    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("0")]
    public int GitHubStarPromptShownCount
    {
        get => (int)this[nameof(GitHubStarPromptShownCount)];
        set => this[nameof(GitHubStarPromptShownCount)] = value;
    }

    /// <summary>取り込み後の自動推定が正常完了したとき、今回導入先を自動設定した保留を続けて導入します。既定は無効です。</summary>
    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("False")]
    public bool AutoInstallAfterAutomaticEstimation
    {
        get => (bool)this[nameof(AutoInstallAfterAutomaticEstimation)];
        set => this[nameof(AutoInstallAfterAutomaticEstimation)] = value;
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("0")]
    public int PendingInstallEstimateMaxParallelPackages
    {
        get
        {
            return (int)this["PendingInstallEstimateMaxParallelPackages"];
        }
        set
        {
            this["PendingInstallEstimateMaxParallelPackages"] = value;
        }
    }

    /// <summary>取り込み時、使用音源が1件以上あり、譜面のフォルダを基準に1件も見つからないサブフォルダ譜面のうち、0ノーツのBMS・PMSを拡張子の変更で無効化します。既定は無効です。</summary>
    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("False")]
    public bool DisableZeroNoteNestedCharts
    {
        get => (bool)this[nameof(DisableZeroNoteNestedCharts)];
        set => this[nameof(DisableZeroNoteNestedCharts)] = value;
    }

    /// <summary>取り込み時、使用音源が1件以上あり、譜面のフォルダを基準に1件も見つからないサブフォルダ譜面を、楽曲パッケージの基点で音源充足率が改善する場合に基点直下へ移動します。既定は有効です。</summary>
    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("True")]
    public bool MoveNestedChartsWithMissingAudio
    {
        get => (bool)this[nameof(MoveNestedChartsWithMissingAudio)];
        set => this[nameof(MoveNestedChartsWithMissingAudio)] = value;
    }

    /// <summary>自動新規導入に音声以外を含む全使用リソースの完全性を要求します。既定は無効です。</summary>
    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("False")]
    public bool RequireCompleteUsedResourcesForAutoInstall
    {
        get
        {
            return (bool)this["RequireCompleteUsedResourcesForAutoInstall"];
        }
        set
        {
            this["RequireCompleteUsedResourcesForAutoInstall"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("False")]
    public bool AutoApplyAmbiguousInstallDestination
    {
        get
        {
            return (bool)this["AutoApplyAmbiguousInstallDestination"];
        }
        set
        {
            this["AutoApplyAmbiguousInstallDestination"] = value;
        }
    }

    /// <summary>導入先を自動設定するときに各譜面へ要求する最低音源充足率です。旧設定での欠如は既定と同じ99とし、保存済み範囲外値は丸めません。</summary>
    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("99")]
    public int InstallDestinationAutoApplyMinAudioHealth
    {
        get => (int)this[nameof(InstallDestinationAutoApplyMinAudioHealth)];
        set => this[nameof(InstallDestinationAutoApplyMinAudioHealth)] = value;
    }

    /// <summary>自動新規インストールを許可するために各譜面へ要求する、同梱分だけの最低音源充足率です。旧設定での欠如は既定と同じ99とし、保存済み範囲外値は丸めず自動新規導入を許可しません。</summary>
    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("99")]
    public int AutoNewInstallMinAudioHealth
    {
        get => (int)this[nameof(AutoNewInstallMinAudioHealth)];
        set => this[nameof(AutoNewInstallMinAudioHealth)] = value;
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("")]
    public string KeywordSearchHistory
    {
        get
        {
            return (string)this["KeywordSearchHistory"];
        }
        set
        {
            this["KeywordSearchHistory"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("")]
    public string PlaylistSummaryKeywordSearchHistory
    {
        get
        {
            return (string)this["PlaylistSummaryKeywordSearchHistory"];
        }
        set
        {
            this["PlaylistSummaryKeywordSearchHistory"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("")]
    public string KeywordSearchFavorites
    {
        get
        {
            return (string)this["KeywordSearchFavorites"];
        }
        set
        {
            this["KeywordSearchFavorites"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("")]
    public string PlaylistSummaryKeywordSearchFavorites
    {
        get
        {
            return (string)this["PlaylistSummaryKeywordSearchFavorites"];
        }
        set
        {
            this["PlaylistSummaryKeywordSearchFavorites"] = value;
        }
    }

    /// <summary>再生パネルの譜面面と密度シークの確定済み表示設定です。</summary>
    [UserScopedSetting]
    [DefaultSettingValue("")]
    public string PlaybackViewerPreferencesJson => (string)this[nameof(PlaybackViewerPreferencesJson)];

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("")]
    public string PlayHistoryDisplayTargetSetsJson
    {
        get
        {
            return (string)this["PlayHistoryDisplayTargetSetsJson"];
        }
        set
        {
            this["PlayHistoryDisplayTargetSetsJson"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("")]
    public string PlayHistorySelectedDisplayTargetIdentity
    {
        get
        {
            return (string)this["PlayHistorySelectedDisplayTargetIdentity"];
        }
        set
        {
            this["PlayHistorySelectedDisplayTargetIdentity"] = value;
        }
    }

    /// <summary>
    /// 右クリック外部 action の web/program 定義を一つの atomic JSON として取得または設定します。
    /// </summary>
    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue(RightClickActionSettingsDefaults.SerializedJson)]
    public string RightClickActionsJson
    {
        get
        {
            return (string)this["RightClickActionsJson"];
        }
        set
        {
            this["RightClickActionsJson"] = value;
        }
    }

    /// <summary>
    /// 推定先への通常インストール後に、元の保留パッケージフォルダを残り物ごと削除するかどうかを取得または設定します。
    /// </summary>
    /// <remarks>
    /// 既定値は false で、既所持譜面などが source に残る場合は従来どおりフォルダ削除をスキップします。
    /// </remarks>
    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("False")]
    public bool DeletePendingPackageSourceAfterInstall
    {
        get
        {
            return (bool)this["DeletePendingPackageSourceAfterInstall"];
        }
        set
        {
            this["DeletePendingPackageSourceAfterInstall"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("True")]
    public bool EnableSmartComponentOverwrite
    {
        get
        {
            return (bool)this["EnableSmartComponentOverwrite"];
        }
        set
        {
            this["EnableSmartComponentOverwrite"] = value;
        }
    }

    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("False")]
    public bool KeepSmartOverwriteProtectedFilesByRenaming
    {
        get
        {
            return (bool)this["KeepSmartOverwriteProtectedFilesByRenaming"];
        }
        set
        {
            this["KeepSmartOverwriteProtectedFilesByRenaming"] = value;
        }
    }

    /// <summary>通信設定の整数値が受理する範囲と既定値です。範囲外の値は丸めず既定値として扱います。</summary>
    /// <param name="Minimum">受理する下限（この値を含む）。</param>
    /// <param name="Maximum">受理する上限（この値を含む）。</param>
    /// <param name="Default">未設定・不正・範囲外のときに使う値。</param>
    internal readonly record struct IntegerRange(int Minimum, int Maximum, int Default)
    {
        /// <summary>値が下限以上かつ上限以下かを返します。</summary>
        internal bool Contains(int value) => value >= Minimum && value <= Maximum;

        /// <summary>範囲内の値はそのまま、範囲外は既定値を返します。</summary>
        internal int Normalize(int value) => Contains(value) ? value : Default;
    }

    /// <summary>外部難度表の同時取得数（表）の範囲です。</summary>
    internal static readonly IntegerRange ExternalTableSyncMaxConcurrencyRange = new(1, 64, 32);

    /// <summary>譜面・アーカイブ1ファイルの上限（MiB）の範囲です。</summary>
    internal static readonly IntegerRange UrlDownloadMaxFileSizeMiBRange = new(1, 16384, 512);

    /// <summary>配布リンクの探索に読み込む1ページの上限（MiB）の範囲です。</summary>
    internal static readonly IntegerRange UrlDownloadPageLimitMiBRange = new(1, 512, 10);

    /// <summary>ファイル取得の応答待ち・無受信時間（秒）の範囲です。</summary>
    internal static readonly IntegerRange UrlDownloadIdleTimeoutSecondsRange = new(5, 600, 30);

    /// <summary>本体・差分URL取り込みの並列数の範囲です。</summary>
    internal static readonly IntegerRange PlaylistUrlImportConcurrencyRange = new(1, 16, 5);

    /// <summary>同じホストへの同時取得数（件）の範囲です。</summary>
    internal static readonly IntegerRange UrlDownloadHostConcurrencyRange = new(1, 16, 5);

    /// <summary>BMS SEARCH のAPIへの送信開始の間隔（ミリ秒）の範囲です。0は間隔を空けません。</summary>
    internal static readonly IntegerRange BmsSearchRequestIntervalMillisecondsRange = new(0, 10000, 600);

    /// <summary>外部難度表の取得期限（秒）の範囲です。</summary>
    internal static readonly IntegerRange ExternalTableRequestTimeoutSecondsRange = new(10, 3600, 300);

    /// <summary>外部難度表のHTML本文上限（MiB）の範囲です。</summary>
    internal static readonly IntegerRange ExternalTableHtmlLimitMiBRange = new(1, 512, 10);

    /// <summary>外部難度表のJSON本文上限（MiB）の範囲です。</summary>
    internal static readonly IntegerRange ExternalTableJsonLimitMiBRange = new(1, 512, 100);

    /// <summary>BMS自動収集全体の並列数の範囲です。</summary>
    internal static readonly IntegerRange BmsCollectionConcurrencyRange = new(1, 16, 5);

    /// <summary>BMS自動収集全体の並列数です。欠損や無効な保存値は既定の5になります。</summary>
    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("5")]
    public int BmsCollectionConcurrency
    {
        get => BmsCollectionConcurrencyRange.Normalize((int)this[nameof(BmsCollectionConcurrency)]);
        set => this[nameof(BmsCollectionConcurrency)] = BmsCollectionConcurrencyRange.Normalize(value);
    }

    /// <summary>BMS自動収集の収集元の順序と有効性です。明示的に全件を無効にできます。</summary>
    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue(BmsCollectionSource.DefaultSetting)]
    public string BmsCollectionSources
    {
        get => this[nameof(BmsCollectionSources)] as string ?? string.Empty;
        set => this[nameof(BmsCollectionSources)] = value;
    }

    /// <summary>外部難度表を同時に取得する表の数です。旧設定での欠如と範囲外の保存値は既定の32になります。</summary>
    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("32")]
    public int ExternalTableSyncMaxConcurrency
    {
        get => ExternalTableSyncMaxConcurrencyRange.Normalize((int)this[nameof(ExternalTableSyncMaxConcurrency)]);
        set => this[nameof(ExternalTableSyncMaxConcurrency)] = ExternalTableSyncMaxConcurrencyRange.Normalize(value);
    }

    /// <summary>譜面・アーカイブ取得の1ファイル上限（MiB）です。旧設定での欠如と範囲外の保存値は既定の512になります。</summary>
    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("512")]
    public int UrlDownloadMaxFileSizeMiB
    {
        get => UrlDownloadMaxFileSizeMiBRange.Normalize((int)this[nameof(UrlDownloadMaxFileSizeMiB)]);
        set => this[nameof(UrlDownloadMaxFileSizeMiB)] = UrlDownloadMaxFileSizeMiBRange.Normalize(value);
    }

    /// <summary>配布リンクの探索に読み込む1ページの上限（MiB）です。キーの欠損や不正値は既定の10になります。</summary>
    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("10")]
    public int UrlDownloadPageLimitMiB
    {
        get => UrlDownloadPageLimitMiBRange.Normalize((int)this[nameof(UrlDownloadPageLimitMiB)]);
        set => this[nameof(UrlDownloadPageLimitMiB)] = UrlDownloadPageLimitMiBRange.Normalize(value);
    }

    /// <summary>譜面・アーカイブ取得の応答待ち・無受信時間（秒）です。旧設定での欠如と範囲外の保存値は既定の30になります。</summary>
    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("30")]
    public int UrlDownloadIdleTimeoutSeconds
    {
        get => UrlDownloadIdleTimeoutSecondsRange.Normalize((int)this[nameof(UrlDownloadIdleTimeoutSeconds)]);
        set => this[nameof(UrlDownloadIdleTimeoutSeconds)] = UrlDownloadIdleTimeoutSecondsRange.Normalize(value);
    }

    /// <summary>本体・差分URL取り込みで共有する並列数です。型付きの取得・設定では1～16を保持し、範囲外は既定の5になります。</summary>
    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("5")]
    public int PlaylistUrlImportConcurrency
    {
        get => PlaylistUrlImportConcurrencyRange.Normalize((int)this[nameof(PlaylistUrlImportConcurrency)]);
        set => this[nameof(PlaylistUrlImportConcurrency)] = PlaylistUrlImportConcurrencyRange.Normalize(value);
    }

    /// <summary>譜面URLの取り込みとBMS自動収集で、同じホストへ同時に送る要求の上限です。旧設定での欠如と範囲外の保存値は既定の5になります。</summary>
    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("5")]
    public int UrlDownloadHostConcurrency
    {
        get => UrlDownloadHostConcurrencyRange.Normalize((int)this[nameof(UrlDownloadHostConcurrency)]);
        set => this[nameof(UrlDownloadHostConcurrency)] = UrlDownloadHostConcurrencyRange.Normalize(value);
    }

    /// <summary>BMS SEARCH のAPIへの送信開始の間隔（ミリ秒）です。0は有効値で、間隔を空けません。旧設定での欠如と範囲外の保存値は既定の600になります。</summary>
    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("600")]
    public int BmsSearchRequestIntervalMilliseconds
    {
        get => BmsSearchRequestIntervalMillisecondsRange.Normalize((int)this[nameof(BmsSearchRequestIntervalMilliseconds)]);
        set => this[nameof(BmsSearchRequestIntervalMilliseconds)] = BmsSearchRequestIntervalMillisecondsRange.Normalize(value);
    }

    /// <summary>外部難度表の取得期限（秒）です。旧設定での欠如と範囲外の保存値は既定の300になります。</summary>
    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("300")]
    public int ExternalTableRequestTimeoutSeconds
    {
        get => ExternalTableRequestTimeoutSecondsRange.Normalize((int)this[nameof(ExternalTableRequestTimeoutSeconds)]);
        set => this[nameof(ExternalTableRequestTimeoutSeconds)] = ExternalTableRequestTimeoutSecondsRange.Normalize(value);
    }

    /// <summary>外部難度表のHTML本文上限（MiB）です。旧設定での欠如と範囲外の保存値は既定の10になります。</summary>
    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("10")]
    public int ExternalTableHtmlLimitMiB
    {
        get => ExternalTableHtmlLimitMiBRange.Normalize((int)this[nameof(ExternalTableHtmlLimitMiB)]);
        set => this[nameof(ExternalTableHtmlLimitMiB)] = ExternalTableHtmlLimitMiBRange.Normalize(value);
    }

    /// <summary>外部難度表のJSON本文上限（MiB）です。HTML上限との大小関係は制約しません。旧設定での欠如と範囲外の保存値は既定の100になります。</summary>
    [UserScopedSetting]
    [DebuggerNonUserCode]
    [DefaultSettingValue("100")]
    public int ExternalTableJsonLimitMiB
    {
        get => ExternalTableJsonLimitMiBRange.Normalize((int)this[nameof(ExternalTableJsonLimitMiB)]);
        set => this[nameof(ExternalTableJsonLimitMiB)] = ExternalTableJsonLimitMiBRange.Normalize(value);
    }

    public Settings()
    {
        Deferred = new DeferredSettingsWriter(CaptureDeferredWrite, TimeProvider.System);
        base.SettingsLoaded += SettingsLoadedEventHandler;
    }



    private void SettingsLoadedEventHandler(object sender, SettingsLoadedEventArgs e)
    {
        Settings settings = (Settings)sender;
        double rawTreeViewWidth = (double)settings["TreeViewWidth"];
        double normalizedTreeViewWidth = NormalizeTreeViewWidth(rawTreeViewWidth);
        if (!normalizedTreeViewWidth.Equals(rawTreeViewWidth))
        {
            settings["TreeViewWidth"] = normalizedTreeViewWidth;
        }
        string rawAppearanceTheme = settings["AppearanceTheme"] as string;
        string normalizedAppearanceTheme = AppThemeService.NormalizeTheme(rawAppearanceTheme);
        if (!string.Equals(rawAppearanceTheme, normalizedAppearanceTheme, StringComparison.Ordinal))
        {
            settings["AppearanceTheme"] = normalizedAppearanceTheme;
        }
        NormalizeDoubleSetting(settings, "CustomTableFontSize", MinCustomTableFontSize, MaxCustomTableFontSize, DefaultCustomTableFontSize);
        NormalizeDoubleSetting(settings, "CustomTableRowHeight", MinCustomTableRowHeight, MaxCustomTableRowHeight, DefaultCustomTableRowHeight);
        NormalizeDoubleSetting(settings, "CustomTableHeaderHeight", MinCustomTableHeaderHeight, MaxCustomTableHeaderHeight, DefaultCustomTableHeaderHeight);
        NormalizeIntegerSetting(settings, nameof(ExternalTableSyncMaxConcurrency), ExternalTableSyncMaxConcurrencyRange);
        NormalizeIntegerSetting(settings, nameof(UrlDownloadMaxFileSizeMiB), UrlDownloadMaxFileSizeMiBRange);
        NormalizeIntegerSetting(settings, nameof(UrlDownloadPageLimitMiB), UrlDownloadPageLimitMiBRange);
        NormalizeIntegerSetting(settings, nameof(UrlDownloadIdleTimeoutSeconds), UrlDownloadIdleTimeoutSecondsRange);
        NormalizeIntegerSetting(settings, nameof(PlaylistUrlImportConcurrency), PlaylistUrlImportConcurrencyRange);
        NormalizeIntegerSetting(settings, nameof(UrlDownloadHostConcurrency), UrlDownloadHostConcurrencyRange);
        NormalizeIntegerSetting(settings, nameof(BmsSearchRequestIntervalMilliseconds), BmsSearchRequestIntervalMillisecondsRange);
        NormalizeIntegerSetting(settings, nameof(ExternalTableRequestTimeoutSeconds), ExternalTableRequestTimeoutSecondsRange);
        NormalizeIntegerSetting(settings, nameof(ExternalTableHtmlLimitMiB), ExternalTableHtmlLimitMiBRange);
        NormalizeIntegerSetting(settings, nameof(ExternalTableJsonLimitMiB), ExternalTableJsonLimitMiBRange);
        NormalizeIntegerSetting(settings, nameof(BmsCollectionConcurrency), BmsCollectionConcurrencyRange);
        EnsureColumnSettingDefaults(settings);
        if (settings.WindowPlacement.NormalPosition.Left >= settings.WindowPlacement.NormalPosition.Right || settings.WindowPlacement.NormalPosition.Top >= settings.WindowPlacement.NormalPosition.Bottom)
        {
            Win32API.WINDOWPLACEMENT windowPlacement = settings.WindowPlacement;
            windowPlacement.NormalPosition = new Win32API.RECT(0, 0, 1000, 800);
            settings.WindowPlacement = windowPlacement;
        }
    }

    private static void NormalizeDoubleSetting(Settings settings, string key, double minimum, double maximum, double defaultValue)
    {
        double rawValue = settings[key] is double value ? value : defaultValue;
        double normalizedValue = NormalizeRange(rawValue, minimum, maximum, defaultValue);
        if (!normalizedValue.Equals(rawValue))
        {
            settings[key] = normalizedValue;
        }
    }

    private static void NormalizeIntegerSetting(Settings settings, string key, IntegerRange range)
    {
        int rawValue = settings[key] is int value ? value : range.Default;
        int normalizedValue = range.Normalize(rawValue);
        if (normalizedValue != rawValue)
        {
            settings[key] = normalizedValue;
        }
    }

    internal static void EnsureColumnSettingDefaults(Settings settings)
    {
        if (settings.StandardCustomTableColumnSettings == null)
        {
            settings.StandardCustomTableColumnSettings = new CustomTableColumnSettings(CustomTableColumnSettings.ViewKind.STANDARD);
        }
        if (settings.UnregisteredCustomTableColumnSettings == null)
        {
            settings.UnregisteredCustomTableColumnSettings = new CustomTableColumnSettings(CustomTableColumnSettings.ViewKind.UNREGISTERED);
        }
        if (settings.ZeroNoteCustomTableColumnSettings == null)
        {
            settings.ZeroNoteCustomTableColumnSettings = new CustomTableColumnSettings(CustomTableColumnSettings.ViewKind.ZERO_NOTE);
        }
        if (settings.PlaylistCustomTableColumnSettings == null)
        {
            settings.PlaylistCustomTableColumnSettings = new CustomTableColumnSettings(CustomTableColumnSettings.ViewKind.PLAYLIST);
        }
        if (settings.FullScanCustomTableColumnSettings == null)
        {
            settings.FullScanCustomTableColumnSettings = new CustomTableColumnSettings(CustomTableColumnSettings.ViewKind.FULLSCAN);
        }
        if (settings.DuplicateCustomTableColumnSettings == null)
        {
            settings.DuplicateCustomTableColumnSettings = new CustomTableColumnSettings(CustomTableColumnSettings.ViewKind.DUPLICATE);
        }
        if (settings.EncodingCustomTableColumnSettings == null)
        {
            settings.EncodingCustomTableColumnSettings = new CustomTableColumnSettings(CustomTableColumnSettings.ViewKind.ENCODING);
        }
        if (settings.InstallCustomTableColumnSettings == null)
        {
            settings.InstallCustomTableColumnSettings = new CustomTableColumnSettings(CustomTableColumnSettings.ViewKind.INSTALL);
        }
        if (settings.ChartInfoParseErrorCustomTableColumnSettings == null)
        {
            settings.ChartInfoParseErrorCustomTableColumnSettings = new CustomTableColumnSettings(CustomTableColumnSettings.ViewKind.CHART_INFO_PARSE_ERROR);
        }
        if (settings.PlayHistoryCustomTableColumnSettings == null)
        {
            settings.PlayHistoryCustomTableColumnSettings = new CustomTableColumnSettings(CustomTableColumnSettings.ViewKind.PLAY_HISTORY);
        }
        if (settings.PlaylistSummaryColumnsSettings == null)
        {
            settings.PlaylistSummaryColumnsSettings = new PlaylistSummaryColumnSettings();
        }
        settings.StandardCustomTableColumnSettings.EnsureChartInfoColumnDefaults(CustomTableColumnSettings.ViewKind.STANDARD);
        settings.UnregisteredCustomTableColumnSettings.EnsureChartInfoColumnDefaults(CustomTableColumnSettings.ViewKind.UNREGISTERED);
        settings.ZeroNoteCustomTableColumnSettings.EnsureChartInfoColumnDefaults(CustomTableColumnSettings.ViewKind.ZERO_NOTE);
        settings.PlaylistCustomTableColumnSettings.EnsureChartInfoColumnDefaults(CustomTableColumnSettings.ViewKind.PLAYLIST);
        settings.FullScanCustomTableColumnSettings.EnsureChartInfoColumnDefaults(CustomTableColumnSettings.ViewKind.FULLSCAN);
        settings.DuplicateCustomTableColumnSettings.EnsureChartInfoColumnDefaults(CustomTableColumnSettings.ViewKind.DUPLICATE);
        settings.EncodingCustomTableColumnSettings.EnsureChartInfoColumnDefaults(CustomTableColumnSettings.ViewKind.ENCODING);
        settings.InstallCustomTableColumnSettings.EnsureChartInfoColumnDefaults(CustomTableColumnSettings.ViewKind.INSTALL);
        settings.ChartInfoParseErrorCustomTableColumnSettings.EnsureChartInfoColumnDefaults(CustomTableColumnSettings.ViewKind.CHART_INFO_PARSE_ERROR);
        settings.PlayHistoryCustomTableColumnSettings.EnsurePlayHistoryColumnDefaults();
    }
}
