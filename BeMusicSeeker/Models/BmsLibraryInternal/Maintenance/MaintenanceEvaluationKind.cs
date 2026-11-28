namespace BeMusicSeeker.Models.BmsLibraryInternal;

/// <summary>保守評価の目的です。評価対象の範囲、譜面の読み直し、保持する保存済み値の扱いを区分ごとに決めます。</summary>
internal enum MaintenanceEvaluationKind
{
    /// <summary>未取得の補完です。保守値が未計算または文字コードが未判定の譜面だけを対象にし、無視指定は保持します。</summary>
    MissingInformation,

    /// <summary>リソーススキャンです。譜面を読み直して資源参照を取り直し、健康度を再計算します。保存済みの文字コード・修正済み状態・文字メタデータ・無視指定は保持し、文字コードが未判定の所持BMSだけ補完します。</summary>
    ResourceScan,

    /// <summary>新規解析です。導入・走査で追加した譜面を、初回の解析と同じく文字コードの判定から評価します。保存済みの無視指定は引き継ぎません。</summary>
    NewAnalysis
}
