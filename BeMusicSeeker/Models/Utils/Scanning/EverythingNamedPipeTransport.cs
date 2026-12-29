using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace BeMusicSeeker.Models.Utils;

/// <summary>
/// Windowsの名前付きパイプを開きます。
/// </summary>
/// <remarks>
/// <see cref="System.IO.Pipes.NamedPipeClientStream.Connect(int)"/> は不在と使用中を区別せずに待つため、不在のときだけ次の候補へ進む規則を守れません。
/// 以後の送受信は <see cref="EverythingPipeStream"/> が担当します。
/// </remarks>
internal sealed class EverythingNamedPipeTransport : IEverythingPipeTransport
{
    private const int ErrorFileNotFound = 2;

    private const int ErrorSemTimeout = 121;

    private const int ErrorPipeBusy = 231;

    private const uint GenericReadWrite = 0xC0000000u;

    private const uint OpenExisting = 3u;

    private const uint FileFlagOverlapped = 0x40000000u;

    /// <summary>空きを待つOSの関数は取り消せないため、一回の待機をこの長さに区切ります。</summary>
    private const int WaitSliceMs = 100;

    /// <inheritdoc/>
    public EverythingPipeOpenStatus TryOpen(string pipeName, out Stream stream)
    {
        stream = null;
        SafePipeHandle handle = CreateFileW(GetPath(pipeName), GenericReadWrite, 0u, IntPtr.Zero, OpenExisting, FileFlagOverlapped, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            int error = Marshal.GetLastPInvokeError();
            handle.Dispose();
            return error switch
            {
                ErrorFileNotFound => EverythingPipeOpenStatus.NotFound,
                ErrorPipeBusy => EverythingPipeOpenStatus.Busy,
                _ => throw new EverythingQueryException("everything_pipe_open_failed:" + error, new Win32Exception(error))
            };
        }
        stream = new EverythingPipeStream(handle);
        return EverythingPipeOpenStatus.Opened;
    }

    /// <inheritdoc/>
    public void WaitForAvailability(string pipeName, TimeSpan timeout, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // 0は「サーバーの既定時間」を表すため、1ミリ秒を下限にする。
        uint slice = (uint)Math.Clamp((int)Math.Min(timeout.TotalMilliseconds, WaitSliceMs), 1, WaitSliceMs);
        if (!WaitNamedPipeW(GetPath(pipeName), slice))
        {
            // 時間切れと不在は、次に開く処理が改めて判定する。
            int error = Marshal.GetLastPInvokeError();
            if (error is not (ErrorSemTimeout or ErrorFileNotFound))
            {
                throw new EverythingQueryException("everything_pipe_wait_failed:" + error, new Win32Exception(error));
            }
        }
    }

    /// <inheritdoc/>
    public void Delay(TimeSpan delay, CancellationToken cancellationToken)
    {
        if (cancellationToken.WaitHandle.WaitOne(delay))
        {
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    private static string GetPath(string pipeName) => @"\\.\PIPE\" + pipeName;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafePipeHandle CreateFileW(
        string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WaitNamedPipeW(string namedPipeName, uint timeoutMs);
}
