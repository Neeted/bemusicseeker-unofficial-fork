#nullable enable

using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using BeMusicSeeker.Models;
using Microsoft.Win32.SafeHandles;

namespace Ribbit.Media.Video;

/// <summary>映像の一枚を、上端から隙間なく並ぶ BGRA32 の画素として保持します。</summary>
/// <param name="Width">横方向の画素数。</param>
/// <param name="Height">縦方向の画素数。</param>
/// <param name="Stride">一行のバイト数。</param>
/// <param name="Pixels">復号器の次回読取りや破棄後も有効な画素。</param>
internal sealed record VideoFrame(int Width, int Height, int Stride, ReadOnlyMemory<byte> Pixels);

/// <summary>配布する FFmpeg で一つの素材の映像を復号します。</summary>
/// <remarks>バックグラウンド側の所有者が読取りと破棄を直列に行います。取消は別スレッドから要求できます。</remarks>
internal sealed class FfmpegVideoDecoder : IDisposable
{
    private static NativeApi? nativeApi;
    private static object? nativeApiGate;

    private readonly NativeApi api;
    private nint decoder;
    private long cachedSerial;
    private VideoFrame? cachedFrame;

    private FfmpegVideoDecoder(NativeApi api, nint decoder)
    {
        this.api = api;
        this.decoder = decoder;
    }

    /// <summary>映像のあるローカルファイルを開き、復号器の所有権を呼出元へ渡します。</summary>
    /// <exception cref="InvalidDataException">素材に復号可能な映像がない場合。</exception>
    /// <exception cref="OperationCanceledException">素材を開く要求が取り消された場合。</exception>
    internal static FfmpegVideoDecoder Open(string filePath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string path = Path.GetFullPath(filePath);
        // FFmpeg は UTF-8 パスを開けない場合、同じバイト列を ANSI として再試行します。
        // 指定されたファイルを先に確認し、FFmpeg が開くまで同じファイル名を保持します。
        using SafeFileHandle input = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        NativeApi api = LazyInitializer.EnsureInitialized(ref nativeApi, ref nativeApiGate, NativeApi.Load);
        cancellationToken.ThrowIfCancellationRequested();

        nint handle = 0;
        try
        {
            int status = api.Open(path, CreateCancelCallback(cancellationToken), 0, out handle);
            CheckStatus(status, cancellationToken, path);
            return new FfmpegVideoDecoder(api, handle);
        }
        catch
        {
            if (handle != 0)
            {
                api.Close(handle);
            }
            throw;
        }
    }

    /// <summary>
    /// 最初の表示フレームを時刻ゼロとし、指定した非負の素材時刻以前に表示された最後のフレームを返します。
    /// 映像の終端以降では最後の絵を返し、同じフレームが続く間は画素を再利用します。
    /// </summary>
    /// <remarks>読取りに失敗した場合や取り消された場合は復号器を破棄します。</remarks>
    internal VideoFrame ReadFrame(TimeSpan mediaTime, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(mediaTime, TimeSpan.Zero);
        ObjectDisposedException.ThrowIf(decoder == 0, this);

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            int status = api.Read(decoder, mediaTime.Ticks, CreateCancelCallback(cancellationToken), 0, out NativeFrame nativeFrame);
            CheckStatus(status, cancellationToken);
            if (cachedFrame is { } frame && cachedSerial == nativeFrame.Serial)
            {
                return frame;
            }

            frame = CopyFrame(nativeFrame);
            cancellationToken.ThrowIfCancellationRequested();
            cachedSerial = nativeFrame.Serial;
            cachedFrame = frame;
            return frame;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>素材と復号器を閉じます。返却済みフレームの画素は引き続き利用できます。</summary>
    public void Dispose()
    {
        if (decoder != 0)
        {
            api.Close(decoder);
            decoder = 0;
            cachedFrame = null;
        }
    }

    private static CancelCallback? CreateCancelCallback(CancellationToken cancellationToken)
    {
        // ブリッジは呼出しが戻った後にコールバックを保持しないため、マーシャラーの寿命管理に任せます。
        if (cancellationToken.CanBeCanceled)
        {
            return _ => cancellationToken.IsCancellationRequested ? 1 : 0;
        }
        return null;
    }

    private static VideoFrame CopyFrame(NativeFrame frame)
    {
        const int bytesPerPixel = 4;
        long rowBytes = (long)frame.Width * bytesPerPixel;
        if (frame.Pixels == 0 || rowBytes <= 0 || rowBytes > frame.Stride || frame.Height <= 0
            || rowBytes * frame.Height > Array.MaxLength)
        {
            throw new InvalidDataException("The video decoder returned an invalid frame buffer.");
        }

        int stride = (int)rowBytes;
        byte[] pixels = GC.AllocateUninitializedArray<byte>(stride * frame.Height);
        if (frame.Stride == stride)
        {
            Marshal.Copy(frame.Pixels, pixels, 0, pixels.Length);
        }
        else
        {
            nint source = frame.Pixels;
            for (int offset = 0; offset < pixels.Length; offset += stride, source += frame.Stride)
            {
                Marshal.Copy(source, pixels, offset, stride);
            }
        }
        return new VideoFrame(frame.Width, frame.Height, stride, pixels);
    }

    private static void CheckStatus(int status, CancellationToken cancellationToken, string? path = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (status == 0)
        {
            return;
        }

        string message = $"FFmpeg video decoding failed ({status}).";
        throw status switch
        {
            -2 => new FileNotFoundException(message, path), // ENOENT
            -5 => new IOException(message), // EIO
            -12 => new OutOfMemoryException(message), // ENOMEM
            -13 => new UnauthorizedAccessException(message), // EACCES
            _ => new InvalidDataException(message)
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct NativeFrame
    {
        internal readonly nint Pixels;
        internal readonly int Width;
        internal readonly int Height;
        internal readonly int Stride;
        internal readonly long Serial;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int CancelCallback(nint state);

    private sealed class NativeApi
    {
        private const uint LoadLibrarySearchDllLoadDir = 0x00000100;
        private const uint LoadLibrarySearchSystem32 = 0x00000800;
        private static readonly string[] PrivateDependencies =
            ["avcodec-63.dll", "avformat-63.dll", "avutil-61.dll", "swscale-10.dll"];

        private readonly NativeModule module;

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate int OpenDelegate([MarshalAs(UnmanagedType.LPUTF8Str)] string path,
            CancelCallback? cancel, nint state, out nint decoder);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate int ReadDelegate(nint decoder, long mediaTicks,
            CancelCallback? cancel, nint state, out NativeFrame frame);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate void CloseDelegate(nint decoder);

        private NativeApi(NativeModule module)
        {
            // 関数ポインターを保持する API と同じ寿命でモジュールを所有します。
            this.module = module;
            Open = Bind<OpenDelegate>("bms_video_open");
            Read = Bind<ReadDelegate>("bms_video_read");
            Close = Bind<CloseDelegate>("bms_video_close");
        }

        internal OpenDelegate Open { get; }
        internal ReadDelegate Read { get; }
        internal CloseDelegate Close { get; }

        internal static NativeApi Load()
        {
            string directory = Path.Combine(ApplicationPathPolicy.Current.AssetsDirectory, "libs", "x64");
            // System32 は OS の依存 DLL 用です。配布する FFmpeg が欠けている場合はロードを始めません。
            foreach (string dependency in PrivateDependencies)
            {
                string dependencyPath = Path.Combine(directory, dependency);
                if (!File.Exists(dependencyPath))
                {
                    throw new DllNotFoundException($"Cannot find the bundled video dependency: '{dependencyPath}'.");
                }
            }

            string path = Path.Combine(directory, "bms_video.dll");
            NativeModule module = LoadLibraryExW(path, 0, LoadLibrarySearchDllLoadDir | LoadLibrarySearchSystem32);
            try
            {
                if (module.IsInvalid)
                {
                    throw new DllNotFoundException($"Cannot load the bundled video decoder: '{path}'.",
                        new Win32Exception(Marshal.GetLastPInvokeError()));
                }
                return new NativeApi(module);
            }
            catch
            {
                module.Dispose();
                throw;
            }
        }

        private TDelegate Bind<TDelegate>(string exportName) where TDelegate : Delegate
            => Marshal.GetDelegateForFunctionPointer<TDelegate>(
                NativeLibrary.GetExport(module.DangerousGetHandle(), exportName));

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern NativeModule LoadLibraryExW(string fileName, nint file, uint flags);

        private sealed class NativeModule : SafeHandleZeroOrMinusOneIsInvalid
        {
            private NativeModule() : base(ownsHandle: true)
            {
            }

            protected override bool ReleaseHandle()
            {
                NativeLibrary.Free(handle);
                return true;
            }
        }
    }
}
