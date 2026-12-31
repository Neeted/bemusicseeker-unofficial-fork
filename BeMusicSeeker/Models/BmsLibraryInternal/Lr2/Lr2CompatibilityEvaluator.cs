using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using BeMusicSeeker.Models.Utils;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

[Flags]
internal enum Lr2CompatibilityWarningFlags
{
    None = 0,
    PathEncodingUnsupported = 1,
    PathTooLong = 2,
    ResourcePathEncodingUnsupported = 4,
    ResourcePathTooLong = 8
}

internal readonly struct Lr2ResourceReferenceEvaluation(
    Lr2CompatibilityWarningFlags warningFlags,
    int? maxRelativeCp932Bytes,
    bool hasParentTraversal)
{
    public Lr2CompatibilityWarningFlags WarningFlags { get; } = warningFlags;

    public int? MaxRelativeCp932Bytes { get; } = maxRelativeCp932Bytes;

    public bool HasParentTraversal { get; } = hasParentTraversal;

    public bool HasWarning => WarningFlags != Lr2CompatibilityWarningFlags.None;
}

internal readonly struct Lr2ResourcePathEvaluationContext(
    int? chartDirectoryCp932Bytes,
    bool chartDirectoryEncodingSupported)
{
    public int? ChartDirectoryCp932Bytes { get; } = chartDirectoryCp932Bytes;

    public bool ChartDirectoryEncodingSupported { get; } = chartDirectoryEncodingSupported;
}

internal static class Lr2CompatibilityEvaluator
{
    internal const int MaxLegacyPathBytes = 259;

    private static readonly Encoding StrictShiftJis = Encoding.GetEncoding(
        "shift_jis",
        EncoderFallback.ExceptionFallback,
        DecoderFallback.ExceptionFallback);

    private static readonly char[] InvalidPathChars = Path.GetInvalidPathChars();

    /// <summary>
    /// ファイル名を含む譜面パスのCP932表現可否とバイト長だけを判定します。
    /// 全譜面の読込みで保存用のフォルダ・親CRCを再計算しないよう、警告を独立して求めます。
    /// </summary>
    internal static Lr2CompatibilityWarningFlags EvaluateChartPathWarnings(string chartPath)
    {
        if (!TryGetCp932ByteCount(chartPath, out int pathBytes))
        {
            return Lr2CompatibilityWarningFlags.PathEncodingUnsupported;
        }
        return pathBytes > MaxLegacyPathBytes
            ? Lr2CompatibilityWarningFlags.PathTooLong
            : Lr2CompatibilityWarningFlags.None;
    }

    internal static bool IsLegacyChartPathCompatible(string chartPath)
    {
        return EvaluateChartPathWarnings(chartPath) == Lr2CompatibilityWarningFlags.None;
    }

    internal static bool IsLegacyRootPathCompatible(string rootPath)
    {
        if (string.IsNullOrWhiteSpace(rootPath))
        {
            return false;
        }
        try
        {
            string normalizedRoot = LongPathFileSystem.TrimTrailingDirectorySeparators(LongPathFileSystem.NormalizePathForStorage(rootPath));
            if (normalizedRoot.StartsWith(@"\\?\", StringComparison.Ordinal)
                || normalizedRoot.StartsWith(@"\\.\", StringComparison.Ordinal))
            {
                return false;
            }
            return IsLegacyChartPathCompatible(Path.Combine(normalizedRoot, "a.bms"));
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
        {
            return false;
        }
    }

    /// <summary>解析時のCP932走査で保守値へ集約した三事実を返します。通常資源の実採用原文からLR2原文を逆算しません。</summary>
    internal static Lr2ResourceReferenceEvaluation EvaluateResourceReferences(ChartFile chart)
    {
        ResourceHealthMaintenanceSnapshot facts = chart?.ResourceHealthMaintenanceSnapshot;
        return new Lr2ResourceReferenceEvaluation(
            (Lr2CompatibilityWarningFlags)(facts?.Lr2WarningFlags ?? 0)
                & (Lr2CompatibilityWarningFlags.ResourcePathEncodingUnsupported | Lr2CompatibilityWarningFlags.ResourcePathTooLong),
            facts?.Lr2ResourceMaxRelativeCp932Bytes, facts?.Lr2ResourceHasParentTraversal == true);
    }

    internal static Lr2ResourceReferenceEvaluation ReevaluateResourceReferencesForRelocatedPath(
        string chartPath,
        int? maxRelativeCp932Bytes,
        Lr2CompatibilityWarningFlags previousFlags)
    {
        Lr2CompatibilityWarningFlags flags = previousFlags & Lr2CompatibilityWarningFlags.ResourcePathEncodingUnsupported;
        Lr2ResourcePathEvaluationContext context = CreateResourcePathEvaluationContext(chartPath);
        if (maxRelativeCp932Bytes.HasValue
            && TryGetResolvedResourcePathCp932ByteCount(context, maxRelativeCp932Bytes.Value, out int resolvedBytes)
            && resolvedBytes > MaxLegacyPathBytes)
        {
            flags |= Lr2CompatibilityWarningFlags.ResourcePathTooLong;
        }

        return new Lr2ResourceReferenceEvaluation(flags, maxRelativeCp932Bytes, hasParentTraversal: false);
    }

    /// <summary>移転先の経路に依存する保守事実を更新します。親参照を含む場合は最大相対長だけでは再計算できないため、再解析まで既存の資源診断を維持します。</summary>
    internal static ResourceHealthMaintenanceSnapshot RefreshRelocatedMaintenanceFacts(
        ResourceHealthMaintenanceSnapshot value, string path)
    {
        if (value == null || (!value.Lr2WarningFlags.HasValue && !value.Lr2ResourceMaxRelativeCp932Bytes.HasValue
            && !value.Lr2ResourceHasParentTraversal.HasValue))
        {
            return value;
        }

        Lr2CompatibilityWarningFlags pathFlags = EvaluateChartPathWarnings(path);
        var previousFlags = (Lr2CompatibilityWarningFlags)(value.Lr2WarningFlags ?? 0);
        Lr2ResourceReferenceEvaluation resourceEvaluation = value.Lr2ResourceHasParentTraversal == true
            ? new Lr2ResourceReferenceEvaluation(previousFlags & (Lr2CompatibilityWarningFlags.ResourcePathEncodingUnsupported | Lr2CompatibilityWarningFlags.ResourcePathTooLong), value.Lr2ResourceMaxRelativeCp932Bytes, hasParentTraversal: true)
            : ReevaluateResourceReferencesForRelocatedPath(path, value.Lr2ResourceMaxRelativeCp932Bytes, previousFlags);
        return value with
        {
            Path = path,
            Lr2WarningFlags = (int)(pathFlags | resourceEvaluation.WarningFlags),
            Lr2ResourceMaxRelativeCp932Bytes = resourceEvaluation.MaxRelativeCp932Bytes,
            Lr2ResourceHasParentTraversal = value.Lr2ResourceHasParentTraversal,
            Origin = MaintenanceInfoOrigin.Calculated
        };
    }

    internal static bool TryGetCp932ByteCount(string value, out int byteCount)
    {
        byteCount = 0;
        if (string.IsNullOrEmpty(value))
        {
            return true;
        }
        if (TryGetAsciiByteCount(value, out byteCount))
        {
            return true;
        }
        try
        {
            byteCount = StrictShiftJis.GetByteCount(value);
            return true;
        }
        catch (EncoderFallbackException)
        {
            return false;
        }
    }

    /// <summary>同じCP932走査で各原文の長さを集約するため、配置に依存する共通値を一度だけ作ります。</summary>
    internal static Lr2ResourcePathEvaluationContext CreateResourcePathEvaluationContext(string chartPath)
    {
        try
        {
            string directory = Path.GetDirectoryName(chartPath ?? string.Empty);
            if (string.IsNullOrWhiteSpace(directory))
            {
                return new Lr2ResourcePathEvaluationContext(null, chartDirectoryEncodingSupported: true);
            }
            return TryGetCp932ByteCount(directory, out int directoryBytes)
                ? new Lr2ResourcePathEvaluationContext(directoryBytes, chartDirectoryEncodingSupported: true)
                : new Lr2ResourcePathEvaluationContext(null, chartDirectoryEncodingSupported: false);
        }
        catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
        {
            return new Lr2ResourcePathEvaluationContext(null, chartDirectoryEncodingSupported: false);
        }
    }

    /// <summary>一原文の親参照とCP932長を集約します。復号不能でも親参照は保持し、置換後文字列から長さを逆算しません。</summary>
    internal static void ApplyResourcePathEvaluation(
        Lr2ResourcePathEvaluationContext context,
        string rawPath,
        ref Lr2CompatibilityWarningFlags flags,
        ref int? maxRelativeBytes,
        ref bool hasParentTraversal,
        bool decodeUnsupported = false)
    {
        hasParentTraversal |= HasParentTraversalSegment(rawPath);
        if (decodeUnsupported)
        {
            flags |= Lr2CompatibilityWarningFlags.ResourcePathEncodingUnsupported;
            return;
        }
        if (!TryGetCp932ByteCount(rawPath, out _))
        {
            flags |= Lr2CompatibilityWarningFlags.ResourcePathEncodingUnsupported;
            return;
        }

        if (!TryGetResourceRelativePathCp932ByteCount(rawPath, out int relativeBytes))
        {
            return;
        }

        maxRelativeBytes = Math.Max(maxRelativeBytes.GetValueOrDefault(), relativeBytes);
        if (TryGetResolvedResourcePathCp932ByteCount(context, relativeBytes, out int resolvedBytes)
            && resolvedBytes > MaxLegacyPathBytes)
        {
            flags |= Lr2CompatibilityWarningFlags.ResourcePathTooLong;
        }
    }

    private static bool TryGetResourceRelativePathCp932ByteCount(
        string rawPath,
        out int byteCount)
    {
        if (!TryNormalizeRelativeResourcePathForByteCount(rawPath, out string relativePath))
        {
            relativePath = rawPath;
        }
        return TryGetCp932ByteCount(relativePath, out byteCount);
    }

    private static bool HasParentTraversalSegment(string rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return false;
        }

        if (rawPath.AsSpan().IndexOfAny('/', '\\') < 0) { return rawPath == ".."; }
        string normalized = rawPath.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        foreach (string segment in normalized.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == "..")
            {
                return true;
            }
        }
        return false;
    }

    private static bool TryGetResolvedResourcePathCp932ByteCount(
        Lr2ResourcePathEvaluationContext context,
        int relativeBytes,
        out int byteCount)
    {
        byteCount = 0;
        if (!context.ChartDirectoryEncodingSupported)
        {
            return false;
        }
        if (!context.ChartDirectoryCp932Bytes.HasValue)
        {
            byteCount = relativeBytes;
            return true;
        }
        byteCount = context.ChartDirectoryCp932Bytes.Value + 1 + relativeBytes;
        return true;
    }

    private static bool TryGetAsciiByteCount(string value, out int byteCount)
    {
        byteCount = 0;
        if (value == null)
        {
            return false;
        }
        foreach (char ch in value)
        {
            if (ch > 0x7f)
            {
                byteCount = 0;
                return false;
            }
        }
        byteCount = value.Length;
        return true;
    }

    private static bool TryNormalizeRelativeResourcePathForByteCount(string rawPath, out string relativePath)
    {
        relativePath = null;
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return false;
        }

        string normalized = rawPath.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        normalized = normalized.TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (normalized.Length == 0
            || normalized.IndexOfAny(InvalidPathChars) >= 0
            || Path.IsPathRooted(normalized))
        {
            return false;
        }
        if (!normalized.Contains(Path.DirectorySeparatorChar))
        {
            if (normalized is "." or "..") { return false; }
            relativePath = normalized;
            return true;
        }

        var segments = new List<string>();
        foreach (string segment in normalized.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == ".")
            {
                continue;
            }
            if (segment == "..")
            {
                return false;
            }
            segments.Add(segment);
        }
        if (segments.Count == 0)
        {
            return false;
        }
        relativePath = string.Join(Path.DirectorySeparatorChar.ToString(), segments);
        return true;
    }
}
