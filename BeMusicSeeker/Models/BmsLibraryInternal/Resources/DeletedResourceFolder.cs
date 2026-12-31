using System;
using System.Collections.Generic;
using BeMusicSeeker.Models.Utils;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

/// <summary>フォルダごと削除したフォルダと、上位の資源索引から外すために削除の直前に読んだ資源のパスです。</summary>
/// <param name="Path">削除したフォルダです。</param>
/// <param name="ResourceFilePaths">配下にあった資源です。上位に Entry がなく、読む必要がなければ空です。</param>
/// <param name="EnumerationFailureReason">列挙が失敗または不完全だった理由です。</param>
/// <param name="EnumerationException">列挙が投げた例外です。</param>
internal sealed record DeletedResourceFolder(
    string Path,
    IReadOnlyCollection<string> ResourceFilePaths,
    string EnumerationFailureReason = null,
    Exception EnumerationException = null)
{
    /// <summary>
    /// 上位に Entry がある場合だけ、これから削除するフォルダの資源を読みます。
    /// 読取りの失敗は削除を止めず、確定後の反映で必須反映失敗にするため、値として返します。
    /// </summary>
    internal static DeletedResourceFolder CaptureBeforeDelete(
        string folderPath,
        DirectoryResourceLookupCache currentIndex,
        IRootFileEnumerator rootFileEnumerator)
    {
        try
        {
            if (!HasAncestorEntry(folderPath, currentIndex))
            {
                return new DeletedResourceFolder(folderPath, []);
            }
            return ChartDirectoryScanBuilder.TryEnumerateChartsAndResources(
                [folderPath], out RootFileEnumerationResult enumeration, out string failureReason, rootFileEnumerator)
                ? new DeletedResourceFolder(folderPath, ChartDirectoryScanBuilder.GetResourcePaths(enumeration))
                : new DeletedResourceFolder(folderPath, [], EnumerationFailureReason: failureReason);
        }
        catch (Exception exception)
        {
            return new DeletedResourceFolder(folderPath, [], EnumerationException: exception);
        }
    }

    private static bool HasAncestorEntry(string folderPath, DirectoryResourceLookupCache currentIndex)
    {
        for (string ancestor = System.IO.Path.GetDirectoryName(Lr2FolderPath.NormalizeDirectoryPath(folderPath));
            !string.IsNullOrEmpty(ancestor);
            ancestor = System.IO.Path.GetDirectoryName(ancestor))
        {
            if (currentIndex.GetEntryOrNull(ancestor) != null) { return true; }
        }
        return false;
    }
}
