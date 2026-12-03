#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace BeMusicSeeker.Models;

/// <summary>HTMLの解析だけを標準入出力で受け付ける専用の子プロセスを実行します。</summary>
internal static class PlaylistHtmlAnalysisWorker
{
    /// <summary>通常起動の初期化より前に専用処理へ分岐する引数です。</summary>
    internal const string Switch = "--playlist-html-analysis-worker";

    /// <summary>専用プロセスの終了コードを返し、故障時はstderrに内部診断を出力します。</summary>
    internal static int RunFromCommandLine(string[] args)
    {
        try
        {
            if (args.Length != 2)
            {
                throw new ArgumentException("The HTML analysis worker requires a completion map.");
            }

            using Stream input = Console.OpenStandardInput();
            using Stream output = Console.OpenStandardOutput();
            Run(input, output, args[1], PlaylistUrlAcquisitionWorkflow.ParseDownloadHtmlPage, TimeProvider.System);
            return 0;
        }
        catch (Exception failure)
        {
            // 例外のメッセージには取得した文書の一部が含まれる可能性があります。
            Console.Error.WriteLine(failure.GetType().FullName);
            return 1;
        }
    }

    /// <summary>親と同じ単調時計を使い、一つずつ解析して要求境界のEOFで終了します。</summary>
    internal static void Run(Stream input, Stream output, string completionMapName,
        Func<Uri, string, PlaylistCollectionPage> parse, TimeProvider timeProvider)
    {
        using var completion = new PlaylistHtmlAnalysisCompletion(completionMapName, create: false);
        using var reader = new BinaryReader(input, Encoding.UTF8, leaveOpen: true);
        using var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);

        while (PlaylistHtmlAnalysisProtocol.ReadRequest(reader) is { } request)
        {
            long analysisStart = timeProvider.GetTimestamp();
            completion.PublishStart(analysisStart);
            PlaylistCollectionPage page = parse(request.Uri, request.Text);
            completion.Publish(timeProvider.GetElapsedTime(analysisStart));
            PlaylistHtmlAnalysisProtocol.WritePage(writer, page);
            writer.Flush();
        }
    }
}

/// <summary>親子間で、元のUTF-16コード単位と解決済み候補をサイズ付きで受け渡します。</summary>
internal static class PlaylistHtmlAnalysisProtocol
{
    /// <summary>一つの要求を、文書全体のバイト配列を作らずに送ります。</summary>
    internal static void WriteRequest(BinaryWriter writer, Uri uri, string text)
    {
        writer.Write((byte)1);
        WriteString(writer, uri.OriginalString);
        WriteString(writer, text);
        writer.Flush();
    }

    /// <summary>一つの要求を取得し、要求境界のEOFで協調終了を示します。</summary>
    internal static (Uri Uri, string Text)? ReadRequest(BinaryReader reader)
    {
        int marker = reader.BaseStream.ReadByte();
        if (marker == -1) { return null; }
        if (marker != 1) { throw new InvalidDataException("Invalid HTML analysis request marker."); }
        return (ReadUri(reader), ReadString(reader));
    }

    /// <summary>HTMLの候補と二種類の未対応方式を列挙順のまま送ります。</summary>
    internal static void WritePage(BinaryWriter writer, PlaylistCollectionPage page)
    {
        writer.Write(page.DownloadLinks.Count);
        foreach ((Uri uri, PlaylistPackageCandidateRole? role, PlaylistCollectionDocumentKind kind) in page.DownloadLinks)
        {
            WriteString(writer, uri.OriginalString);
            WriteRole(writer, role);
            writer.Write((int)kind);
        }

        WriteRoles(writer, page.UnsupportedRoles);
        WriteRoles(writer, page.ManualUnsupportedRoles);
    }

    /// <summary>子が返したHTMLの候補と未対応方式を復元します。</summary>
    internal static PlaylistCollectionPage ReadPage(BinaryReader reader)
    {
        int count = ReadCount(reader);
        var links = new List<(Uri Uri, PlaylistPackageCandidateRole? Role, PlaylistCollectionDocumentKind Kind)>();
        for (int i = 0; i < count; i++)
        {
            Uri uri = ReadUri(reader);
            PlaylistPackageCandidateRole? role = ReadRole(reader);
            var kind = (PlaylistCollectionDocumentKind)reader.ReadInt32();
            if (!Enum.IsDefined(kind)) { throw new InvalidDataException("Invalid HTML analysis document kind."); }
            links.Add((uri, role, kind));
        }

        return new PlaylistCollectionPage(links.AsReadOnly(), ReadRoles(reader), ReadRoles(reader));
    }

    private static void WriteRoles(BinaryWriter writer, IReadOnlyList<PlaylistPackageCandidateRole?> roles)
    {
        writer.Write(roles.Count);
        foreach (PlaylistPackageCandidateRole? role in roles) { WriteRole(writer, role); }
    }

    private static IReadOnlyList<PlaylistPackageCandidateRole?> ReadRoles(BinaryReader reader)
    {
        int count = ReadCount(reader);
        var roles = new List<PlaylistPackageCandidateRole?>();
        for (int i = 0; i < count; i++) { roles.Add(ReadRole(reader)); }
        return roles.AsReadOnly();
    }

    private static void WriteRole(BinaryWriter writer, PlaylistPackageCandidateRole? role)
        => writer.Write(role.HasValue ? (int)role.Value : -1);

    private static PlaylistPackageCandidateRole? ReadRole(BinaryReader reader)
    {
        int value = reader.ReadInt32();
        if (value == -1) { return null; }
        var role = (PlaylistPackageCandidateRole)value;
        if (!Enum.IsDefined(role)) { throw new InvalidDataException("Invalid HTML analysis package role."); }
        return role;
    }

    private static Uri ReadUri(BinaryReader reader) => new(ReadString(reader), UriKind.Absolute);

    private static void WriteString(BinaryWriter writer, string value)
    {
        writer.Write(value.Length);
        writer.Write(MemoryMarshal.AsBytes(value.AsSpan()));
    }

    private static string ReadString(BinaryReader reader)
        => string.Create(ReadCount(reader), reader.BaseStream,
            static (chars, input) => input.ReadExactly(MemoryMarshal.AsBytes(chars)));

    private static int ReadCount(BinaryReader reader)
    {
        int count = reader.ReadInt32();
        if (count < 0) { throw new InvalidDataException("Invalid HTML analysis frame length."); }
        return count;
    }
}

/// <summary>各子の解析区間を本文と結果の転送から独立して伝え、完了と期限の競合を裁定します。</summary>
internal sealed class PlaylistHtmlAnalysisCompletion : IDisposable
{
    private const long Pending = 0;
    private const long Stopping = -1;
    private const int StartIndex = 0;
    private const int CompletionIndex = 1;
    private const int MappingSize = 2 * sizeof(long);
    private readonly MemoryMappedFile map;
    private readonly MemoryMappedViewAccessor view;
    private readonly EventWaitHandle started;

    /// <summary>子の生存期間だけ共有する時刻領域と解析開始通知を開きます。</summary>
    internal PlaylistHtmlAnalysisCompletion(string name, bool create)
    {
        map = create ? MemoryMappedFile.CreateNew(name, MappingSize)
            : MemoryMappedFile.OpenExisting(name);
        try { view = map.CreateViewAccessor(0, MappingSize); }
        catch
        {
            map.Dispose();
            throw;
        }
        try
        {
            string eventName = name + ".Start";
            started = create ? new EventWaitHandle(false, EventResetMode.AutoReset, eventName)
                : EventWaitHandle.OpenExisting(eventName);
        }
        catch
        {
            try { view.Dispose(); }
            finally { map.Dispose(); }
            throw;
        }
    }

    /// <summary>子が本文を受け取り、解析を開始したことを知らせる通知です。</summary>
    internal WaitHandle Started => started;

    /// <summary>前の応答と受信の合流後、新しい要求の完了待ちに戻します。</summary>
    internal void Reset() => Exchange(CompletionIndex, Pending);

    /// <summary>開始時刻を共有領域に確定してから、解析専用のタイマーを開始できることを知らせます。</summary>
    internal void PublishStart(long timestamp)
    {
        Exchange(StartIndex, timestamp);
        started.Set();
    }

    /// <summary>開始通知に対応する子の単調時刻を読みます。</summary>
    internal long ReadStart() => CompareExchange(StartIndex, 0, 0);

    /// <summary>解析にかかった時間を、結果転送を開始する前に確定します。</summary>
    internal void Publish(TimeSpan elapsed) => CompareExchange(CompletionIndex, checked(elapsed.Ticks + 1), Pending);

    /// <summary>完了時刻を読み、解析中なら期限側が停止を確定します。</summary>
    internal TimeSpan? ClaimDeadline() => Decode(CompareExchange(CompletionIndex, Stopping, Pending));

    /// <summary>子が公開済みの解析時間を読みます。</summary>
    internal TimeSpan? Read() => Decode(CompareExchange(CompletionIndex, Pending, Pending));

    /// <summary>プロセス間で共有した通知と時刻領域を解放します。</summary>
    public void Dispose()
    {
        try { started.Dispose(); }
        finally
        {
            try { view.Dispose(); }
            finally { map.Dispose(); }
        }
    }

    private static TimeSpan? Decode(long value) => value > 0 ? TimeSpan.FromTicks(value - 1) : null;

    private unsafe long CompareExchange(int index, long value, long expected)
    {
        byte* address = null;
        SafeMemoryMappedViewHandle handle = view.SafeMemoryMappedViewHandle;
        handle.AcquirePointer(ref address);
        try { return Interlocked.CompareExchange(ref ((long*)address)[index], value, expected); }
        finally { handle.ReleasePointer(); }
    }

    private unsafe void Exchange(int index, long value)
    {
        byte* address = null;
        SafeMemoryMappedViewHandle handle = view.SafeMemoryMappedViewHandle;
        handle.AcquirePointer(ref address);
        try { Interlocked.Exchange(ref ((long*)address)[index], value); }
        finally { handle.ReleasePointer(); }
    }
}
