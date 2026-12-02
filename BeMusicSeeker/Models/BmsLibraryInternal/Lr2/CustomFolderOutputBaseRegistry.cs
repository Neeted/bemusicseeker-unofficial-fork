using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BeMusicSeeker.Models.Utils;
using Newtonsoft.Json;
using Ribbit.Util.Extensions;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

internal sealed class CustomFolderOutputBaseEntry
{
    public string Name { get; set; } = string.Empty;

    public string Path { get; set; } = string.Empty;
}

internal static class CustomFolderOutputBaseRegistry
{
    internal static IReadOnlyList<string> DeserializeBaseDirectories(string serialized)
    {
        return DeserializeBaseDirectories(serialized, throwOnInvalidJson: false);
    }

    internal static IReadOnlyList<string> DeserializeBaseDirectoriesStrict(string serialized)
    {
        return DeserializeBaseDirectories(serialized, throwOnInvalidJson: true);
    }

    private static IReadOnlyList<string> DeserializeBaseDirectories(string serialized, bool throwOnInvalidJson)
    {
        if (string.IsNullOrWhiteSpace(serialized))
        {
            return [];
        }

        try
        {
            string[] paths = JsonConvert.DeserializeObject<string[]>(serialized) ?? [];
            return NormalizeBaseDirectories(paths);
        }
        catch (JsonException) when (!throwOnInvalidJson)
        {
            return [];
        }
        catch (JsonException ex)
        {
            throw new ArgumentException(BeMusicSeeker.Properties.Resources.LibraryDirectoryPreflightCauseInvalidConfiguration, nameof(serialized), ex);
        }
    }

    internal static string SerializeBaseDirectories(IEnumerable<string> paths)
    {
        return JsonConvert.SerializeObject(NormalizeBaseDirectories(paths));
    }

    internal static IReadOnlyList<string> NormalizeBaseDirectories(IEnumerable<string> paths)
    {
        return [.. (paths ?? [])
            .Select(NormalizeDirectoryPath)
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)];
    }

    internal static IReadOnlyList<CustomFolderOutputBaseEntry> CreateAdditionalEntries(IEnumerable<string> paths)
    {
        return [.. NormalizeBaseDirectories(paths)
            .Select(path => new CustomFolderOutputBaseEntry
            {
                Name = GetDirectoryDisplayName(path),
                Path = path
            })
            .Where(entry => !string.IsNullOrWhiteSpace(entry.Name))];
    }

    /// <summary>追加名なしでは既定先の値をそのまま返し、指定した追加名だけを登録から解決します。未登録名はnullを返します。</summary>
    internal static string ResolveNormalOutputBaseDirectory(
        string savedBaseName,
        string defaultBaseDirectory,
        string serializedAdditionalBaseDirectories)
        => ResolveNormalOutputBaseDirectory(savedBaseName, defaultBaseDirectory,
            ReadAdditionalEntries(serializedAdditionalBaseDirectories));

    /// <summary>保存名が追加先を参照するときだけ、設定の登録一覧を読み取ります。</summary>
    internal static IEnumerable<CustomFolderOutputBaseEntry> ReadAdditionalEntries(string serialized)
    {
        foreach (CustomFolderOutputBaseEntry entry in CreateAdditionalEntries(DeserializeBaseDirectories(serialized)))
        {
            yield return entry;
        }
    }

    /// <summary>保存名が空なら既定先、追加名なら登録順で最初に一致するパスを返します。</summary>
    internal static string ResolveNormalOutputBaseDirectory(
        string savedBaseName,
        string defaultBaseDirectory,
        IEnumerable<CustomFolderOutputBaseEntry> additionalEntries)
    {
        string name = NormalizeBaseName(savedBaseName);
        return string.IsNullOrWhiteSpace(name)
            ? defaultBaseDirectory
            : additionalEntries.FirstOrDefault(entry => string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase))?.Path;
    }

    internal static bool TryResolveNormalOutputBaseDirectory(
        string savedBaseName,
        string defaultBaseDirectory,
        string serializedAdditionalBaseDirectories,
        out string outputBaseDirectory)
    {
        outputBaseDirectory = ResolveNormalOutputBaseDirectory(savedBaseName, defaultBaseDirectory, serializedAdditionalBaseDirectories);
        return !string.IsNullOrWhiteSpace(outputBaseDirectory);
    }

    /// <summary>追加先の保存名は未登録でも表示へ残し、空名だけを通常先の表示名として扱います。</summary>
    internal static string GetDisplayName(
        string savedBaseName,
        string defaultBaseDirectory,
        string serializedAdditionalBaseDirectories)
    {
        string normalizedSavedName = NormalizeBaseName(savedBaseName);
        if (!string.IsNullOrWhiteSpace(normalizedSavedName)) { return normalizedSavedName; }

        return GetDirectoryDisplayName(defaultBaseDirectory);
    }

    internal static bool ContainsBaseName(string savedBaseName, string serializedAdditionalBaseDirectories)
    {
        string normalizedSavedName = NormalizeBaseName(savedBaseName);
        return !string.IsNullOrWhiteSpace(normalizedSavedName)
            && CreateAdditionalEntries(DeserializeBaseDirectories(serializedAdditionalBaseDirectories))
                .Any(entry => string.Equals(entry.Name, normalizedSavedName, StringComparison.OrdinalIgnoreCase));
    }

    internal static string NormalizeBaseName(string name)
    {
        return string.IsNullOrWhiteSpace(name)
            ? null
            : name.Trim().RemoveInvalidFileNameChars();
    }

    internal static string GetDirectoryDisplayName(string path)
    {
        string normalized = NormalizeDirectoryPath(path);
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return string.Empty;
        }

        string trimmed = normalized.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string name = Path.GetFileName(trimmed);
        return string.IsNullOrWhiteSpace(name) ? trimmed : name;
    }

    internal static string RenameLastDirectoryName(string path, string newName)
    {
        string normalizedPath = NormalizeDirectoryPath(path);
        string normalizedName = NormalizeBaseName(newName);
        if (string.IsNullOrWhiteSpace(normalizedPath))
        {
            throw new ArgumentException(BeMusicSeeker.Properties.Resources.Error_OutputDirectoryNotSet, nameof(path));
        }
        if (string.IsNullOrWhiteSpace(normalizedName))
        {
            throw new ArgumentException(BeMusicSeeker.Properties.Resources.Error_CustomFolderOutputBaseNameEmpty, nameof(newName));
        }

        string trimmed = normalizedPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string parent = Path.GetDirectoryName(trimmed);
        if (string.IsNullOrWhiteSpace(parent))
        {
            throw new ArgumentException(BeMusicSeeker.Properties.Resources.Error_CannotRenameRootDirectory, nameof(path));
        }

        return NormalizeDirectoryPath(Path.Combine(parent, normalizedName));
    }

    /// <summary>
    /// 出力 base を LongPath の保存表現へ正規化し、drive root を保持します。
    /// 不正な非空値は更新入口の typed 検査へ渡せるよう保持します。
    /// </summary>
    /// <param name="path">正規化する出力 base。</param>
    /// <returns>正規化済み path、または trim 済みの不正な非空値。</returns>
    internal static string NormalizeDirectoryPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            return LongPathFileSystem.TrimTrailingDirectorySeparators(
                LongPathFileSystem.NormalizePathForStorage(path.Trim()));
        }
        catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
        {
            // 不正な非空設定は消さず、更新入口で typed failure にできます。
            return path.Trim();
        }
    }
}
