using System;
using System.Collections.Generic;
using System.IO;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

internal enum ChartResourceKind
{
    Unknown,
    Audio,
    Image,
    Movie
}

internal enum ChartResourcePathNormalizationStatus
{
    Valid,
    Empty,
    InvalidPath,
    RootedOrAbsolute,
    ParentTraversalUnsupported,
    MissingFileName,
    UnknownKind,
    MalformedSyntax
}

internal readonly struct ChartResourcePathNormalizationResult(
    string normalizedPath,
    ChartResourcePathNormalizationStatus status)
{
    public string NormalizedPath { get; } = normalizedPath ?? string.Empty;

    public ChartResourcePathNormalizationStatus Status { get; } = status;

    public bool IsValid => Status == ChartResourcePathNormalizationStatus.Valid;
}

internal static class ChartResourcePathNormalizer
{
    private static readonly char[] invalidPathChars = Path.GetInvalidPathChars();

    /// <summary>
    /// 確定した参照名の区切りと拡張子の別名を揃えます。参照全体が空白だけの場合を除き、各要素の名前の空白は変えません。
    /// </summary>
    public static ChartResourcePathNormalizationResult AnalyzeReferencePathForLookup(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return new ChartResourcePathNormalizationResult(string.Empty, ChartResourcePathNormalizationStatus.Empty);
        }
        string normalized = path.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        normalized = normalized.TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (normalized.Length == 0)
        {
            return new ChartResourcePathNormalizationResult(string.Empty, ChartResourcePathNormalizationStatus.Empty);
        }
        if (normalized.IndexOfAny(invalidPathChars) >= 0)
        {
            return new ChartResourcePathNormalizationResult(string.Empty, ChartResourcePathNormalizationStatus.InvalidPath);
        }
        if (Path.IsPathRooted(normalized))
        {
            return new ChartResourcePathNormalizationResult(string.Empty, ChartResourcePathNormalizationStatus.RootedOrAbsolute);
        }
        // 参照の大半は区切りのないファイル名です。分割と連結を省きます。
        if (!normalized.Contains(Path.DirectorySeparatorChar))
        {
            return normalized == "." ? new ChartResourcePathNormalizationResult(string.Empty, ChartResourcePathNormalizationStatus.Empty)
                : normalized == ".." ? new ChartResourcePathNormalizationResult(string.Empty, ChartResourcePathNormalizationStatus.ParentTraversalUnsupported)
                : new ChartResourcePathNormalizationResult(NormalizeExtensionAlias(normalized), ChartResourcePathNormalizationStatus.Valid);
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
                return new ChartResourcePathNormalizationResult(string.Empty, ChartResourcePathNormalizationStatus.ParentTraversalUnsupported);
            }
            segments.Add(segment);
        }
        if (segments.Count == 0)
        {
            return new ChartResourcePathNormalizationResult(string.Empty, ChartResourcePathNormalizationStatus.Empty);
        }
        string joined = string.Join(Path.DirectorySeparatorChar.ToString(), segments);
        return new ChartResourcePathNormalizationResult(NormalizeExtensionAlias(joined), ChartResourcePathNormalizationStatus.Valid);
    }

    public static string NormalizeReferencePathForLookup(string path)
    {
        ChartResourcePathNormalizationResult result = AnalyzeReferencePathForLookup(path);
        return result.IsValid ? result.NormalizedPath : string.Empty;
    }

    public static string NormalizeRelativePathForLookup(string rootDirectory, string filePath)
    {
        if (string.IsNullOrWhiteSpace(rootDirectory) || string.IsNullOrWhiteSpace(filePath))
        {
            return string.Empty;
        }
        string normalizedRoot = Path.GetFullPath(rootDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string normalizedFile = Path.GetFullPath(filePath);
        if (!normalizedFile.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }
        string relativePath = normalizedFile.Substring(normalizedRoot.Length);
        return NormalizeReferencePathForLookup(relativePath);
    }

    public static string NormalizeFileNameForLookup(string fileName)
    {
        if (string.IsNullOrEmpty(fileName))
        {
            return string.Empty;
        }
        string normalized = fileName.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        try
        {
            normalized = Path.GetFileName(normalized);
        }
        catch
        {
            return string.Empty;
        }
        if (string.IsNullOrEmpty(normalized) || normalized.IndexOfAny(invalidPathChars) >= 0)
        {
            return string.Empty;
        }
        return StripLookupExtension(NormalizeExtensionAlias(normalized));
    }

    /// <summary>拡張子を除いた索引キーを返します。本体が空白だけの名前は保ち、本体が空の名前は接頭辞があっても空にします。</summary>
    public static string NormalizeResourceKeyForLookup(string path)
    {
        string key = StripLookupExtension(NormalizeReferencePathForLookup(path));
        return Path.EndsInDirectorySeparator(key) ? string.Empty : key;
    }

    public static string GetLookupFileName(string path)
    {
        string normalized = NormalizeReferencePathForLookup(path);
        if (string.IsNullOrEmpty(normalized))
        {
            return string.Empty;
        }
        return NormalizeFileNameForLookup(Path.GetFileName(normalized));
    }

    public static ChartResourceKind ClassifyPath(string path)
    {
        string normalized = NormalizeReferencePathForLookup(path);
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return ChartResourceKind.Unknown;
        }
        string extension = Path.GetExtension(normalized);
        if (string.IsNullOrWhiteSpace(extension))
        {
            return ChartResourceKind.Unknown;
        }
        if (ChartResourceExtensions.IsAudioExtension(extension))
        {
            return ChartResourceKind.Audio;
        }
        if (ChartResourceExtensions.IsImageExtension(extension))
        {
            return ChartResourceKind.Image;
        }
        if (ChartResourceExtensions.IsMovieExtension(extension))
        {
            return ChartResourceKind.Movie;
        }
        return ChartResourceKind.Unknown;
    }

    public static ChartResourceKind ClassifyReferencePathExtension(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return ChartResourceKind.Unknown;
        }
        string normalized = path.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        string extension;
        try
        {
            extension = Path.GetExtension(normalized);
        }
        catch
        {
            return ChartResourceKind.Unknown;
        }
        if (string.IsNullOrWhiteSpace(extension))
        {
            return ChartResourceKind.Unknown;
        }
        extension = ChartResourceExtensions.ResolveLookupAliasExtension(extension);
        if (ChartResourceExtensions.IsAudioExtension(extension))
        {
            return ChartResourceKind.Audio;
        }
        if (ChartResourceExtensions.IsImageExtension(extension))
        {
            return ChartResourceKind.Image;
        }
        if (ChartResourceExtensions.IsMovieExtension(extension))
        {
            return ChartResourceKind.Movie;
        }
        return ChartResourceKind.Unknown;
    }

    private static string NormalizeExtensionAlias(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }
        string extension = Path.GetExtension(value);
        if (string.IsNullOrWhiteSpace(extension))
        {
            return value;
        }
        string aliasExtension = ChartResourceExtensions.ResolveLookupAliasExtension(extension);
        if (string.Equals(extension, aliasExtension, StringComparison.OrdinalIgnoreCase))
        {
            return value;
        }
        return Path.ChangeExtension(value, aliasExtension);
    }

    private static string StripLookupExtension(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }
        string extension = Path.GetExtension(value);
        return string.IsNullOrWhiteSpace(extension) ? value : Path.ChangeExtension(value, null);
    }
}
