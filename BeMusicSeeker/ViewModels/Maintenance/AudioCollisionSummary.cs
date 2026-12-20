using System.Globalization;

namespace BeMusicSeeker.ViewModels;

/// <summary>統合候補と整理候補の衝突名の集計です。比較したファイルの組数には依存しません。</summary>
/// <param name="Conflicts">衝突名の数。件数を表示できない場合はnullです。</param>
/// <param name="Equivalent">そのうち同等と判定した名前の数。未検査の場合はnullです。</param>
internal readonly record struct AudioCollisionSummary(int? Conflicts, int? Equivalent)
{
    /// <summary>丸め前の同等率です。未検査または衝突がない場合はnullです。</summary>
    internal decimal? Percent => Conflicts is > 0 ? 100m * Equivalent / Conflicts : null;

    /// <summary>衝突名の件数を、未確定と0件を区別して表示します。</summary>
    internal string ConflictsText => Conflicts?.ToString(CultureInfo.InvariantCulture) ?? DuplicateMergeAudioDiagnosticPresentation.MissingValue;

    /// <summary>一部だけ同等の場合に丸めで全件同等や全件非同等に見せず、値なしは通常一覧のBGA・MOVIEと揃えます。</summary>
    internal string PercentText => Percent switch
    {
        null => DuplicateMergeAudioDiagnosticPresentation.MissingValue,
        > 0 and < 0.05m => "<0.1%",
        >= 99.95m and < 100 => ">99.9%",
        decimal percent => percent.ToString("0.#'%'", CultureInfo.InvariantCulture)
    };

    /// <summary>一覧に応じた単位で同等率と内訳を表示します。割合がない場合はnullです。</summary>
    internal string FormatTooltip(string format) => Conflicts is > 0 && Equivalent.HasValue
        ? string.Format(format, PercentText, Equivalent, Conflicts - Equivalent, Conflicts)
        : null;

    /// <summary>昇順・降順とも値なしを末尾に置き、値がある行だけ向きを切り替える比較キーを返します。</summary>
    internal static (bool Missing, decimal? Value) SortKey(decimal? value, bool descending)
        => (value is null, descending ? -value : value);
}
