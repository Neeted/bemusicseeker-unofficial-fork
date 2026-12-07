#nullable enable

namespace BeMusicSeeker.Models.BmsLibraryInternal;

/// <summary>一回のBMZ取得で参照するプロファイル、DBの場所、通常成績の区分を固定します。</summary>
/// <param name="DataDirectory">選択したBMZデータフォルダ。未設定なら空文字列。</param>
/// <param name="ProfileId">利用者が確定したプロファイルID。未設定なら空文字列。</param>
/// <param name="ScoreDbPath">確定したプロファイルのスコアDBパス。解決できない場合は空文字列。</param>
/// <param name="LibraryDbPath">BMZデータフォルダのライブラリDBパス。解決できない場合は空文字列。</param>
/// <param name="RuleMode">DBと同じ表記の採点ルール。プロファイルを解釈できない場合はnull。</param>
/// <param name="LnModePolicy">DBと同じ表記のプロファイルのLN設定。プロファイルを解釈できない場合はnull。</param>
/// <param name="FailureMessage">プロファイル選択が成立しない場合の内部診断。成功時と未設定時は空文字列。</param>
internal sealed record BmzScoreReadContext(
    string DataDirectory,
    string ProfileId,
    string ScoreDbPath,
    string LibraryDbPath,
    string? RuleMode,
    string? LnModePolicy,
    string FailureMessage);
