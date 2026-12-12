#nullable enable

using System;
using System.IO;
using Tomlyn;
using Tomlyn.Parsing;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

/// <summary>保存された曲長・終了位置と当該プレイのFREQから、演奏時間を秒単位で推定します。</summary>
internal static class BmzPlayDuration
{
    /// <summary>
    /// 完走は曲長を使い、途中終了や完走が不明な成績は終了位置を曲長で上限にします。
    /// 終了位置を必要とする旧記録や曲長のない完走は欠損を返します。
    /// </summary>
    /// <param name="profileDirectory">当該プレイのプロファイルのルート。</param>
    /// <param name="replayPath">当該履歴に紐付くプロファイル相対のリプレイパス。</param>
    /// <param name="chartLengthMs">取得できた譜面長（ミリ秒）。</param>
    /// <param name="endedAtUs">保存された終了位置（マイクロ秒）。</param>
    /// <param name="recordedStop">手動中断または早期終了が記録されたか。</param>
    /// <param name="failed">単曲成績がFAILEDか。</param>
    /// <param name="courseResultAmbiguous">コース各曲のランプがNoPlayで完走を判定できないか。</param>
    internal static int? Estimate(string profileDirectory, string replayPath, long? chartLengthMs,
        long? endedAtUs, bool recordedStop, bool failed, bool courseResultAmbiguous)
    {
        long? chartEndUs = chartLengthMs is >= 0 ? Math.Min(chartLengthMs.Value, long.MaxValue / 1000) * 1000 : null;
        long? playedUs = chartEndUs;
        if (recordedStop || failed || courseResultAmbiguous)
        {
            playedUs = endedAtUs.HasValue ? Math.Max(0, Math.Min(endedAtUs.Value, chartEndUs ?? long.MaxValue)) : null;
        }
        if (!playedUs.HasValue)
        {
            return null;
        }
        if (playedUs.Value == 0)
        {
            return 0;
        }

        int semitones = ReadFreqSemitones(profileDirectory, replayPath);
        int percent = (int)Math.Round(100 * Math.Pow(2, semitones / 12.0), MidpointRounding.AwayFromZero);
        return (int)Math.Min(playedUs.Value / (10_000 * percent), int.MaxValue);
    }

    private static int ReadFreqSemitones(string profileDirectory, string replayPath)
    {
        if (string.IsNullOrEmpty(replayPath) || Path.IsPathRooted(replayPath))
        {
            return 0;
        }
        try
        {
            string root = Path.GetFullPath(profileDirectory);
            string relative = Path.GetRelativePath(root, Path.GetFullPath(replayPath, root));
            if (Path.IsPathRooted(relative) || relative is "." or ".."
                || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                return 0;
            }

            using StreamReader text = File.OpenText(Path.Combine(root, relative));
            // 入力イベントや分岐の配列をオブジェクトにせず、ルートのFREQだけを読む。
            var parser = TomlParser.Create(text);
            while (parser.MoveNext())
            {
                // TOMLの名前付きテーブル配列（[[events]]等）の開始には値の位置が付かない。
                // 以降にルートの値は現れないため、FREQ省略時も入力イベントを走査しない。
                if (parser.Current is { Kind: TomlParseEventKind.StartArray, Span: null })
                {
                    return 0;
                }
                if (parser.Depth == 1 && parser.Current.Kind == TomlParseEventKind.PropertyName
                    && parser.GetPropertyName() == "freq_semitones")
                {
                    if (parser.MoveNext() && parser.Current.Kind == TomlParseEventKind.Integer)
                    {
                        long semitones = parser.Current.GetInt64();
                        if (semitones is >= sbyte.MinValue and <= sbyte.MaxValue)
                        {
                            return (int)Math.Clamp(semitones, -12, 12);
                        }
                    }
                    return 0;
                }
            }
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException or TomlException)
        {
            // リプレイが取得できないプレイの推定には等速を使う。
        }
        return 0;
    }
}
