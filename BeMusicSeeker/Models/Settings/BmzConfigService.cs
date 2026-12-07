#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.Utils;
using Tomlyn;
using Tomlyn.Model;

namespace BeMusicSeeker.Models;

/// <summary>BMZの設定を読み取り専用で参照し、成績取得先と照合に必要なプロファイル設定を解決します。</summary>
internal static class BmzConfigService
{
    /// <summary>インストーラー版の標準データフォルダを返します。</summary>
    internal static string GetDefaultDataDirectory()
    {
        string appDataPath = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return appDataPath.Length == 0 ? string.Empty : Path.Combine(appDataPath, "BMZ Player");
    }

    /// <summary>データフォルダ直下の profiles から、BMZで使用可能な形式のプロファイルIDを列挙します。</summary>
    internal static IReadOnlyList<string> GetProfileIds(string dataDirectory)
    {
        if (!IsDataDirectorySpecified(dataDirectory))
        {
            return [];
        }

        try
        {
            return [.. LongPathFileSystem.EnumerateDirectories(Path.Combine(dataDirectory, "profiles"), "*", SearchOption.TopDirectoryOnly)
                .Select(Path.GetFileName)
                .OfType<string>()
                .Where(IsProfileIdValid)
                .Order(StringComparer.Ordinal)];
        }
        catch (Exception failure) when (IsConfigReadFailure(failure))
        {
            return [];
        }
    }

    /// <summary>フォルダ選択時の初期候補として、BMZが使用中のプロファイルIDを返します。候補が得られない場合は空文字列です。</summary>
    internal static string GetActiveProfileId(string dataDirectory)
    {
        if (!IsDataDirectorySpecified(dataDirectory))
        {
            return string.Empty;
        }

        try
        {
            TomlTable? config = ReadTable(Path.Combine(dataDirectory, "config.toml"));
            if (config?.TryGetValue("active_profile", out object? value) == true
                && value is string profileId
                && IsProfileIdValid(profileId)
                && LongPathFileSystem.DirectoryExists(Path.Combine(dataDirectory, "profiles", profileId)))
            {
                return profileId;
            }
        }
        catch (Exception failure) when (IsConfigReadFailure(failure))
        {
        }
        return string.Empty;
    }

    /// <summary>BMZデータフォルダのライブラリDBパスを返します。絶対パスのデータフォルダが指定されていない場合は空文字列です。</summary>
    internal static string GetLibraryDbPath(string dataDirectory)
        => IsDataDirectorySpecified(dataDirectory) ? Path.Combine(dataDirectory, "library.db") : string.Empty;

    /// <summary>確定したプロファイルのスコアDBパスを、ファイルの有無に関係なく返します。</summary>
    internal static string GetScoreDbPath(string dataDirectory, string profileId)
        => IsDataDirectorySpecified(dataDirectory) && IsProfileIdValid(profileId)
            ? Path.Combine(dataDirectory, "profiles", profileId, "score.db")
            : string.Empty;

    /// <summary>確定済みのIDで入力を解決します。設定とDBファイルの有無を確認し、SQLiteの読取りは取得側に委ねます。</summary>
    internal static BmzScoreReadContext CreateReadContext(string dataDirectory, string profileId)
    {
        string scoreDbPath = GetScoreDbPath(dataDirectory, profileId);
        if (string.IsNullOrWhiteSpace(dataDirectory) || string.IsNullOrWhiteSpace(profileId))
        {
            return new(dataDirectory ?? string.Empty, profileId ?? string.Empty, string.Empty, string.Empty, null, null, string.Empty);
        }
        if (scoreDbPath.Length == 0)
        {
            return new(dataDirectory, profileId, string.Empty, string.Empty, null, null, "Invalid BMZ data directory or profile ID.");
        }

        string libraryDbPath = GetLibraryDbPath(dataDirectory);
        string profilePath = Path.Combine(dataDirectory, "profiles", profileId, "profile.toml");
        string? ruleMode;
        string? lnModePolicy;
        try
        {
            TomlTable? profile = ReadTable(profilePath);
            if (profile?.TryGetValue("play", out object? value) != true || value is not TomlTable play)
            {
                return new(dataDirectory, profileId, scoreDbPath, libraryDbPath, null, null, "Missing BMZ profile [play] table.");
            }

            ruleMode = GetRuleMode(play);
            lnModePolicy = GetLnModePolicy(play);
            if (ruleMode == null || lnModePolicy == null)
            {
                return new(dataDirectory, profileId, scoreDbPath, libraryDbPath, null, null, "Invalid BMZ profile rule_mode or ln_mode_policy.");
            }
        }
        catch (Exception failure) when (IsConfigReadFailure(failure))
        {
            return new(dataDirectory, profileId, scoreDbPath, libraryDbPath, null, null, failure.Message);
        }

        string failureMessage = string.Empty;
        if (!LongPathFileSystem.FileExists(scoreDbPath))
        {
            failureMessage = "BMZ score.db is missing or inaccessible.";
        }
        else if (!LongPathFileSystem.FileExists(libraryDbPath))
        {
            failureMessage = "BMZ library.db is missing or inaccessible.";
        }
        return new(dataDirectory, profileId, scoreDbPath, libraryDbPath, ruleMode, lnModePolicy, failureMessage);
    }

    private static bool IsDataDirectorySpecified(string dataDirectory)
        => !string.IsNullOrWhiteSpace(dataDirectory) && Path.IsPathFullyQualified(dataDirectory);

    private static bool IsProfileIdValid(string profileId)
        => profileId is { Length: >= 1 and <= 64 }
            && profileId.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-');

    private static TomlTable? ReadTable(string path)
    {
        // BMZの設定はUTF-8。読み取れないバイトを置換文字で受理しないようにします。
        using var reader = new StreamReader(LongPathFileSystem.OpenRead(path), new UTF8Encoding(true, true), detectEncodingFromByteOrderMarks: false);
        return TomlSerializer.Deserialize<TomlTable>(reader);
    }

    private static string? GetRuleMode(TomlTable play)
        => play.TryGetValue("rule_mode", out object? value)
            ? value is "Beatoraja" or "Lr2Oraja" or "Dx" ? (string)value : null
            : "Beatoraja";

    // 設定のsnake_caseを、スコアDBで使われる区分の表記へ揃えます。
    private static string? GetLnModePolicy(TomlTable play)
        => play.TryGetValue("ln_mode_policy", out object? value)
            ? value switch
            {
                "auto_ln" => "AutoLn",
                "auto_cn" => "AutoCn",
                "auto_hcn" => "AutoHcn",
                "force_ln" => "ForceLn",
                "force_cn" => "ForceCn",
                "force_hcn" => "ForceHcn",
                _ => null
            }
            : "AutoLn";

    private static bool IsConfigReadFailure(Exception failure)
        => failure is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or TomlException;
}
