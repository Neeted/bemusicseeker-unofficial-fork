using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

/// <summary>
/// 一回の操作の中で、段階ごとの経過時間を合計する診断専用の入れ物です。
/// 同じ段階を対象ごとに繰り返しても一つの値へ集計し、操作の結果・例外・解放の時機には関与しません。単一のスレッドの流れで使います。
/// </summary>
internal sealed class OperationPhaseTimings<TPhase> where TPhase : struct, Enum
{
    private readonly Dictionary<TPhase, long> elapsedTicks = [];

    /// <summary>段階の計測を開始します。返した範囲の破棄で加算するため、途中の例外でも到達した段階が残ります。</summary>
    internal Scope Measure(TPhase phase) => new(this, phase);

    /// <summary>段階の合計ミリ秒を返します。到達していない段階は<see langword="null"/>です。</summary>
    internal long? GetMilliseconds(TPhase phase)
        => elapsedTicks.TryGetValue(phase, out long ticks) ? (long)Stopwatch.GetElapsedTime(0, ticks).TotalMilliseconds : null;

    /// <summary>ログの値へ整形します。未到達・欠測を0で補わず<c>none</c>とします。</summary>
    internal static string Format(long? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "none";

    /// <summary>段階の合計ミリ秒をログの値として返します。</summary>
    internal string Format(TPhase phase) => Format(GetMilliseconds(phase));

    /// <summary>一回の計測範囲です。</summary>
    internal readonly struct Scope(OperationPhaseTimings<TPhase> owner, TPhase phase) : IDisposable
    {
        private readonly long startedAt = Stopwatch.GetTimestamp();

        /// <summary>開始からの経過を段階の合計へ加えます。</summary>
        public void Dispose()
        {
            owner.elapsedTicks.TryGetValue(phase, out long total);
            owner.elapsedTicks[phase] = total + (Stopwatch.GetTimestamp() - startedAt);
        }
    }
}

/// <summary>推定後の導入準備の段階です。</summary>
internal enum EstimatedInstallPreparationPhase
{
    /// <summary>導入候補の計画。</summary>
    Plan,
    /// <summary>同梱物の列挙。</summary>
    ComponentCapture,
    /// <summary>実際に変更する範囲の準備。</summary>
    PhysicalScope,
    /// <summary>管理出力の受付の判定。</summary>
    Admission
}

/// <summary>推定先への移動の段階です。<see cref="Total"/>は他の二つを含みます。</summary>
internal enum EstimatedInstallMovePhase
{
    /// <summary>一件の移動準備の全体。</summary>
    Total,
    /// <summary>管理出力の受付の判定。</summary>
    Admission,
    /// <summary>コピーと改名による物理的な準備。</summary>
    Prepare
}

/// <summary>変更セッションの確定の段階です。互いに重なりません。</summary>
internal enum LibraryMutationCommitPhase
{
    /// <summary>TXTの判定からDB保存と、それに続く共通の反映まで。</summary>
    StorageApply,
    /// <summary>入力元の後片付けと、導入項目への反映。</summary>
    SourceCleanup,
    /// <summary>資源索引への反映に必要なフォルダの列挙。</summary>
    ResourceScan,
    /// <summary>資源索引の反映。</summary>
    ResourceIndexApply,
    /// <summary>既存譜面の収集。</summary>
    ExistingChartCollection,
    /// <summary>導入保守と、追加譜面の詳細情報の生成。</summary>
    InstallMaintenance
}
