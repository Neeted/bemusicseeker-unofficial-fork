using System;
using BeMusicSeeker.Properties;

namespace BeMusicSeeker.ViewModels;

/// <summary>
/// プレイ履歴の表示対象の選択と保存済みプリセットを提供します。
/// </summary>
internal interface IPlayHistoryDisplaySettingsStore
{
    /// <summary>終了時に保存する表示対象の選択を取得または更新します。</summary>
    string SelectedDisplayTargetIdentity { get; set; }

    /// <summary>確定済みの表示プリセットを JSON で取得します。</summary>
    string DisplayTargetSetsJson { get; }
}

/// <summary>
/// プレイ履歴の表示設定をアプリケーション設定へ接続します。
/// </summary>
internal sealed class SettingsPlayHistoryDisplaySettingsStore : IPlayHistoryDisplaySettingsStore
{
    private readonly Func<Settings> settingsProvider;

    internal SettingsPlayHistoryDisplaySettingsStore(Func<Settings> settingsProvider)
    {
        this.settingsProvider = settingsProvider
            ?? throw new ArgumentNullException(nameof(settingsProvider));
    }

    /// <inheritdoc />
    public string SelectedDisplayTargetIdentity
    {
        get => settingsProvider().PlayHistorySelectedDisplayTargetIdentity;
        set => settingsProvider().PlayHistorySelectedDisplayTargetIdentity = value;
    }

    /// <inheritdoc />
    public string DisplayTargetSetsJson => settingsProvider().PlayHistoryDisplayTargetSetsJson;
}
