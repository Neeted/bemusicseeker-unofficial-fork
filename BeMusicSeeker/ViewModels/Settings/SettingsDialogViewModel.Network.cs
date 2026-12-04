using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using BeMusicSeeker.Models;
using BeMusicSeeker.Properties;
using Livet;

namespace BeMusicSeeker.ViewModels;

public partial class SettingsDialogViewModel
{
    private SettingsIntegerField externalTableSyncMaxConcurrencyField;
    private SettingsIntegerField urlDownloadMaxFileSizeMiBField;
    private SettingsIntegerField urlDownloadPageLimitMiBField;
    private SettingsIntegerField urlDownloadIdleTimeoutSecondsField;
    private SettingsIntegerField playlistUrlImportConcurrencyField;
    private SettingsIntegerField urlDownloadHostConcurrencyField;
    private SettingsIntegerField externalTableRequestTimeoutSecondsField;
    private SettingsIntegerField externalTableHtmlLimitMiBField;
    private SettingsIntegerField externalTableJsonLimitMiBField;
    private SettingsIntegerField bmsCollectionConcurrencyField;
    private SettingsIntegerField bmsSearchRequestIntervalMillisecondsField;
    private ObservableCollection<CollectionSourceRow> collectionSourceRows;

    /// <summary>外部難度表の同時取得数（表）の入力欄です。</summary>
    public SettingsIntegerField ExternalTableSyncMaxConcurrencyField => externalTableSyncMaxConcurrencyField ??= CreateNetworkField(
        nameof(Settings.ExternalTableSyncMaxConcurrency), Settings.ExternalTableSyncMaxConcurrencyRange, () => ApplicationSettings.ExternalTableSyncMaxConcurrency);

    /// <summary>譜面・アーカイブの1ファイル上限（MiB）の入力欄です。</summary>
    public SettingsIntegerField UrlDownloadMaxFileSizeMiBField => urlDownloadMaxFileSizeMiBField ??= CreateNetworkField(
        nameof(Settings.UrlDownloadMaxFileSizeMiB), Settings.UrlDownloadMaxFileSizeMiBRange, () => ApplicationSettings.UrlDownloadMaxFileSizeMiB);

    /// <summary>配布リンクの探索に読み込む1ページの上限（MiB）の入力欄です。</summary>
    public SettingsIntegerField UrlDownloadPageLimitMiBField => urlDownloadPageLimitMiBField ??= CreateNetworkField(
        nameof(Settings.UrlDownloadPageLimitMiB), Settings.UrlDownloadPageLimitMiBRange, () => ApplicationSettings.UrlDownloadPageLimitMiB);

    /// <summary>ファイル取得の応答待ち・無受信時間（秒）の入力欄です。</summary>
    public SettingsIntegerField UrlDownloadIdleTimeoutSecondsField => urlDownloadIdleTimeoutSecondsField ??= CreateNetworkField(
        nameof(Settings.UrlDownloadIdleTimeoutSeconds), Settings.UrlDownloadIdleTimeoutSecondsRange, () => ApplicationSettings.UrlDownloadIdleTimeoutSeconds);

    /// <summary>本体・差分URL取り込みの並列数の入力欄です。</summary>
    public SettingsIntegerField PlaylistUrlImportConcurrencyField => playlistUrlImportConcurrencyField ??= CreateNetworkField(
        nameof(Settings.PlaylistUrlImportConcurrency), Settings.PlaylistUrlImportConcurrencyRange, () => ApplicationSettings.PlaylistUrlImportConcurrency);

    /// <summary>同じホストへの同時取得数の入力欄です。警告は出しません。</summary>
    public SettingsIntegerField UrlDownloadHostConcurrencyField => urlDownloadHostConcurrencyField ??= CreateNetworkField(
        nameof(Settings.UrlDownloadHostConcurrency), Settings.UrlDownloadHostConcurrencyRange, () => ApplicationSettings.UrlDownloadHostConcurrency);

    /// <summary>外部難度表の取得期限（秒）の入力欄です。</summary>
    public SettingsIntegerField ExternalTableRequestTimeoutSecondsField => externalTableRequestTimeoutSecondsField ??= CreateNetworkField(
        nameof(Settings.ExternalTableRequestTimeoutSeconds), Settings.ExternalTableRequestTimeoutSecondsRange, () => ApplicationSettings.ExternalTableRequestTimeoutSeconds);

    /// <summary>外部難度表のHTML本文上限（MiB）の入力欄です。JSON上限との大小関係は検査しません。</summary>
    public SettingsIntegerField ExternalTableHtmlLimitMiBField => externalTableHtmlLimitMiBField ??= CreateNetworkField(
        nameof(Settings.ExternalTableHtmlLimitMiB), Settings.ExternalTableHtmlLimitMiBRange, () => ApplicationSettings.ExternalTableHtmlLimitMiB);

    /// <summary>外部難度表のJSON本文上限（MiB）の入力欄です。HTML上限との大小関係は検査しません。</summary>
    public SettingsIntegerField ExternalTableJsonLimitMiBField => externalTableJsonLimitMiBField ??= CreateNetworkField(
        nameof(Settings.ExternalTableJsonLimitMiB), Settings.ExternalTableJsonLimitMiBRange, () => ApplicationSettings.ExternalTableJsonLimitMiB);

    /// <summary>BMS自動収集全体の並列数の入力欄です。確定値が5を超えると警告します。</summary>
    public SettingsIntegerField BmsCollectionConcurrencyField => bmsCollectionConcurrencyField ??= CreateNetworkField(
        nameof(Settings.BmsCollectionConcurrency), Settings.BmsCollectionConcurrencyRange, () => ApplicationSettings.BmsCollectionConcurrency,
        value => value > 5 ? Resources.Network_collection_concurrency_warning : string.Empty);

    /// <summary>BMS SEARCH のAPIへの照会間隔（ミリ秒）の入力欄です。確定値が600未満だと警告します。</summary>
    public SettingsIntegerField BmsSearchRequestIntervalMillisecondsField => bmsSearchRequestIntervalMillisecondsField ??= CreateNetworkField(
        nameof(Settings.BmsSearchRequestIntervalMilliseconds), Settings.BmsSearchRequestIntervalMillisecondsRange,
        () => ApplicationSettings.BmsSearchRequestIntervalMilliseconds,
        value => value < Settings.BmsSearchRequestIntervalMillisecondsRange.Default ? Resources.Network_bmssearch_interval_warning : string.Empty);

    /// <summary>優先順で表示する自動収集元です。無効な行も順序を持ちます。</summary>
    public IEnumerable<CollectionSourceRow> CollectionSources => collectionSourceRows ??= new(
        BmsCollectionSource.Decode(ApplicationSettings.BmsCollectionSources).Select(source => new CollectionSourceRow(this, source)));

    private void SetCollectionSourceEnabled(CollectionSourceRow row, bool enabled)
    {
        if (row.IsEnabled == enabled || collectionSourceRows == null || !collectionSourceRows.Contains(row))
        {
            return;
        }

        BmsCollectionSource changed = row.Source with { IsEnabled = enabled };
        bool saved = CommitCollectionSources(collectionSourceRows.Select(item => item == row ? changed : item.Source));
        row.UpdateSource(saved ? changed : row.Source);
    }

    /// <summary>収集元一つを上下に移し、保存成功後に表示順を更新します。</summary>
    internal void MoveCollectionSource(CollectionSourceRow row, bool up)
    {
        if (collectionSourceRows == null)
        {
            return;
        }

        int index = collectionSourceRows.IndexOf(row);
        int destination = index + (up ? -1 : 1);
        if (index < 0 || destination < 0 || destination >= collectionSourceRows.Count)
        {
            return;
        }

        BmsCollectionSource[] newOrder = collectionSourceRows.Select(item => item.Source).ToArray();
        (newOrder[index], newOrder[destination]) = (newOrder[destination], newOrder[index]);
        if (CommitCollectionSources(newOrder))
        {
            collectionSourceRows.Move(index, destination);
            foreach (CollectionSourceRow item in collectionSourceRows)
            {
                item.RaiseMoveAvailabilityChanged();
            }
        }
    }

    private bool CommitCollectionSources(IEnumerable<BmsCollectionSource> sources)
        => TryCommitSetting(nameof(CollectionSources), (nameof(Settings.BmsCollectionSources), BmsCollectionSource.Encode(sources)));

    private SettingsIntegerField CreateNetworkField(string settingName, Settings.IntegerRange range, Func<int> currentValue,
        Func<int, string> warning = null)
        => new(range, currentValue, value => TryCommitSetting(settingName, (settingName, value)), warning);

    private IEnumerable<SettingsIntegerField> CreatedNetworkFields =>
        new[]
        {
            externalTableSyncMaxConcurrencyField, urlDownloadMaxFileSizeMiBField, urlDownloadPageLimitMiBField,
            urlDownloadIdleTimeoutSecondsField, playlistUrlImportConcurrencyField,
            externalTableRequestTimeoutSecondsField, externalTableHtmlLimitMiBField, externalTableJsonLimitMiBField,
            bmsCollectionConcurrencyField, urlDownloadHostConcurrencyField, bmsSearchRequestIntervalMillisecondsField
        }.OfType<SettingsIntegerField>();

    /// <summary>設定画面を開き直したとき、通信設定の保存値を表示して入力エラーを消します。</summary>
    private void ClearNetworkFieldInputState()
    {
        foreach (SettingsIntegerField field in CreatedNetworkFields)
        {
            field.ResetInput();
        }
        if (collectionSourceRows != null)
        {
            collectionSourceRows = null;
            RaisePropertyChanged(nameof(CollectionSources));
        }
    }

    /// <summary>表示言語の変更で、通信設定欄の検証文言と収集元の名前を更新します。</summary>
    private void RaiseNetworkFieldValidationChanged()
    {
        foreach (SettingsIntegerField field in CreatedNetworkFields)
        {
            field.RaiseValidationChanged();
        }
        if (collectionSourceRows != null)
        {
            foreach (CollectionSourceRow row in collectionSourceRows)
            {
                row.RaiseDisplayNameChanged();
            }
        }
    }

    /// <summary>BMS自動収集の収集元一つの確定済み状態と、上下操作の可否を表示します。</summary>
    public sealed class CollectionSourceRow : ViewModel
    {
        private readonly SettingsDialogViewModel owner;

        internal CollectionSourceRow(SettingsDialogViewModel owner, BmsCollectionSource source)
        {
            this.owner = owner;
            Source = source;
        }

        /// <summary>保存対象となる行の確定値です。</summary>
        internal BmsCollectionSource Source { get; private set; }

        /// <summary>保存と収集に共通する識別子です。</summary>
        public string Id => Source.Id;

        /// <summary>表示言語に対応する収集元名です。</summary>
        public string DisplayName => Id switch
        {
            "GingerRush" => Resources.Network_collection_source_GingerRush,
            "Konmai" => Resources.Network_collection_source_Konmai,
            "Urls" => Resources.Network_collection_source_Urls,
            "BmsSearch" => Resources.Network_collection_source_BmsSearch,
            "Lr2Ir" => Resources.Network_collection_source_Lr2Ir,
            _ => Id
        };

        /// <summary>収集に使用する設定かどうかを取得し、変更時はこの行の有効性を確定します。</summary>
        public bool IsEnabled
        {
            get => Source.IsEnabled;
            set => owner.SetCollectionSourceEnabled(this, value);
        }

        /// <summary>行を一つ上に移動できるかを返します。</summary>
        public bool CanMoveUp => owner.collectionSourceRows?.IndexOf(this) > 0;

        /// <summary>行を一つ下に移動できるかを返します。</summary>
        public bool CanMoveDown => owner.collectionSourceRows is { } rows && rows.IndexOf(this) is int index
            && index >= 0 && index < rows.Count - 1;

        /// <summary>確定値を反映し、保存失敗の場合も確定値を入力面へ戻します。</summary>
        internal void UpdateSource(BmsCollectionSource source)
        {
            Source = source;
            RaisePropertyChanged(nameof(IsEnabled));
        }

        /// <summary>移動後の上下ボタンの操作可否を通知します。</summary>
        internal void RaiseMoveAvailabilityChanged()
        {
            RaisePropertyChanged(nameof(CanMoveUp));
            RaisePropertyChanged(nameof(CanMoveDown));
        }

        /// <summary>表示言語変更時に収集元名を更新します。</summary>
        internal void RaiseDisplayNameChanged() => RaisePropertyChanged(nameof(DisplayName));
    }
}

/// <summary>
/// 範囲を持つ整数設定一欄の入力と検証の状態です。
/// 有効な値だけを項目ごとに即時保存し、無効な入力は保存せず、入力した文字列を残して欄をエラーにします。
/// </summary>
public sealed class SettingsIntegerField : ViewModel
{
    private readonly Settings.IntegerRange range;
    private readonly Func<int> currentValue;
    private readonly Func<int, bool> commit;
    private readonly Func<int, string> warning;
    private string rejectedText;

    internal SettingsIntegerField(Settings.IntegerRange range, Func<int> currentValue, Func<int, bool> commit, Func<int, string> warning)
    {
        this.range = range;
        this.currentValue = currentValue;
        this.commit = commit;
        this.warning = warning;
    }

    /// <summary>入力欄の文字列です。拒否した入力は、直前の保存値へ戻さず次の入力まで残します。</summary>
    public string Text
    {
        get => rejectedText ?? currentValue().ToString(CultureInfo.InvariantCulture);
        set
        {
            string input = value ?? string.Empty;
            // 前後の空白だけを許す10進整数です。空・整数以外・int範囲を超える桁・範囲外は保存せず、例外も出しません。
            if (!TryParse(input, out int parsed))
            {
                rejectedText = input;
                RaiseValidationChanged();
                return;
            }
            // 保存に失敗した場合は、保存失敗の通知を既存の経路へ任せ、保存値を表示へ戻します。
            rejectedText = null;
            commit(parsed);
            RaiseValidationChanged();
        }
    }

    /// <summary>下限・上限を使用したエラー文言、または有効な確定値についての警告文言です。</summary>
    public string ValidationMessage => rejectedText == null
        ? warning?.Invoke(currentValue()) ?? string.Empty
        : string.Format(Resources.Network_setting_range_error_format, range.Minimum, range.Maximum);

    /// <summary>入力欄の検証表示種別です。無効な入力では <c>Error</c>、警告付きの確定値では <c>Warning</c> です。</summary>
    public string ValidationStatus => rejectedText != null ? "Error" : ValidationMessage.Length == 0 ? string.Empty : "Warning";

    /// <summary>画面に表示された入力を基準に増減し、範囲内で変わる場合だけ確定します。</summary>
    internal bool TryStep(string input, int direction)
    {
        if (!TryParse(input, out int parsed) || !range.Contains(parsed + direction))
        {
            return false;
        }
        Text = (parsed + direction).ToString(CultureInfo.InvariantCulture);
        return true;
    }

    private bool TryParse(string input, out int parsed)
        => int.TryParse(input, NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out parsed)
            && range.Contains(parsed);

    /// <summary>保存値を表示してエラーを消します。</summary>
    internal void ResetInput()
    {
        rejectedText = null;
        RaiseValidationChanged();
    }

    /// <summary>文字列・エラー文言・表示種別の変更を通知します。</summary>
    internal void RaiseValidationChanged()
    {
        RaisePropertyChanged(nameof(Text));
        RaisePropertyChanged(nameof(ValidationMessage));
        RaisePropertyChanged(nameof(ValidationStatus));
    }
}
