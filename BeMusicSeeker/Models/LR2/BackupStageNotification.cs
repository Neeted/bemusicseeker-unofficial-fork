#nullable enable

namespace BeMusicSeeker.Models.LR2;

/// <summary>LR2バックアップと、公開後のDB最適化を構成する処理の段階です。</summary>
internal enum BackupStage
{
    /// <summary>選択対象を作業ディレクトリへコピーします。</summary>
    Copy,
    /// <summary>作業ディレクトリを日付世代として公開します。</summary>
    Publish,
    /// <summary>保持数を超える旧世代を削除します。</summary>
    Prune,
    /// <summary>最適化するDBの排他を取得し、接続を開きます。</summary>
    OpenDatabase,
    /// <summary>DBの領域を整理します。</summary>
    Vacuum,
    /// <summary>DBの索引を再構築します。</summary>
    Reindex
}

/// <summary>段階の通知が表す状態です。</summary>
internal enum BackupStageState
{
    Started,
    Completed,
    Failed
}

/// <summary>最適化するDBの種別です。</summary>
internal enum BackupDatabaseKind
{
    /// <summary>DBを対象にしない段階です。</summary>
    None,
    Song,
    Score
}

/// <summary>正常に保存を省略した理由です。</summary>
internal enum BackupSkipReason
{
    /// <summary>省略していません。</summary>
    None,
    /// <summary>保存する対象が選択されていません。</summary>
    NoTarget,
    /// <summary>最新世代から保存間隔が経過していません。</summary>
    NotDue
}

/// <summary>
/// 実行した段階の開始または終端を表す変更不能な事実です。実行しなかった段階は通知しません。
/// </summary>
/// <param name="Stage">処理の段階。</param>
/// <param name="State">開始、完了、失敗の別。</param>
/// <param name="ElapsedMilliseconds">終端での段階の実時間。開始では0です。</param>
/// <param name="DatabaseKind">DBの段階での種別。</param>
/// <param name="DatabaseOrdinal">同じ種別の中での1からの通番。DBの段階以外は0です。</param>
/// <param name="DatabaseName">画面に示すDBのファイル名。性能ログには出力しません。</param>
internal sealed record BackupStageNotification(
    BackupStage Stage,
    BackupStageState State,
    long ElapsedMilliseconds = 0L,
    BackupDatabaseKind DatabaseKind = BackupDatabaseKind.None,
    int DatabaseOrdinal = 0,
    string? DatabaseName = null);
