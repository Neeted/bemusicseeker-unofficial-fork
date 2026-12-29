using System;
using System.Buffers;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace BeMusicSeeker.Models.Utils;

/// <summary>
/// 接続済みの名前付きパイプを、一つのスレッドから取消可能に読み書きします。
/// </summary>
/// <remarks>
/// <see cref="System.IO.Pipes.NamedPipeClientStream"/> の非同期の受信は、完了のたびにスレッドプールを経由し、次の仕事を待つスレッドがCPUを空回りさせます。
/// 検索は専用のスレッドで約3万回の受信を続け、複数が並ぶため、受信ごとにOSのイベントだけで待ちます。
/// <see cref="ReadAsync(Memory{byte}, CancellationToken)"/> と <see cref="WriteAsync(ReadOnlyMemory{byte}, CancellationToken)"/> は、呼出し元のスレッドで完了してから戻ります。
/// </remarks>
/// <param name="handle">重複入出力を指定して開いたパイプ。このストリームが破棄します。</param>
internal sealed unsafe class EverythingPipeStream(SafePipeHandle handle) : Stream
{
    private const int ErrorBrokenPipe = 109;

    private const int ErrorPipeNotConnected = 233;

    private const int ErrorOperationAborted = 995;

    private const int ErrorIoPending = 997;

    private readonly ManualResetEvent completed = new(false);

    private readonly WaitHandle[] waitHandles = new WaitHandle[2];

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => true;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    /// <summary>相手が閉じた場合は0を返します。</summary>
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        using MemoryHandle pinned = buffer.Pin();
        return new ValueTask<int>(Transfer((byte*)pinned.Pointer, buffer.Length, isWrite: false, cancellationToken));
    }

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        using MemoryHandle pinned = buffer.Pin();
        for (int written = 0; written < buffer.Length;)
        {
            written += Transfer((byte*)pinned.Pointer + written, buffer.Length - written, isWrite: true, cancellationToken);
        }
        return ValueTask.CompletedTask;
    }

    public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).GetAwaiter().GetResult();

    public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer.AsMemory(offset, count)).GetAwaiter().GetResult();

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            handle.Dispose();
            completed.Dispose();
        }
        base.Dispose(disposing);
    }

    private int Transfer(byte* buffer, int length, bool isWrite, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        completed.Reset();
        // 取消用のハンドルの作成は失敗し得る。OSが領域を使い始める前に済ませる。
        waitHandles[0] = completed;
        waitHandles[1] = cancellationToken.WaitHandle;
        var overlapped = new NativeOverlapped { EventHandle = completed.SafeWaitHandle.DangerousGetHandle() };
        bool started = isWrite
            ? WriteFile(handle, buffer, length, IntPtr.Zero, &overlapped)
            : ReadFile(handle, buffer, length, IntPtr.Zero, &overlapped);
        if (!started)
        {
            int startError = Marshal.GetLastPInvokeError();
            if (startError != ErrorIoPending)
            {
                return GetFailedTransferResult(startError, isWrite, cancellationToken);
            }
            if (WaitHandle.WaitAny(waitHandles) == 1)
            {
                CancelIoEx(handle, &overlapped);
            }
        }
        // 取消後も、OSが領域とoverlappedを使い終えるまで戻らない。取消より先に完了した受信は、その結果を返す。
        return GetOverlappedResult(handle, &overlapped, out int transferred, wait: true)
            ? transferred
            : GetFailedTransferResult(Marshal.GetLastPInvokeError(), isWrite, cancellationToken);
    }

    private static int GetFailedTransferResult(int error, bool isWrite, CancellationToken cancellationToken)
    {
        if (error == ErrorOperationAborted)
        {
            cancellationToken.ThrowIfCancellationRequested();
        }
        return !isWrite && error is (ErrorBrokenPipe or ErrorPipeNotConnected)
            ? 0
            : throw new IOException("everything_pipe_io_failed:" + error, new Win32Exception(error));
    }

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadFile(SafePipeHandle file, byte* buffer, int length, IntPtr bytesRead, NativeOverlapped* overlapped);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WriteFile(SafePipeHandle file, byte* buffer, int length, IntPtr bytesWritten, NativeOverlapped* overlapped);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetOverlappedResult(SafePipeHandle file, NativeOverlapped* overlapped, out int transferred, [MarshalAs(UnmanagedType.Bool)] bool wait);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CancelIoEx(SafePipeHandle file, NativeOverlapped* overlapped);
}
