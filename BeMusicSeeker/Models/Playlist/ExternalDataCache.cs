#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using BeMusicSeeker.Models.Utils;
using Ribbit.Logging;

namespace BeMusicSeeker.Models;

/// <summary>同じ取得元でも解析方法の異なる本文を別々に保存します。</summary>
internal enum ExternalDataKind
{
    /// <summary>MD5とURLの対応表です。</summary>
    Md5UrlMap,
    /// <summary>Stella Uploaderの全件一覧です。</summary>
    StellaUploadFull,
    /// <summary>インポート候補の難易度表リストです。</summary>
    TableList
}

/// <summary>プロファイル内に取得元ごとの正常な本文を一つ保存します。受理条件は各機能のパーサーが判断します。</summary>
/// <param name="root">プロファイル専用の外部データ保存先です。</param>
internal sealed class ExternalDataCache(string root)
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    /// <summary>保存時と同じBOMなしUTF-8の本文を比較するためのSHA-256を返します。</summary>
    internal static string Hash(string content) => Convert.ToHexString(SHA256.HashData(Utf8.GetBytes(content)));

    private string GetPath(ExternalDataKind kind, Uri source)
    {
        (string directory, string extension) = kind switch
        {
            ExternalDataKind.Md5UrlMap => ("md5-url-map", ".tsv"),
            ExternalDataKind.StellaUploadFull => ("stella-upload-full", ".json"),
            ExternalDataKind.TableList => ("table-list", ".json"),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        return Path.Combine(root, directory, Hash(PlaylistUrlCompletionSupport.GetHttpSourceKey(source)) + extension);
    }

    /// <summary>HTTP(S)の保存本文を返します。未保存・読取り不能・直接指定の原本の場合はnullです。</summary>
    internal string? Read(ExternalDataKind kind, Uri source)
    {
        if (source.Scheme is not ("http" or "https")) { return null; }
        try
        {
            using var reader = new StreamReader(LongPathFileSystem.OpenRead(GetPath(kind, source)), Utf8, detectEncodingFromByteOrderMarks: false);
            return reader.ReadToEnd();
        }
        catch (Exception failure) when (failure is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            LogFailure(kind, "read", failure);
            return null;
        }
    }

    /// <summary>解析済みのHTTP(S)本文を保存します。書込み中に要求が退役したら公開前に一時ファイルを破棄します。</summary>
    internal void Write(ExternalDataKind kind, Uri source, string content, Func<bool> isCurrent)
    {
        if (source.Scheme is not ("http" or "https") || !isCurrent()) { return; }
        string path = GetPath(kind, source);
        try
        {
            LongPathFileSystem.CreateDirectory(Path.GetDirectoryName(path) ?? throw new InvalidOperationException(nameof(path)));
            AtomicFileWriter.Write(path, stream =>
            {
                using var writer = new StreamWriter(stream, Utf8, leaveOpen: true);
                writer.Write(content);
            }, (staging, destination) =>
            {
                if (isCurrent()) { LongPathFileSystem.PublishFile(staging, destination); }
                else { LongPathFileSystem.DeleteFile(staging); }
            }, LongPathFileSystem.DeleteFile);
        }
        catch (Exception failure) when (IsStorageFailure(failure))
        {
            LogFailure(kind, "write", failure);
        }
    }

    // AtomicFileWriterは内部故障と後片付けの失敗もIOExceptionで包むため、原因まで確認します。
    private static bool IsStorageFailure(Exception failure) => failure switch
    {
        AggregateException aggregate => aggregate.InnerExceptions.All(IsStorageFailure),
        IOException { InnerException: { } cause } => IsStorageFailure(cause),
        IOException or UnauthorizedAccessException => true,
        _ => false
    };

    private static void LogFailure(ExternalDataKind kind, string operation, Exception failure)
    {
        try { NLogWrapper.FileLogger?.Warn(failure, $"external_cache {operation} kind={kind}"); }
        catch (Exception) { }
    }
}
