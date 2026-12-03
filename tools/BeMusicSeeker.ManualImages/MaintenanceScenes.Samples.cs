using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;

namespace BeMusicSeeker.ManualImages;

internal static partial class MaintenanceScenes
{
    private const string LibraryRoot = @"C:\BMS\Library";
    private const string InboxRoot = @"C:\BMS\Incoming";

    private static ChartPackage[] CreateInstalledPackages()
    {
        string aurora = Path.Combine(LibraryRoot, "Aurora Signal");
        string drift = Path.Combine(LibraryRoot, "Coastal Drift");
        return
        [
            Package(aurora,
                WithHealth(Chart(aurora, "aurora-hyper.bms", "Aurora Signal [HYPER]", "Northline", 962), 48, 48, 12, 12),
                WithHealth(Chart(aurora, "aurora-another.bms", "Aurora Signal [ANOTHER]", "Northline", 1376), 48, 48, 12, 12)),
            Package(drift,
                WithHealth(Chart(drift, "drift-normal.bms", "Coastal Drift [NORMAL]", "Glass Coast", 538), 62, 62, 9, 9, 1, 1),
                WithHealth(Chart(drift, "drift-hyper.bms", "Coastal Drift [HYPER]", "Glass Coast", 803), 62, 62, 9, 9, 1, 1))
        ];
    }

    private static ChartPackage[] CreatePendingPackages()
    {
        string aurora = Path.Combine(InboxRoot, "Aurora Signal");
        string auroraDestination = Path.Combine(LibraryRoot, "Aurora Signal");
        string auroraArchive = @"C:\BMS\Archive\Aurora Signal";
        string drift = Path.Combine(InboxRoot, "Coastal Drift");
        string driftDestination = Path.Combine(LibraryRoot, "Coastal Drift");
        string dusk = Path.Combine(InboxRoot, "Dusk Relay");
        var ambiguous = ChartWarning.CreateWithPathPair(ChartWarningKind.InstallEstimationAmbiguous, auroraDestination, auroraArchive);
        ChartFile PendingAurora(string file, string difficulty, int notes) => WithHealth(
            Chart(aurora, file, $"Aurora Signal [{difficulty}]", "Northline", notes, ambiguous) with
            {
                InstallDestinationTitle = "Aurora Signal",
                InstallDestinationArtist = "Northline",
                InstallDestinationSuggestions = [auroraDestination, auroraArchive]
            }, 48, 48, 11, 12);
        return
        [
            Package(aurora, PendingAurora("aurora-ex.bms", "EX", 1648), PendingAurora("aurora-sp.bms", "SP", 1216)),
            Package(drift,
                WithHealth(Chart(drift, "drift-insane.bms", "Coastal Drift [INSANE]", "Glass Coast", 1482) with
                {
                    InstallDestination = driftDestination,
                    InstallDestinationTitle = "Coastal Drift",
                    InstallDestinationArtist = "Glass Coast",
                    InstallDestinationSuggestions = [driftDestination]
                }, 62, 62, 9, 9, 1, 1)),
            Package(dusk,
                WithHealth(Chart(dusk, "dusk-extra.bms", "Dusk Relay [EXTRA]", "Kite Circuit", 1248,
                    ChartWarning.Create(ChartWarningKind.SingleBmsFile)), 0, 41, 0, 5))
        ];
    }

    private static ChartFile[] CreateLr2Charts()
    {
        return
        [
            Chart(Path.Combine(LibraryRoot, "Dusk Relay"), "dusk-🎼.bms", "Dusk Relay [EXTRA]", "Kite Circuit", 1248,
                ChartWarning.Create(ChartWarningKind.Lr2PathEncodingUnsupported)),
            Chart(Path.Combine(LibraryRoot, "Paper Satellites"), "satellites.bms", "Paper Satellites", "Folded Sky", 845,
                ChartWarning.Create(ChartWarningKind.Lr2ResourcePathUnsupported)),
            Chart(Path.Combine(LibraryRoot, "Longwave", "Original Release", "Charts", "Extra Arrangements",
                    "Alternate Versions", "September Edition", "Single Play", "Additional Difficulties",
                    "Bonus Charts", "Final Master", "Revision Three", "Event Distribution", "Extra Folder", "Extended Mix"),
                "longwave-extended-another-edition.bms", "Longwave [EXTENDED]", "Quiet Meridian", 1412,
                ChartWarning.Create(ChartWarningKind.Lr2PathTooLong)),
            Chart(Path.Combine(LibraryRoot, "Blue Terminal"), "terminal.bms", "Blue Terminal", "Coil Garden", 726,
                ChartWarning.Create(ChartWarningKind.Lr2ResourcePathTooLong))
        ];
    }

    private static ChartFile[] CreateZeroNoteCharts()
    {
        return
        [
            Chart(Path.Combine(LibraryRoot, "Aurora Signal"), "aurora-preview.bms", "Aurora Signal [PREVIEW]", "Northline", 0),
            Chart(Path.Combine(LibraryRoot, "Coastal Drift"), "drift-readme.bms", "Coastal Drift [GUIDE]", "Glass Coast", 0),
            Chart(Path.Combine(LibraryRoot, "Paper Satellites"), "satellites-branch.bms", "Paper Satellites [RANDOM]", "Folded Sky", 0,
                ChartWarning.Create(ChartWarningKind.ZeroNoteMismatch)),
            Chart(Path.Combine(LibraryRoot, "Blue Terminal"), "terminal-demo.bms", "Blue Terminal [DEMO]", "Coil Garden", 0)
        ];
    }

    private static ChartFile[] CreateParseErrorCharts(CultureInfo culture)
    {
        bool japanese = culture.TwoLetterISOLanguageName == "ja";
        return
        [
            Chart(Path.Combine(LibraryRoot, "Lantern Echo"), "lantern-alt.bms", "Lantern Echo [ALT]", "Paper Kite", null,
                ChartWarning.CreateChartInfoParseFailure("FormatException", "parse_failed",
                    japanese ? "小節 032 のノート定義を読み取れません。" : "A note definition in measure 032 could not be read.")),
            Chart(Path.Combine(LibraryRoot, "Coastal Drift"), "drift-extended.bmson", "Coastal Drift [EXTENDED]", "Glass Coast", null,
                ChartWarning.CreateChartInfoParseFailure("JsonException", "parse_failed",
                    japanese ? "sound_channels の配列の終端がありません。" : "The sound_channels array is unterminated.")),
            Chart(Path.Combine(LibraryRoot, "Longwave"), "longwave-edit.bms", "Longwave [EDIT]", "Quiet Meridian", null,
                ChartWarning.CreateChartInfoParseFailure("TimeoutException", "timeout",
                    japanese ? "詳細解析が制限時間を超えました。" : "Chart analysis exceeded its time limit."))
        ];
    }

    private static ChartFile[] CreateEncodingCharts()
    {
        return
        [
            Chart(Path.Combine(LibraryRoot, "Moonlit Harbor"), "harbor-hyper.bms", "譛磯擇縺ｮ貂ｯ [HYPER]", "縺ｿ縺ｪ縺ｨ", 963) with { EncodingName = "shift_jis" },
            Chart(Path.Combine(LibraryRoot, "Glass Reef"), "reef-alt.bms", "çŽ»ç’ƒæµ· [ALT]", "Mizu", 742) with { EncodingName = "windows-1252" },
            Chart(Path.Combine(LibraryRoot, "Dawn Track"), "dawn.bms", "¹Ù´ÙÀÇ »õº®", "Daybreak", 686) with { EncodingName = "windows-1252" },
            Chart(Path.Combine(LibraryRoot, "Cloud Letter"), "cloud-hyper.bms", "莠代・謇狗ｴ・ [HYPER]", "Sora", 884) with { EncodingName = "shift_jis" }
        ];
    }

    private static ChartFile[] CreateResourceCharts()
    {
        return
        [
            WithHealth(Chart(Path.Combine(LibraryRoot, "Lantern Echo"), "lantern-alt.bms", "Lantern Echo [ALT]", "Paper Kite", 1080), 33, 48, 8, 12),
            WithHealth(Chart(Path.Combine(LibraryRoot, "Coastal Drift"), "drift-hyper.bms", "Coastal Drift [HYPER]", "Glass Coast", 803), 62, 62, 9, 9, 0, 1),
            WithHealth(Chart(Path.Combine(LibraryRoot, "Blue Terminal"), "terminal.bms", "Blue Terminal", "Coil Garden", 726), 24, 32, 7, 7),
            WithHealth(Chart(Path.Combine(LibraryRoot, "Paper Satellites"), "satellites.bms", "Paper Satellites", "Folded Sky", 845), 35, 35, 3, 5, 0, 1),
            WithHealth(Chart(Path.Combine(LibraryRoot, "Longwave"), "longwave.bms", "Longwave", "Quiet Meridian", 914), 22, 44, 1, 8)
        ];
    }

    private static DuplicateGroup[] CreateDuplicateGroups()
    {
        return
        [
            DuplicateGroupFor("Aurora Signal", "Northline", "aurora-hyper.bms", "Original", "Backup"),
            DuplicateGroupFor("Dusk Relay", "Kite Circuit", "dusk-another.bms", "Original", "Archive", "Copy"),
            DuplicateGroupFor("Paper Satellites", "Folded Sky", "satellites.bms", "Original", "Old")
        ];
    }

    private static DuplicateGroup DuplicateGroupFor(string title, string artist, string filename, params string[] editions)
    {
        string[] folders = [.. editions.Select(edition => Path.Combine(LibraryRoot,
            edition == "Original" ? title : $"{title} ({edition})"))];
        var charts = new List<ChartFile>();
        var warning = ChartWarning.Create(ChartWarningKind.DuplicateChart);
        string sameContent = Hash($"{title}/{filename}");
        foreach (string folder in folders)
        {
            charts.Add(WithHealth(Chart(folder, filename, title, artist, 1064, warning) with { Md5 = sameContent }, 48, 48));
        }
        charts.Add(WithHealth(Chart(folders[0], "normal.bms", $"{title} [NORMAL]", artist, 546), 48, 48));
        return new DuplicateGroup(charts, [.. folders]);
    }

    private sealed class CandidateSource(DuplicateGroup[] groups) : IDuplicateMergeCandidateListSource
    {
        public Func<string, bool> CaptureRegisteredBmsRootPredicate() => _ => false;

        public IReadOnlyDictionary<string, (string Title, string Artist)> ResolveDestinationDisplayPairs(
            IReadOnlyList<string> folders, CancellationToken cancellationToken)
            => groups.SelectMany(group => group.ChartFiles).GroupBy(chart => chart.Directory, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => (group.First().RawTitle, group.First().Artist), StringComparer.OrdinalIgnoreCase);
    }

    private static ChartPackage Package(string directory, params ChartFile[] charts)
    {
        var package = ChartPackage.FromChartEntries(charts.Select(PackageChartEntry.FromChart));
        package.path = directory;
        return package;
    }

    private static ChartFile Chart(string folder, string file, string title, string artist, int? notes, params ChartWarning[] warnings)
    {
        string path = Path.Combine(folder, file);
        return new ChartFile(file.EndsWith(".bmson", StringComparison.Ordinal) ? ChartFileKind.Bmson : ChartFileKind.Bms,
            path, Hash(path), null, title, title.Split(" [", 2)[0], artist, "Electronic", null, null,
            "10", 10, 7, notes is int count ? new ChartDetails { notes = count } : null,
            warnings: warnings, encodingName: "UTF-8")
        { RawArtist = artist };
    }

    private static ChartFile WithHealth(ChartFile chart, int wav, int wavDefined,
        int bga = 0, int bgaDefined = 0, int movie = 0, int movieDefined = 0)
    {
        var health = new ResourceHealthMaintenanceSnapshot
        {
            Path = chart.Path,
            Hash = chart.Md5,
            Encoding = chart.EncodingName,
            WavFilesExisting = wav,
            WavFilesDefined = wavDefined,
            BgaFilesExisting = bga,
            BgaFilesDefined = bgaDefined,
            MovieFilesExisting = movie,
            MovieFilesDefined = movieDefined,
            StagefileDefined = false,
            BackbmpDefined = false,
            BannerDefined = false,
            Origin = MaintenanceInfoOrigin.Calculated
        };
        return chart with
        {
            Warnings = [.. chart.Warnings, .. BmsLibraryMaintenanceService.BuildResourceHealthWarnings(health)],
            ResourceHealthMaintenanceSnapshot = health,
            WAVHealth = health.GetWavHealth(),
            BGAHealth = health.GetBgaHealth(),
            MovieHealth = health.GetMovieHealth()
        };
    }

    private static string Hash(string text) => Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(text)));
}
