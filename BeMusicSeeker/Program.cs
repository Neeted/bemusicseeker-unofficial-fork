#nullable enable
using System;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Runtime;

namespace BeMusicSeeker;

/// <summary>HTML解析専用起動を先に振り分け、通常起動ではWPFより先に実行時の配置を確定する入口です。</summary>
internal static class Program
{
    /// <summary>専用起動の結果と通常起動の終了コードをそれぞれ返します。</summary>
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length != 0 && args[0] == PlaylistHtmlAnalysisWorker.Switch)
        {
            return PlaylistHtmlAnalysisWorker.RunFromCommandLine(args);
        }

        ApplicationRuntimeOptions options;
        try
        {
            string executablePath = Environment.ProcessPath
                ?? throw new InvalidOperationException("Application process path is not available.");
            options = ApplicationRuntimeOptionsParser.Capture(executablePath, args);
            CommandLineSwitches.Configure(options.LogOptions);
            ApplicationPathPolicy.Configure(options.Paths);
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine("Application startup options failed: " + exception.Message);
            return 1;
        }
        App application = new(options);
        application.InitializeComponent();
        return application.Run();
    }
}
