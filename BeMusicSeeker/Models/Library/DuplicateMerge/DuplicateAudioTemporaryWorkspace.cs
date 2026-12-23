#nullable enable
using System;
using System.ComponentModel;
using System.IO;
using BeMusicSeeker.Models.Utils;
using Ribbit.Logging;
using Ribbit.Media.Audio;

namespace BeMusicSeeker.Models;

/// <summary>一譜面の完成PCMを必要時だけ専用の一時フォルダへ置き、使用後にフォルダごと削除します。</summary>
/// <param name="createDirectory">最初の書込みで一度だけ呼び、この作業領域だけが使う新しいフォルダを返します。</param>
/// <param name="getAvailableBytes">保存先の空き容量を返します。既定はディスクの空き容量です。</param>
internal sealed class DuplicateAudioTemporaryWorkspace(Func<string> createDirectory, Func<string, ulong>? getAvailableBytes = null) : IDisposable
{
    internal const long DiskPcmBudget = 1024L * 1024 * 1024;
    private readonly Func<string, ulong> availableBytes = getAvailableBytes ?? LongPathFileSystem.GetAvailableDiskBytes;
    private string? directory;
    private long reservedBytes;
    private bool retired;

    /// <summary>アプリの管理一時セッションの中に、検査用の独立したフォルダを使います。</summary>
    internal static DuplicateAudioTemporaryWorkspace ForApplication() => new(() => TempDirectoryPublisher.Get("audio-inspection"));

    /// <summary>完成品を置くストリームだけを開きます。書式と容量の確定後で、合成開始前に呼ばれます。</summary>
    internal Stream Open(bool keepWav, AudioPcmFormat format, out FloatPcmFile file)
    {
        ObjectDisposedException.ThrowIf(retired, this);
        long bytes = format.ByteCount;
        DuplicateAudioPreview.CheckBudget(bytes, DiskPcmBudget - reservedBytes);
        try
        {
            directory ??= createDirectory();
            ulong space = availableBytes(directory);
            if ((ulong)bytes > space)
            {
                throw new DuplicateAudioPreviewException(DuplicateAudioPreviewFailure.TemporaryUnavailable,
                    DuplicateAudioPreview.FormatByteLimit(bytes, (long)space));
            }
            string path = Path.Combine(directory, keepWav ? "a.pcm" : "b.pcm");
            var writer = new FileStream(path, new FileStreamOptions
            {
                Access = FileAccess.Write,
                Mode = FileMode.CreateNew,
                Options = FileOptions.SequentialScan,
                PreallocationSize = bytes
            });
            // PreallocationSize は生成中にも領域を確保します。未完成でも削除するまでは数えます。
            reservedBytes += bytes;
            file = new FloatPcmFile(path, format);
            return writer;
        }
        catch (Exception failure) when (IsTemporaryFailure(failure) || failure is Win32Exception or InvalidOperationException)
        {
            LogCleanup(directory ?? string.Empty, failure);
            throw new DuplicateAudioPreviewException(DuplicateAudioPreviewFailure.TemporaryUnavailable, directory, failure);
        }
    }

    /// <summary>未完成・読取り不能の側を削除します。削除できなければ、同じ準備の残り容量へ戻しません。</summary>
    internal void Discard(FloatPcmFile file)
    {
        try
        {
            File.Delete(file.Path);
            reservedBytes -= file.Format.ByteCount;
        }
        catch (Exception failure) when (IsTemporaryFailure(failure)) { LogCleanup(file.Path, failure); }
    }

    /// <summary>試聴の解放後に、専用フォルダの削除を一度だけ試します。残った分は一時フォルダの共通の整理に任せます。</summary>
    public void Dispose()
    {
        if (retired) { return; }
        retired = true;
        if (directory == null) { return; }
        try { Directory.Delete(directory, recursive: true); }
        catch (Exception failure) when (IsTemporaryFailure(failure)) { LogCleanup(directory, failure); }
    }

    internal static bool IsTemporaryFailure(Exception failure) => failure is IOException or UnauthorizedAccessException;

    internal static void LogCleanup(string path, Exception failure)
        => NLogWrapper.FileLogger?.Error(failure, "Comparison temporary PCM: " + path);
}
