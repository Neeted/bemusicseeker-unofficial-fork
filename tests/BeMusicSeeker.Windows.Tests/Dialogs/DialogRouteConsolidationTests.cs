using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.Views.Dialogs;

namespace BeMusicSeeker.Tests;

[TestClass]
public sealed class DialogRouteConsolidationTests
{
    private static readonly Regex LegacyRoutePattern = new(
        @"DispatcherMessageBox\.Show"
            + @"|internal static class DispatcherMessageBox"
            + @"|internal static class UiDialogLegacyAdapter"
            + @"|UiDialogLegacyAdapter\.ShowMessageBox"
            + @"|System\.Windows\.MessageBox\.Show"
            + @"|(?<!Themed)MessageBox\.Show\("
            + @"|ThemedMessageBox\.Show(?:WithStatus)?\s*\("
            + @"|new ConfirmationMessage"
            + @"|InteractionMessageAction<FrameworkElement>"
            + @"|RaiseInteractionMessageOnUiThread"
            + @"|InteractionMessageTrigger"
            + @"|MessageKey="
            + @"|CommonOpenFileDialog"
            + @"|OpenFileDialog"
            + @"|OpenFolderDialog"
            + @"|SaveFileDialog"
            + @"|FolderBrowserDialog"
            + @"|\.ShowDialog\("
            + @"|ProgressDialog\.Execute"
            + @"|ProgressDialog\.Current",
        RegexOptions.Compiled);

    private static readonly Lazy<ILookup<Type?, (MethodBase Caller, MethodBase Callee)>> CompiledDialogCalls =
        new(() => EnumerateDialogCalls().ToLookup(call => call.Callee.DeclaringType));

    /// <summary>本番の直接dialog呼出しを含むファイル集合を許可境界と照合し、機能側から調停処理を迂回する表示を検出します。</summary>
    [TestMethod]
    public void DirectDialogRouteFiles_MatchDocumentedBoundaries()
    {
        string root = FindRepositoryRoot();
        string inventoryPath = Path.Combine(root, "devdocs", "spec", "ui", "dialogs.md");
        string inventory = File.ReadAllText(inventoryPath);
        IReadOnlyList<string> documentedFiles = ReadDocumentedDirectSourceFiles(inventory);
        IReadOnlyList<string> actualFiles = FindLegacyDialogRouteFiles(root);

        CollectionAssert.AreEquivalent(
            documentedFiles.ToList(),
            actualFiles.ToList(),
            "直接表示を行う実装は devdocs/spec/ui/dialogs.md の許可範囲と一致する必要があります。");
    }

    /// <summary>本番compiled呼出辺で標準MessageBoxを緊急表示に限り、その呼出元をAppに限って通常経路の迂回を検出します。</summary>
    [TestMethod]
    public void StandardMessageBox_IsLimitedToEmergencyDialog()
    {
        IReadOnlyList<(MethodBase Caller, MethodBase Callee)> nativeMessageBoxCalls =
            CompiledDialogCalls.Value[typeof(MessageBox)].ToList();
        IReadOnlyList<(MethodBase Caller, MethodBase Callee)> emergencyDialogCalls =
            CompiledDialogCalls.Value[typeof(EmergencyDialog)].ToList();

        Assert.AreEqual(
            1,
            nativeMessageBoxCalls.Count,
            "The compiled production call graph must contain exactly one System.Windows.MessageBox.Show call.\n"
                + FormatCalls(nativeMessageBoxCalls));
        foreach ((MethodBase Caller, MethodBase Callee) call in nativeMessageBoxCalls)
        {
            Assert.AreEqual(
                typeof(EmergencyDialog),
                GetTopLevelDeclaringType(call.Caller),
                $"System.Windows.MessageBox.Show must be called by top-level EmergencyDialog, but was {DescribeMethod(call.Caller)}.\n"
                    + FormatCalls(nativeMessageBoxCalls));
        }

        Assert.IsTrue(
            emergencyDialogCalls.Count > 0,
            "The compiled production call graph must contain an EmergencyDialog.Show call from App.\n"
                + FormatCalls(emergencyDialogCalls));
        foreach ((MethodBase Caller, MethodBase Callee) call in emergencyDialogCalls)
        {
            Assert.AreEqual(
                typeof(App),
                GetTopLevelDeclaringType(call.Caller),
                $"EmergencyDialog.Show must be called by top-level App, but was {DescribeMethod(call.Caller)}.\n"
                    + FormatCalls(emergencyDialogCalls));
        }
    }

    /// <summary>
    /// 条件：本番アセンブリのコンパイル済みの呼出し辺から、<c>UiDialogCoordinator</c> の ctor の呼出しを集め、呼出し元を最上位の型へ写します。
    /// 期待結果：呼出し元の型は App・ApplicationScenarioDialogs・UiDialogCoordinator 自身に限られ、App からの呼出しが1件以上あります。
    /// 検出する誤り：View などが窓口を固定で生成すると、注入した窓口（シナリオの宣言との照合、テストの未宣言要求 D）が黙って無効になります。
    /// 旧経路の不在を保証するため、生成元を許可リストに限ります。
    /// 許可の根拠：App は本番の窓口を一つだけ作ります。ApplicationScenarioDialogs はシナリオ制御で本番の窓口を内包します。
    /// UiDialogCoordinator は ctor の連鎖です。
    /// </summary>
    [TestMethod]
    public void UiDialogCoordinator_IsConstructedOnlyByAllowedProductionOwners()
    {
        IReadOnlyList<(MethodBase Caller, MethodBase Callee)> constructions =
            CompiledDialogCalls.Value[typeof(UiDialogCoordinator)].ToList();
        HashSet<Type> allowed =
        [
            typeof(App),
            typeof(BeMusicSeeker.Runtime.ApplicationScenarioDialogs),
            typeof(UiDialogCoordinator),
        ];

        foreach ((MethodBase Caller, MethodBase Callee) call in constructions)
        {
            Assert.IsTrue(
                GetTopLevelDeclaringType(call.Caller) is { } caller && allowed.Contains(caller),
                $"UiDialogCoordinator must not be constructed by {DescribeMethod(call.Caller)}.\n"
                    + FormatCalls(constructions));
        }

        Assert.IsTrue(
            constructions.Any(call => GetTopLevelDeclaringType(call.Caller) == typeof(App)),
            "The production App must construct the one shared UiDialogCoordinator.\n"
                + FormatCalls(constructions));
    }

    private static IEnumerable<(MethodBase Caller, MethodBase Callee)> EnumerateDialogCalls()
    {
        foreach (Type type in typeof(App).Assembly.GetTypes())
        {
            foreach (MethodBase caller in EnumerateDeclaredMembers(type))
            {
                foreach (MethodBase callee in StartupLibraryConstructionTestSupport.EnumerateCalledMethods(caller))
                {
                    if ((callee.DeclaringType == typeof(MessageBox) && callee.Name == nameof(MessageBox.Show))
                        || (callee.DeclaringType == typeof(EmergencyDialog) && callee.Name == nameof(EmergencyDialog.Show))
                        || (callee.DeclaringType == typeof(UiDialogCoordinator) && callee is ConstructorInfo))
                    {
                        yield return (caller, callee);
                    }
                }
            }
        }
    }

    private static IEnumerable<MethodBase> EnumerateDeclaredMembers(Type type)
    {
        const BindingFlags flags = BindingFlags.Public
            | BindingFlags.NonPublic
            | BindingFlags.Instance
            | BindingFlags.Static
            | BindingFlags.DeclaredOnly;
        HashSet<MethodBase> yielded = [];

        foreach (MethodBase method in type.GetMethods(flags).Cast<MethodBase>())
        {
            if (yielded.Add(method))
            {
                yield return method;
            }
        }

        foreach (ConstructorInfo constructor in type.GetConstructors(flags))
        {
            if (yielded.Add(constructor))
            {
                yield return constructor;
            }
        }

        if (type.TypeInitializer is ConstructorInfo typeInitializer && yielded.Add(typeInitializer))
        {
            yield return typeInitializer;
        }
    }

    private static Type? GetTopLevelDeclaringType(MethodBase method)
    {
        Type? declaringType = method.DeclaringType;
        while (declaringType?.DeclaringType != null)
        {
            declaringType = declaringType.DeclaringType;
        }

        return declaringType;
    }

    private static string FormatCalls(IEnumerable<(MethodBase Caller, MethodBase Callee)> calls)
    {
        string[] descriptions = calls
            .Select(call => $"{DescribeMethod(call.Caller)} -> {DescribeMethod(call.Callee)}")
            .Order(StringComparer.Ordinal)
            .ToArray();
        return descriptions.Length == 0
            ? "(no matching compiled call edges)"
            : string.Join(Environment.NewLine, descriptions);
    }

    private static string DescribeMethod(MethodBase method)
        => $"{method.DeclaringType?.FullName ?? "<global>"}.{method.Name}";

    private static IReadOnlyList<string> ReadDocumentedDirectSourceFiles(string inventory)
    {
        // 識別子の間にある許可表のファイル欄だけを読み、章題・説明・コード装飾は照合しない。
        string section = ExtractBetween(inventory, "<!-- direct-dialog-source-files -->", "<!-- /direct-dialog-source-files -->");
        return Regex.Matches(section, @"(?m)^[ \t]*\|?[ \t]*(?<ticks>`*)[ \t]*(?<path>BeMusicSeeker/[^`\r\n|]+\.(?:cs|xaml))[ \t]*\k<ticks>[ \t]*\|")
            .Select(match => NormalizeRelativePath(match.Groups["path"].Value))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    private static IReadOnlyList<string> FindLegacyDialogRouteFiles(string root)
    {
        string sourceRoot = Path.Combine(root, "BeMusicSeeker");
        return Directory.GetFiles(sourceRoot, "*.*", SearchOption.AllDirectories)
            .Where(path => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase))
            .Where(path => LegacyRoutePattern.IsMatch(File.ReadAllText(path)))
            .Select(path => NormalizeRelativePath(GetRelativePath(root, path)))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToList();
    }

    private static string FindRepositoryRoot()
    {
        string? directory = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(directory))
        {
            string currentDirectory = directory!;
            if (File.Exists(Path.Combine(currentDirectory, "BeMusicSeeker.sln")))
            {
                return currentDirectory;
            }

            directory = Directory.GetParent(currentDirectory)?.FullName;
        }

        throw new DirectoryNotFoundException("Could not find repository root from " + AppContext.BaseDirectory);
    }

    private static string NormalizeRelativePath(string path)
    {
        return path.Replace('\\', '/');
    }

    private static string GetRelativePath(string root, string path)
    {
        string rootWithSeparator = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return Uri.UnescapeDataString(new Uri(rootWithSeparator).MakeRelativeUri(new Uri(path)).ToString()).Replace('/', Path.DirectorySeparatorChar);
    }

    private static string ExtractBetween(string text, string start, string end)
    {
        int startIndex = text.IndexOf(start, StringComparison.Ordinal);
        Assert.IsTrue(startIndex >= 0, "Start marker was not found: " + start);
        startIndex += start.Length;
        int endIndex = text.IndexOf(end, startIndex, StringComparison.Ordinal);
        Assert.IsTrue(endIndex >= 0, "End marker was not found: " + end);
        return text.Substring(startIndex, endIndex - startIndex);
    }
}
