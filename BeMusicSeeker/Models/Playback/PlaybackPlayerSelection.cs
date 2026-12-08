using System;
using BeMusicSeeker.Properties;

namespace BeMusicSeeker.Models;

/// <summary>一覧再生で選べるプレイヤーです。</summary>
internal enum PlaybackPlayerKind
{
    Internal,
    Mbmplay,
    Custom,
    Ubmplay,
    BmiIdxView,
    Lr2
}

/// <summary>旧選択を従来の設定名で保ち、追加方式と重複しない一つの選択へ解決します。</summary>
internal static class PlaybackPlayerSelection
{
    /// <summary>追加方式が未設定なら、旧フラグを従来の起動順で読み取ります。</summary>
    internal static PlaybackPlayerKind Read(Settings settings) => settings.ExternalPlaybackPlayer switch
    {
        nameof(PlaybackPlayerKind.Mbmplay) => PlaybackPlayerKind.Mbmplay,
        nameof(PlaybackPlayerKind.Custom) => PlaybackPlayerKind.Custom,
        _ when settings.UsePlayeruBMplay => PlaybackPlayerKind.Ubmplay,
        _ when settings.UsePlayerBMIIDXView => PlaybackPlayerKind.BmiIdxView,
        _ when settings.UsePlayerLR2body => PlaybackPlayerKind.Lr2,
        _ => PlaybackPlayerKind.Internal
    };

    /// <summary>一つの選択と、それに必要な既存・追加設定を同じ保存へ渡すための差分を作ります。</summary>
    internal static (string Name, object Value)[] GetChanges(PlaybackPlayerKind kind) =>
    [
        (nameof(Settings.ExternalPlaybackPlayer), IsLaunchOnly(kind) ? kind.ToString() : string.Empty),
        (nameof(Settings.UsePlayeruBMplay), kind == PlaybackPlayerKind.Ubmplay),
        (nameof(Settings.UsePlayerBMIIDXView), kind == PlaybackPlayerKind.BmiIdxView),
        (nameof(Settings.UsePlayerLR2body), kind == PlaybackPlayerKind.Lr2)
    ];

    /// <summary>再生状態を所有せず、別窓の起動だけを行う方式かを判定します。</summary>
    internal static bool IsLaunchOnly(PlaybackPlayerKind kind) => kind is PlaybackPlayerKind.Mbmplay or PlaybackPlayerKind.Custom;

    /// <summary>確定した方式の実行ファイルと引数の組を読み取ります。</summary>
    internal static (string Path, string Arguments) ReadProgram(Settings settings, PlaybackPlayerKind kind) => kind switch
    {
        PlaybackPlayerKind.Mbmplay => (settings.MbmplayExecutablePath, settings.MbmplayArguments),
        PlaybackPlayerKind.Custom => (settings.CustomPlaybackExecutablePath, settings.CustomPlaybackArguments),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    /// <summary>選択中の方式の実行ファイル・引数と、mBMplayでのbmson再生設定を保存対象にします。</summary>
    internal static (string Name, object Value)[] GetProgramChanges(PlaybackPlayerKind kind, string path, string arguments, bool mbmplayPlaysBmson) => kind switch
    {
        PlaybackPlayerKind.Mbmplay =>
        [
            (nameof(Settings.MbmplayExecutablePath), path),
            (nameof(Settings.MbmplayArguments), arguments),
            (nameof(Settings.MbmplayPlaysBmson), mbmplayPlaysBmson)
        ],
        PlaybackPlayerKind.Custom =>
        [
            (nameof(Settings.CustomPlaybackExecutablePath), path),
            (nameof(Settings.CustomPlaybackArguments), arguments)
        ],
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
}

/// <summary>次の別窓起動に使う確定済みの実行ファイル、解析済みの再生引数、対応形式の設定です。</summary>
internal sealed record ExternalPlaybackProgram(PlaybackPlayerKind Kind, string ExecutablePath, ExternalProgramArgumentTemplate Arguments, bool MbmplayPlaysBmson = false)
{
    /// <summary>譜面を指定せず操作できるmBMplayの停止と、一覧からの手動送りを扱えるかを示します。</summary>
    internal bool IsMbmplay => Kind == PlaybackPlayerKind.Mbmplay;

    /// <summary>任意の外部プレイヤー、またはbmsonを有効にしたmBMplayでbmsonを開けます。</summary>
    internal bool SupportsBmson => !IsMbmplay || MbmplayPlaysBmson;

    /// <summary>別窓で開けるローカル譜面の形式とファイル拡張子を確認します。</summary>
    internal bool CanOpen(ChartFile chart) =>
        ChartFileKindResolver.IsSupportedChartFilePath(chart.Path)
        && (chart.Kind == ChartFileKind.Bmson
            ? SupportsBmson && ChartFileKindResolver.IsBmsonFilePath(chart.Path)
            : !ChartFileKindResolver.IsBmsonFilePath(chart.Path));

    /// <summary>保存済みの再生引数を起動時に読み込みます。無効な引数では指定の方式の起動を拒否します。</summary>
    internal static ExternalPlaybackProgram Read(Settings settings, PlaybackPlayerKind kind)
    {
        (string path, string arguments) = PlaybackPlayerSelection.ReadProgram(settings, kind);
        RightClickProgramActionValidator.ParseArgumentTemplate(arguments, out ExternalProgramArgumentTemplate parsed);
        return new(kind, path, parsed, settings.MbmplayPlaysBmson);
    }
}
