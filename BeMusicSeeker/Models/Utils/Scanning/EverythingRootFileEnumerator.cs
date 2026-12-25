using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace BeMusicSeeker.Models.Utils;

/// <summary>要求されたグループごとに、登録ルート配下のファイルまたはフォルダをEverythingの索引から列挙します。</summary>
internal sealed class EverythingRootFileEnumerator : IRootFileEnumerator
{
    /// <summary>Everythingの索引を使った結果の経路名。</summary>
    internal const string EverythingBackendName = "everything";

    private readonly EverythingClient everythingClient;

    internal EverythingRootFileEnumerator(EverythingClient everythingClient)
    {
        this.everythingClient = everythingClient ?? throw new ArgumentNullException(nameof(everythingClient));
    }

    public RootFileEnumerationResult EnumerateFiles(IEnumerable<string> rootDirectories, IEnumerable<RootFileEnumerationGroup> groups, bool verboseLog = false)
        => EnumerateFiles(everythingClient.CreateSession(), rootDirectories, groups);

    /// <summary>走査の途中の追加照会のため、呼出元と同じ接続先で列挙します。</summary>
    /// <remarks>一つのグループでも失敗したら、どのグループの結果も公開しません。</remarks>
    internal static RootFileEnumerationResult EnumerateFiles(
        EverythingSession session,
        IEnumerable<string> rootDirectories,
        IEnumerable<RootFileEnumerationGroup> groups)
    {
        var result = new RootFileEnumerationResult
        {
            BackendName = EverythingBackendName
        };
        string[] roots = [.. RootFileEnumerationService.NormalizeExecutionRoots(rootDirectories, result)];
        List<RootFileEnumerationGroup> groupList = [.. (groups ?? []).Where(group => group != null && !string.IsNullOrWhiteSpace(group.Name))];
        RootFileEnumerationService.LogSearchConditions(result.BackendName, roots, groupList);
        foreach (RootFileEnumerationGroup group in groupList)
        {
            result.InitializeGroup(group.Name);
        }
        if (roots.Length == 0 || groupList.Count == 0)
        {
            result.Success = result.IsComplete;
            return result;
        }

        var stopwatch = Stopwatch.StartNew();
        try
        {
            var entriesByGroup = new Dictionary<string, RootFileEnumerationEntry>[groupList.Count];
            var queries = new EverythingQuery[groupList.Count];
            for (int i = 0; i < queries.Length; i++)
            {
                var entries = new Dictionary<string, RootFileEnumerationEntry>(StringComparer.Ordinal);
                entriesByGroup[i] = entries;
                queries[i] = CreateQuery(roots, groupList[i], entries);
            }
            session.Execute(queries);

            int totalFileCount = CountDistinctPaths(groupList, entriesByGroup);
            if (totalFileCount == 0 && !AreRootsVisible(session, roots))
            {
                // 索引に登録されていないルートの0件を採用すると、配下の譜面を削除済みと判断してしまう。
                result.MarkFailed("everything_roots_not_indexed");
                return result;
            }
            for (int i = 0; i < queries.Length; i++)
            {
                string groupName = groupList[i].Name;
                result.PathsByGroup[groupName] = new HashSet<string>(entriesByGroup[i].Keys, StringComparer.Ordinal);
                result.EntriesByGroup[groupName] = entriesByGroup[i];
                result.QueryMsByGroup[groupName] = queries[i].ElapsedMs;
                result.QueryHitCountByGroup[groupName] = queries[i].HitCount;
            }
            result.TotalFileCount = totalFileCount;
            result.Success = result.IsComplete;
            return result;
        }
        catch (EverythingQueryException ex)
        {
            result.MarkFailed(ex.Reason);
            return result;
        }
        finally
        {
            result.EnumerationMs = stopwatch.ElapsedMilliseconds;
        }
    }

    private static EverythingQuery CreateQuery(string[] roots, RootFileEnumerationGroup group, Dictionary<string, RootFileEnumerationEntry> entries)
    {
        string searchText = group.IncludeDirectories
            ? EverythingQueryBuilder.BuildDirectoriesQuery(roots, group.ExcludedDirectories)
            : group.IncludeAllFiles
                ? EverythingQueryBuilder.BuildAllFilesQuery(roots, group.ExcludedDirectories)
                : EverythingQueryBuilder.BuildFilesQuery(roots, group.Extensions, group.ExcludedDirectories);
        bool folders = group.IncludeDirectories;
        return new EverythingQuery(searchText, folders, includeLastWriteTime: true, row =>
        {
            string path = EverythingText.DecodeToString(row.Path);
            if (folders && path.Length == 2 && path[1] == ':')
            {
                // ドライブ自体の項目は区切りなしで返ることがある。C: は現在のディレクトリを表すため C:\ に揃える。
                path += "\\";
            }
            entries[path] = new RootFileEnumerationEntry(path, row.LastWriteTimeUtc);
        });
    }

    /// <summary>全ファイルのグループがあればその件数、なければグループ間の重複を除いた件数を返します。</summary>
    private static int CountDistinctPaths(List<RootFileEnumerationGroup> groups, Dictionary<string, RootFileEnumerationEntry>[] entriesByGroup)
    {
        int allFiles = groups.FindIndex(group => string.Equals(group.Name, RootFileEnumerationService.AllFilesGroupName, StringComparison.OrdinalIgnoreCase));
        if (allFiles >= 0)
        {
            return entriesByGroup[allFiles].Count;
        }
        if (entriesByGroup.Length == 1)
        {
            return entriesByGroup[0].Count;
        }
        var distinct = new HashSet<string>(StringComparer.Ordinal);
        foreach (Dictionary<string, RootFileEnumerationEntry> entries in entriesByGroup)
        {
            distinct.UnionWith(entries.Keys);
        }
        return distinct.Count;
    }

    /// <summary>全ルートをまとめて一度だけ照会し、どれかのルート自身か配下のフォルダが索引にあるかを返します。</summary>
    /// <remarks>パスの値は使いませんが、不正な応答を「ルートがある」の根拠にしないように、通常の列挙と同じ範囲で受理します。</remarks>
    private static bool AreRootsVisible(EverythingSession session, string[] roots)
    {
        var probe = new EverythingQuery(EverythingQueryBuilder.BuildDirectoriesQuery(roots), folders: true, includeLastWriteTime: false, static row => EverythingText.Validate(row.Path));
        session.Execute(probe);
        return probe.HitCount > 0uL;
    }
}
