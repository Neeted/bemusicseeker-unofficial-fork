using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace BeMusicSeeker.TestSupport.Files;

/// <summary>専有媒体の空ディレクトリだけで、Windowsによる大小文字の区別を有効にします。</summary>
internal static class CaseSensitiveDirectoryFixture
{
    /// <summary>作成した空ディレクトリにだけ、子の大小文字を区別する規則を設定します。</summary>
    [SupportedOSPlatform("windows")]
    internal static void Enable(string directory)
    {
        const int fileCaseSensitiveInfo = 23;
        const uint caseSensitiveDirectory = 1;
        const uint updateDirectoryAttributes = 0x100 | 0x02 | 0x04 | 0x40;
        const uint openExisting = 3;
        const uint backupSemantics = 0x02000000;
        DirectoryInfo folder = Directory.CreateDirectory(directory);
        // 実行領域から継承する変更権限に含まれない子削除権を、この空のテストディレクトリにだけ付与します。
        using var identity = WindowsIdentity.GetCurrent();
        SecurityIdentifier user = identity.User ?? throw new InvalidOperationException("テストの実行ユーザーを取得できません。");
        DirectorySecurity security = folder.GetAccessControl(AccessControlSections.Access);
        security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.DeleteSubdirectoriesAndFiles, AccessControlType.Allow));
        folder.SetAccessControl(security);

        using SafeFileHandle handle = CreateFileW(directory, updateDirectoryAttributes, 7, IntPtr.Zero, openExisting, backupSemantics, IntPtr.Zero);
        if (handle.IsInvalid || !SetFileInformationByHandle(handle, fileCaseSensitiveInfo, caseSensitiveDirectory, sizeof(uint)))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string path, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int informationClass, in uint flags, uint size);
}
