namespace BeMusicSeeker.Models.BmsLibraryInternal;

/// <summary>保守評価の目的です。評価対象の範囲、譜面の読み直し、保持する保存済み値の扱いを区分ごとに決めます。</summary>
internal enum MaintenanceEvaluationKind
{
    /// <summary>未取得の補完です。保守値が未計算または文字コードが未判定の譜面だけを対象にし、無視指定は保持します。</summary>
    MissingInformation,

    /// <summary>リソーススキャンです。譜面を読み直して資源参照を取り直し、健康度を再計算します。保存済みの文字コード・修正済み状態・文字メタデータ・無視指定は保持し、文字コードが未判定の所持BMSだけ補完します。</summary>
    ResourceScan,

    /// <summary>新規解析です。導入・走査で追加した譜面を、初回の解析と同じく文字コードの判定から評価します。保存済みの無視指定は引き継ぎません。</summary>
    NewAnalysis,

    /// <summary>文字コード再判定です。保存済みの文字コードの指定と修正済み状態を捨て、初回の解析と同じ自動判定で文字コード名・修正済み状態・文字メタデータ・健康度を決め直します。無視指定は保持します。選択した保留BMSも判定し直し、DBへ保存せず項目へ反映します（修正済み状態は導入候補の発見と同じく自動判定では立てません）。BMSONは対象にしません。</summary>
    EncodingRedetection,

    /// <summary>文字コードの指定・修正済みマークです。指定した名前（空ならマーク。末尾 ? の推定名と unknown は shift_jis にし、未設定は対象外）で読み直し、修正済みにします。譜面ファイルがなければ名前と修正済みだけを変えます。健康度は実ファイルとの照合で計算し、無視指定を保持します。BMSONは対象にしません。</summary>
    EncodingAssignment
}
