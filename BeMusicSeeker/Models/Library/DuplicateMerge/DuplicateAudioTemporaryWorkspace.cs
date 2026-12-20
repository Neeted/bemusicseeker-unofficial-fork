#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Runtime;
using Ribbit.Logging;
using Ribbit.Media.Audio;
using EntryIdentity = BeMusicSeeker.Models.Utils.LongPathFileSystem.TemporaryEntryIdentity;

namespace BeMusicSeeker.Models;

/// <summary>詳細窓を開き直しても、一時PCMへの予約と削除未確認の作業領域だけを保持します。</summary>
internal sealed class DuplicateAudioTemporaryStorage
{
    private readonly object gate = new();
    private readonly List<DuplicateAudioTemporaryWorkspace> pending = [];
    private long reservedBytes;

    /// <summary>完成済み、書込み中、未回収を合わせた上限を、物理的に割り当てる前に適用します。</summary>
    internal void Reserve(long bytes)
    {
        lock (gate)
        {
            DuplicateAudioPreview.CheckBudget(bytes, DuplicateAudioTemporaryWorkspace.DiskPcmBudget - reservedBytes);
            reservedBytes += bytes;
        }
    }

    /// <summary>確実に消えたPCMまたはまだ物理確保していない予約分だけを戻します。</summary>
    internal void Refund(long bytes)
    {
        lock (gate) { reservedBytes -= bytes; }
    }

    /// <summary>解放済みの作業領域を一回回収し、必要なら次の操作に引き継ぎます。</summary>
    internal void Retire(DuplicateAudioTemporaryWorkspace workspace)
    {
        if (workspace.TryCleanup()) { return; }
        lock (gate) { pending.Add(workspace); }
    }

    /// <summary>開始時点で回収を待っていた領域だけを一巡調べます。I/O中は容量のロックを保持しません。</summary>
    internal void RetryPending()
    {
        DuplicateAudioTemporaryWorkspace[] waiting;
        lock (gate)
        {
            waiting = [.. pending];
            pending.Clear();
        }
        foreach (DuplicateAudioTemporaryWorkspace workspace in waiting) { Retire(workspace); }
    }
}

/// <summary>一譜面の完成PCMを必要時だけ管理子へ置き、作成時に特定した実体だけを回収します。</summary>
internal sealed class DuplicateAudioTemporaryWorkspace(Func<string> createDirectory, Func<string, bool> canRemove,
    Func<string, ulong>? getAvailableBytes = null, Action<string>? validateLocation = null,
    DuplicateAudioTemporaryStorage? storage = null) : IDisposable
{
    internal const long DiskPcmBudget = 1024L * 1024 * 1024;
    private readonly Func<string, ulong> availableBytes = getAvailableBytes ?? LongPathFileSystem.GetAvailableDiskBytes;
    private readonly DuplicateAudioTemporaryStorage owner = storage ?? new();
    private readonly Dictionary<string, (long Bytes, EntryIdentity? Created)> reservations = new(StringComparer.Ordinal);
    private string? directory;
    private EntryIdentity? ownedDirectory;
    private bool retired;

    /// <summary>既存の起動時一時セッションを利用し、登録・選択されたライブラリの内側へは書き出しません。</summary>
    internal static DuplicateAudioTemporaryWorkspace ForApplication(DuplicateAudioInspectionTarget target,
        Func<IReadOnlyList<string>>? captureLibraryRoots = null, DuplicateAudioTemporaryStorage? storage = null)
        => ForManagedStorage(target, TempDirectoryPublisher.ResolutionAsync, check => TempDirectoryPublisher.Get("audio-inspection", check),
            TempDirectoryPublisher.IsManagedPath, captureLibraryRoots, storage);

    /// <summary>管理ルートと最終の管理子を作成前に照合し、実際のPCMの保存先も開く前に再確認します。</summary>
    internal static DuplicateAudioTemporaryWorkspace ForManagedStorage(DuplicateAudioInspectionTarget target,
        Func<Task<TemporaryDirectoryResolution>> resolve, Func<Action<string>, string> create, Func<string, bool> canRemove,
        Func<IReadOnlyList<string>>? captureLibraryRoots = null, DuplicateAudioTemporaryStorage? storage = null,
        Func<string, bool, string>? resolvePhysicalDirectory = null)
    {
        Func<string, bool, string> resolvePhysical = resolvePhysicalDirectory ?? LongPathFileSystem.ResolvePhysicalDirectoryPath;
        return new(Create, canRemove, validateLocation: path => CheckLocation(path, allowUncreated: false, CaptureInputs()), storage: storage);

        string Create()
        {
            Task<TemporaryDirectoryResolution> resolution = resolve();
            if (!resolution.IsCompletedSuccessfully)
            {
                throw new DuplicateAudioPreviewException(DuplicateAudioPreviewFailure.TemporaryUnavailable);
            }
            string[] inputs = CaptureInputs();
            CheckLocation(resolution.Result.EffectiveRoot, allowUncreated: true, inputs);
            // 管理セッションの排他内へ渡すのは捕捉済みのパスと、その読み取り検査だけです。
            return create(path => CheckLocation(path, allowUncreated: true, inputs));
        }

        string[] CaptureInputs() => [.. target.SourceFolders.Prepend(target.Folder)
            .Concat(captureLibraryRoots?.Invoke() ?? []).Distinct(StringComparer.Ordinal)];

        void CheckLocation(string directory, bool allowUncreated, string[] inputs)
        {
            string physical = ResolvePhysical(directory, allowUncreated, resolvePhysical);
            // 大小文字だけ違う登録先も個別に確認し、外側だと証明できない場所には開きません。
            foreach (string input in inputs)
            {
                string inputPhysical = ResolvePhysical(input, false, resolvePhysical);
                if (LongPathFileSystem.ComparePhysicalDirectories(physical, inputPhysical) != LongPathFileSystem.PhysicalDirectoryRelation.Outside)
                {
                    throw new DuplicateAudioPreviewException(DuplicateAudioPreviewFailure.TemporaryUnavailable, directory);
                }
            }
        }
    }

    private static string ResolvePhysical(string path, bool allowUncreated, Func<string, bool, string> resolve)
    {
        try { return resolve(path, allowUncreated); }
        catch (Exception failure) when (DuplicateMergeFolderScan.IsInputOutputFailure(failure) || failure is Win32Exception)
        {
            LogCleanup(path, failure);
            throw new DuplicateAudioPreviewException(DuplicateAudioPreviewFailure.TemporaryUnavailable, path, failure);
        }
    }

    /// <summary>完成品を置くストリームだけを開きます。書式と容量の確定後で、合成開始前に呼ばれます。</summary>
    internal Stream Open(bool keepWav, AudioPcmFormat format, out FloatPcmFile file)
    {
        ObjectDisposedException.ThrowIf(retired, this);
        long bytes = format.ByteCount;
        owner.Reserve(bytes);
        bool trackFile = false;
        try
        {
            if (directory == null)
            {
                directory = createDirectory();
                ownedDirectory = LongPathFileSystem.IdentifyTemporaryDirectory(directory);
            }
            validateLocation?.Invoke(directory);
            if (!IsOwnedDirectory()) { throw new IOException("The managed temporary directory changed."); }
            ulong space = availableBytes(directory);
            if ((ulong)bytes > space)
            {
                throw new DuplicateAudioPreviewException(DuplicateAudioPreviewFailure.TemporaryUnavailable,
                    DuplicateAudioPreview.FormatByteLimit(bytes, (long)space));
            }
            string path = GetPath(directory, keepWav);
            // PreallocationSize は生成中にも領域を確保します。未完成でも削除を確認するまでは数えます。
            if (!reservations.TryAdd(path, (bytes, null))) { throw new IOException("The temporary PCM path is already reserved."); }
            trackFile = true;
            file = new FloatPcmFile(path, format);
            FileStream writer;
            try
            {
                writer = new FileStream(path, new FileStreamOptions
                {
                    Access = FileAccess.Write,
                    Mode = FileMode.CreateNew,
                    Options = FileOptions.SequentialScan,
                    PreallocationSize = bytes
                });
            }
            catch (IOException failure) when (failure.HResult is unchecked((int)0x80070050) or unchecked((int)0x800700B7))
            {
                // FILE_EXISTS / ALREADY_EXISTS: 既存の別物は作成も確保もしていません。
                Refund(path);
                throw;
            }
            try
            {
                EntryIdentity created = LongPathFileSystem.IdentifyTemporaryEntry(writer.SafeFileHandle, directory: false);
                reservations[path] = (bytes, created);
                file = file with { OpenSource = candidate => OpenOwnedPcm(candidate, created) };
                return writer;
            }
            catch
            {
                writer.Dispose();
                throw;
            }
        }
        catch (Exception failure) when (IsTemporaryFailure(failure) || failure is Win32Exception or InvalidOperationException)
        {
            LogCleanup(directory ?? string.Empty, failure);
            throw new DuplicateAudioPreviewException(DuplicateAudioPreviewFailure.TemporaryUnavailable, directory, failure);
        }
        finally
        {
            if (!trackFile) { owner.Refund(bytes); }
        }
    }

    private static Stream OpenOwnedPcm(string path, EntryIdentity created)
    {
        var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            // 比較・試聴へ渡す同じハンドルを照合し、開き直したパスの別の音を使いません。
            if (LongPathFileSystem.IdentifyTemporaryEntry(reader.SafeFileHandle, directory: false) != created)
            {
                throw new IOException("The temporary PCM file was replaced.");
            }
            return reader;
        }
        catch (Exception failure)
        {
            reader.Dispose();
            if (failure is Win32Exception) { throw new IOException("The temporary PCM file identity could not be verified.", failure); }
            throw;
        }
    }

    /// <summary>未完成・読取り不能の側を回収します。削除を確認できない予約は次の版の一時容量へ戻しません。</summary>
    internal void Discard(FloatPcmFile file) => ReclaimFile(file.Path);

    public void Dispose()
    {
        if (retired) { return; }
        retired = true;
        owner.Retire(this);
    }

    /// <summary>試聴の解放後に限り、所有する作業領域とPCMの不存在を確認します。</summary>
    internal bool TryCleanup()
    {
        if (directory is not { } root) { return true; }
        foreach (string path in reservations.Keys.ToArray()) { ReclaimFile(path); }
        if (reservations.Count != 0 || !RemoveOrConfirmAbsent(root, ownedDirectory, isFile: false)) { return false; }
        directory = null;
        return true;
    }

    private void ReclaimFile(string path)
    {
        if (reservations.TryGetValue(path, out (long Bytes, EntryIdentity? Created) reservation) && RemoveOrConfirmAbsent(path, reservation.Created, isFile: true))
        {
            Refund(path);
        }
    }

    private void Refund(string path)
    {
        if (reservations.Remove(path, out (long Bytes, EntryIdentity? Created) reservation)) { owner.Refund(reservation.Bytes); }
    }

    private bool IsOwnedDirectory() => directory != null && ownedDirectory is { } created
        && LongPathFileSystem.IdentifyTemporaryDirectory(directory) == created;

    private bool RemoveOrConfirmAbsent(string path, EntryIdentity? created, bool isFile)
    {
        try
        {
            // 別の親で得た「不存在」も別エントリも、元のPCMの削除を証明しません。
            if (isFile && !IsOwnedDirectory()) { return false; }
            if (!ConfirmAbsent(path))
            {
                if (created == null || !canRemove(path) || !LongPathFileSystem.DeleteIdentifiedTemporaryEntry(path, created.Value))
                {
                    return false;
                }
                if (!ConfirmAbsent(path)) { return false; }
            }
            return !isFile || IsOwnedDirectory();
        }
        catch (Exception failure) when (DuplicateMergeFolderScan.IsInputOutputFailure(failure) || failure is Win32Exception)
        {
            LogCleanup(path, failure);
            return false;
        }
    }

    private static bool ConfirmAbsent(string path)
    {
        try { _ = LongPathFileSystem.GetAttributes(path); }
        catch (Exception failure) when (LongPathFileSystem.IsNotFoundFailure(failure)) { return true; }
        catch (Exception failure) when (DuplicateMergeFolderScan.IsInputOutputFailure(failure) || failure is Win32Exception)
        {
            LogCleanup(path, failure);
        }
        return false;
    }

    internal static bool IsTemporaryFailure(Exception failure) => failure is IOException or UnauthorizedAccessException;

    private static string GetPath(string root, bool keepWav) => Path.Combine(root, keepWav ? "a.pcm" : "b.pcm");

    internal static void LogCleanup(string path, Exception failure)
        => NLogWrapper.FileLogger?.Error(failure, "Comparison temporary PCM: " + path);
}
