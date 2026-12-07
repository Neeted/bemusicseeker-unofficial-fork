#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using BeMusicSeeker.Models.LR2;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

/// <summary>BMZの選曲キーと採点ノーツ数・演奏時間の計算に必要な譜面情報です。</summary>
internal sealed class BmzChartMetadata
{
    private const int HashBatchSize = 900;
    private readonly ChartRow row;

    private BmzChartMetadata(ChartRow row) => this.row = row;

    /// <summary>BMZのライブラリで記録された譜面長です。未記録はnullです。</summary>
    internal long? LengthMs => row.LengthMs;

    /// <summary>対象のSHA-256だけを、BMZのライブラリの索引を使ってまとめて読みます。</summary>
    internal static IReadOnlyDictionary<string, BmzChartMetadata> Load(
        ApplicationDatabaseScope databaseScope, string libraryDbPath, IEnumerable<string> sha256s)
    {
        var charts = new Dictionary<string, BmzChartMetadata>(StringComparer.OrdinalIgnoreCase);
        using SQLiteConnectionEx connection = databaseScope.OpenReadOnly(libraryDbPath);
        foreach (string[] batch in sha256s.Select(hash => hash.ToLowerInvariant()).Distinct(StringComparer.Ordinal)
            .Chunk(HashBatchSize).DefaultIfEmpty(Array.Empty<string>()))
        {
            // スコアが0件でも、ライブラリDBが読めるかを同じ列の照会で確認します。
            string parameters = batch.Length == 0 ? "NULL" : string.Join(", ", Enumerable.Repeat("?", batch.Length));
            foreach (ChartRow chart in connection.Query<ChartRow>($"""
                SELECT sha256 AS Sha256, total_notes AS TotalNotes, length_ms AS LengthMs,
                       has_undefined_ln AS HasUndefinedLn, has_defined_ln AS HasDefinedLn,
                       has_defined_cn AS HasDefinedCn, has_defined_hcn AS HasDefinedHcn, has_defined_hln AS HasDefinedHln,
                       undefined_ln_pairs AS UndefinedLnPairs, defined_ln_pairs AS DefinedLnPairs,
                       defined_cn_pairs AS DefinedCnPairs, defined_hcn_pairs AS DefinedHcnPairs,
                       defined_hln_pairs AS DefinedHlnPairs
                FROM charts
                WHERE sha256 IN ({parameters})
                ORDER BY import_version DESC, id DESC
                """, batch))
            {
                // BMZのメタデータ参照と同じく、同一SHA-256では新しい解析版と行IDを優先します。
                charts.TryAdd(chart.Sha256, new BmzChartMetadata(chart));
            }
        }
        return charts;
    }

    /// <summary>プロファイルのLN設定と譜面のLNフラグから、BMZの通常選曲が使う区分を求めます。</summary>
    internal string ResolveLnPolicy(string lnModePolicy)
    {
        if (!(row.HasUndefinedLn || row.HasDefinedLn || row.HasDefinedCn || row.HasDefinedHcn || row.HasDefinedHln))
        {
            return "ForceLn";
        }

        if (lnModePolicy is "ForceLn" or "ForceCn" or "ForceHcn")
        {
            return lnModePolicy;
        }

        bool hasLn = row.HasDefinedLn || row.HasUndefinedLn && lnModePolicy == "AutoLn";
        bool hasCn = row.HasDefinedCn || row.HasUndefinedLn && lnModePolicy == "AutoCn";
        bool hasHcn = row.HasDefinedHcn || row.HasUndefinedLn && lnModePolicy == "AutoHcn";
        return (hasLn, hasCn, hasHcn, row.HasDefinedHln) switch
        {
            (true, false, false, false) => "ForceLn",
            (false, true, false, false) => "ForceCn",
            (false, false, true, false) => "ForceHcn",
            (false, false, false, true) => "ForceHln",
            _ => row.HasUndefinedLn ? lnModePolicy : "AutoLn"
        };
    }

    /// <summary>区分に応じ、基礎ノーツ数へCN・HCNとして採点する終点の数を加えます。</summary>
    internal int GetScoredNotes(string lnPolicy)
    {
        long explicitEnds = row.DefinedCnPairs + row.DefinedHcnPairs;
        long extraEnds = lnPolicy switch
        {
            "ForceLn" or "ForceHln" => 0,
            "ForceCn" or "ForceHcn" => explicitEnds + row.UndefinedLnPairs + row.DefinedLnPairs + row.DefinedHlnPairs,
            "AutoLn" => explicitEnds,
            "AutoCn" or "AutoHcn" => explicitEnds + row.UndefinedLnPairs,
            _ => throw new ArgumentOutOfRangeException(nameof(lnPolicy), lnPolicy, null)
        };
        return (int)Math.Min(int.MaxValue, row.TotalNotes + extraEnds);
    }

    private sealed class ChartRow
    {
        public string Sha256 { get; set; } = string.Empty;

        public long TotalNotes { get; set; }

        public long? LengthMs { get; set; }

        public bool HasUndefinedLn { get; set; }

        public bool HasDefinedLn { get; set; }

        public bool HasDefinedCn { get; set; }

        public bool HasDefinedHcn { get; set; }

        public bool HasDefinedHln { get; set; }

        public long UndefinedLnPairs { get; set; }

        public long DefinedLnPairs { get; set; }

        public long DefinedCnPairs { get; set; }

        public long DefinedHcnPairs { get; set; }

        public long DefinedHlnPairs { get; set; }
    }
}
