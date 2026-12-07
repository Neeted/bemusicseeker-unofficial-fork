using System.IO;
using BeMusicSeeker.Models.LR2;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

/// <summary>BMZのDBに保存された成績値を共通の表示値に変換します。</summary>
internal static class BmzScoreValues
{
    /// <summary>BMZのクリア種別ラベルを共通のランプ値に変換します。</summary>
    internal static ClearType ParseClear(string value) => value switch
    {
        "NoPlay" => ClearType.NO_PLAY,
        "Failed" => ClearType.FAILED,
        "AssistEasy" => ClearType.INVALID,
        "LightAssistEasy" => ClearType.L_ASSIST,
        "Easy" => ClearType.EASY,
        "Normal" => ClearType.CLEAR,
        "Hard" => ClearType.HARD,
        "ExHard" => ClearType.EX_HARD,
        "FullCombo" => ClearType.FC,
        "Perfect" => ClearType.PA,
        "Max" => ClearType.MAX,
        _ => throw new InvalidDataException($"Unknown BMZ clear type: {value}")
    };
}
