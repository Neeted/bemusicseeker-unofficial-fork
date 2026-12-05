using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.Localization;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using Livet;

namespace BeMusicSeeker.ManualImages;

/// <summary>独立した言語・プロファイルで実画面の見本を撮影する開発用プロセスです。</summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length is not (2 or 3) || args[0] is not ("ja-JP" or "en-US"))
        {
            Console.Error.WriteLine("ManualImages <ja-JP|en-US> <新しい画像出力フォルダ> [settings|library|playlist|maintenance]");
            return 2;
        }
        int exitCode = 0;
        TestWorkspace? profile = null;
        Run("撮影", () =>
        {
            string parent = Environment.GetEnvironmentVariable(TestRunDirectory.EnvironmentVariable) ?? Path.GetTempPath();
            profile = TestWorkspace.Create(parent);
            CaptureLanguage(CultureInfo.GetCultureInfo(args[0]), Path.GetFullPath(args[1]), args.ElementAtOrDefault(2), profile);
        });
        Run("画面の終了", TestUiDispatcherHost.ShutdownApplication);
        Run("設定の回収", TestSettingsFactory.CleanupIsolatedSettingsDirectories);
        Run("画面の未処理例外", () =>
        {
            if (HostUnhandledExceptionLog.TakeResidueAtModuleEnd() is { } failure) { throw failure; }
        });
        if (profile is not null)
        {
            Run($"撮影プロファイルの削除 {profile.RootDirectory}", profile.Dispose);
        }
        return exitCode;

        void Run(string operation, Action action)
        {
            try { action(); }
            catch (Exception exception) when (ReportFailure(operation, exception))
            {
                exitCode = 1;
            }
        }

        // 撮影ケースの using が巻き戻し中に別の例外を投げても、先に元の原因を記録する。
        bool ReportFailure(string operation, Exception exception)
        {
            Console.Error.WriteLine($"{args[0]} [{operation}]: {exception}");
            foreach (System.Collections.DictionaryEntry diagnostic in exception.Data)
            {
                Console.Error.WriteLine($"{diagnostic.Key}: {diagnostic.Value}");
            }
            return true;
        }
    }

    private static void CaptureLanguage(CultureInfo culture, string output, string? group, TestWorkspace profile)
    {
        var groups = new Dictionary<string, Action<ManualCapture>>(StringComparer.Ordinal)
        {
            ["settings"] = SettingsScenes.Run,
            ["library"] = LibraryScenes.Run,
            ["playlist"] = PlaylistScenes.Run,
            ["maintenance"] = MaintenanceScenes.Run
        };
        if (group is not null && !groups.ContainsKey(group))
        {
            throw new ArgumentException($"撮影グループ {group} は存在しません。");
        }
        if (Directory.Exists(output) || File.Exists(output))
        {
            throw new IOException($"今回の撮影には新しい出力先が必要です: {output}");
        }
        Directory.CreateDirectory(output);
        Environment.SetEnvironmentVariable(TestRunDirectory.EnvironmentVariable, profile.RootDirectory);
        string assets = AppContext.BaseDirectory;
        ApplicationPathPolicy.Configure(ApplicationPathSnapshot.FromLayout(Environment.ProcessPath
            ?? throw new InvalidOperationException("実行ファイルを特定できません。"), assets, profile.RootDirectory,
            Path.Combine(assets, "lang"), profile.GetPath("temp"), profile.GetPath("legacy")));
        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        Settings.Default.Lang = culture.Name;
        TestUiDispatcherHost.Invoke(() =>
        {
            DispatcherHelper.UIDispatcher = TestUiDispatcherHost.Dispatcher;
            // 共有ホストは Light とダイアログの辞書を設定する。App.xaml と同じ順序で共通スタイルも適用する。
            Application.Current.Resources.MergedDictionaries.Insert(0, new ResourceDictionary
            {
                Source = new Uri("/BeMusicSeeker;component/Themes/Simple Styles.xaml", UriKind.Relative)
            });
            ResourceService.Current.ChangeCulture(culture.Name);
            if (!JsonLanguageCatalog.TryGetString(culture.Name, "General", out string general)
                || general != Resources.General || !Equals(ResourceService.Current.DisplayCulture, culture))
            {
                throw new InvalidDataException($"表示辞書 {culture.Name} を適用できません。");
            }
            AppFontService.ApplyFontFamily(Settings.Default.AppearanceFontFamily, AppFontRole.Ui);
            AppFontService.ApplyFontFamily(Settings.Default.CustomTableFontFamily, AppFontRole.Table);
        });
        var capture = new ManualCapture(culture, output);
        foreach ((string? name, Action<ManualCapture>? run) in groups)
        {
            if (group is null || group == name)
            {
                Console.WriteLine($"{culture.Name} [{name}]");
                run(capture);
            }
        }
    }
}
