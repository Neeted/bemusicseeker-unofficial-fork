using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BeMusicSeeker.Models.Utils;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

/// <summary>健康度と譜面プロパティの物理ファイル照合を共有します。</summary>
internal static class ChartResourceExistence
{
    /// <summary>健康度と明示的な診断で、拡張子を除いた同じキーと種別別代替拡張子を使って存在を確認します。既存の判定不能はfalseとして扱います。</summary>
    internal static bool ExistsWithCompatibleExtensions(string chartDirectory, string file, IEnumerable<string> extensions)
        => QueryWithCompatibleExtensions(chartDirectory, file, extensions, confirmMissing: false) == true;

    /// <summary>種別別の互換拡張子を通常のファイル存在確認で照合します。原本整理では全候補で見つからなかった場合だけ欠損を追加確認し、確定できなければnullを返します。</summary>
    internal static bool? QueryWithCompatibleExtensions(string chartDirectory, string file, IEnumerable<string> extensions, bool confirmMissing)
    {
        if (string.IsNullOrWhiteSpace(chartDirectory) || string.IsNullOrWhiteSpace(file))
        {
            return confirmMissing ? null : false;
        }
        try
        {
            string fullPath = LongPathFileSystem.NormalizePathForStorage(Path.Combine(chartDirectory, file));
            string directory = Path.GetDirectoryName(fullPath) + Path.DirectorySeparatorChar;
            string basename = Path.GetFileName(fullPath);
            IEnumerable<string> candidates = (extensions ?? []).Where(ext => !string.IsNullOrWhiteSpace(ext)).Select(ext => directory + basename + ext);
            if (candidates.Any(LongPathFileSystem.FileExists)) { return true; }
            if (confirmMissing && !candidates.All(LongPathFileSystem.IsResourceFileDefinitelyMissing)) { return null; }
            return false;
        }
        catch (Exception failure) when (failure is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
        catch
        {
            return confirmMissing ? null : false;
        }
    }
}
