using BeMusicSeeker.Models.Utils;

namespace BeMusicSeeker.TestSupport.Components;

/// <summary>列挙へ注入する失敗の種類です。</summary>
internal enum EnumerationFault
{
    None,
    /// <summary>Success=false、例外なし。</summary>
    Unsuccessful,
    /// <summary>Success=true でも IsComplete=false。</summary>
    Incomplete,
    /// <summary>列挙窓口が例外を投げます。</summary>
    Throw
}

/// <summary>実ファイルを列挙し、要求されたrootと件数を記録します。指定したrootを含む要求だけを失敗させます。</summary>
internal sealed class RecordingRootFileEnumerator(string? faultRoot = null, EnumerationFault fault = EnumerationFault.None) : IRootFileEnumerator
{
    /// <summary>呼出しごとに要求されたroot。</summary>
    internal List<string[]> Requests { get; } = [];

    /// <summary>成功した列挙が返したファイル数の合計。</summary>
    internal int TotalFiles { get; private set; }

    /// <summary>失敗を注入した回数。</summary>
    internal int Faults { get; private set; }

    /// <summary><see cref="EnumerationFault.Throw"/> で投げる例外。</summary>
    internal IOException Failure { get; } = new("injected enumeration failure");

    public RootFileEnumerationResult EnumerateFiles(IEnumerable<string> rootDirectories, IEnumerable<RootFileEnumerationGroup> groups, bool verboseLog = false)
    {
        string[] roots = [.. rootDirectories];
        Requests.Add(roots);
        if (fault != EnumerationFault.None && roots.Contains(faultRoot, StringComparer.OrdinalIgnoreCase))
        {
            Faults++;
            if (fault == EnumerationFault.Throw) { throw Failure; }
            bool incomplete = fault == EnumerationFault.Incomplete;
            return new RootFileEnumerationResult
            {
                Success = incomplete,
                IsComplete = !incomplete,
                ErrorReason = incomplete ? string.Empty : "injected-failure",
                IncompleteReason = incomplete ? "injected-incomplete" : string.Empty
            };
        }
        RootFileEnumerationResult result = new FastRootFileEnumerator().EnumerateFiles(roots, groups, verboseLog);
        TotalFiles += result.TotalFileCount;
        return result;
    }
}
