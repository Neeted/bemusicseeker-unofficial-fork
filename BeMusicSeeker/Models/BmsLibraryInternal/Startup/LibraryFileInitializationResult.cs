using System;
using System.Collections.Frozen;
using System.Collections.Generic;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

/// <summary>一回のファイル確定の結果です。起動時は全体同期が再利用する走査面とDB確定済みBMSパスも渡します。</summary>
internal sealed record LibraryFileInitializationResult
{
    /// <summary>今回の取得値を捕捉します。後段で走査をやり直して異なる入力を混ぜません。</summary>
    internal LibraryFileInitializationResult(Lr2SongDbSyncScanSurfaceSnapshot scanSurface = null, IEnumerable<string> committedBmsPaths = null, BmsLibraryOptionsSnapshot options = null)
    {
        ScanSurface = scanSurface;
        Options = options;
        CommittedBmsPaths = committedBmsPaths?.ToFrozenSet(StringComparer.OrdinalIgnoreCase) ?? FrozenSet<string>.Empty;
    }

    /// <summary>正本とcatalogの完全反映の事実です。必要LR2・参照の終端は呼出元が確認します。</summary>
    internal bool CatalogFullyApplied { get; init; }

    /// <summary>保護付き部分解除のため、完全な生成面を持たない全体同期を見送る事実です。不完全走査・保護のみのskipなど従来の経路には設定しません。</summary>
    internal bool SkipLr2Synchronization { get; init; }

    /// <summary>ファイル確定と同じ操作で捕捉した設定。後段の生成・探索へ再読なしで渡します。</summary>
    internal BmsLibraryOptionsSnapshot Options { get; }

    /// <summary>今回の走査が確認した通常出力基点の旧・新表記です。同じ受理済み操作の管理出力反映だけに渡し、無変更なら保持しません。</summary>
    internal (string Previous, string Current)? NormalOutputBasePathChange { get; init; }

    /// <summary>起動時の全体同期で再利用できる走査面。取得対象外や完全適用できなかった場合はnullです。</summary>
    internal Lr2SongDbSyncScanSurfaceSnapshot ScanSurface { get; }

    /// <summary>起動時の走査でDB確定し、全体同期でファイル読取りを省略できるパスです。</summary>
    internal IReadOnlySet<string> CommittedBmsPaths { get; }

    /// <summary>必須UIの成功公開後に登録する、この初期化で捕捉した後続です。日常差分ではnullです。</summary>
    internal LibraryInitializationFollowUp FollowUp { get; init; }
}

/// <summary>モデルの保存済み準備と後続登録を分離し、捕捉入力を共有保留状態なしで返します。</summary>
internal sealed record LibraryInitializationFollowUp(string Reason, bool IncludeMaintenance, long CriticalElapsedMs);

/// <summary>必須譜面情報読込みから補完へ渡す変更不能な解析要否です。候補要約のDB読取りは含みません。</summary>
internal sealed record RequiredChartInfoHydrationResult(bool Succeeded, int OwnerCount, int CandidateOwnerCount, OperationProgressRequest ProgressRequest);

/// <summary>走査中の既存警告条件を、親受付外の通知へ直接渡す変更不能な結果です。</summary>
internal sealed record LibraryScanWarning(LibraryScanWarningKind Kind, string Reason);

/// <summary>既存の走査警告の種類です。表示文言や通知の寿命は画面境界が所有します。</summary>
internal enum LibraryScanWarningKind
{
    EverythingFallback,
    Incomplete,
    EmptyWithExistingData
}
