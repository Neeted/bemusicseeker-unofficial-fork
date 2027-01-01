# BeMusicSeeker Unofficial Fork User Manual

[![Japanese](https://img.shields.io/badge/lang-Japanese-blue.svg)](manual.ja.md)
[![English](https://img.shields.io/badge/lang-English-red.svg)](manual.md)

![BeMusicSeeker](img/header.jpg)

This manual explains BeMusicSeeker Unofficial Fork, from registering your library and searching or playing charts to installing packages, organizing files, and using playlists and play history.

## Table of Contents

- [Introduction](#introduction)
- [Initial Setup](#initial-setup)
    - [Preparing Everything 1.5 (x64)](#preparing-everything-15-x64)
    - [Migrating Existing Settings](#migrating-existing-settings)
    - [First Launch](#first-launch)
    - [Operating Mode](#operating-mode)
    - [First Scan](#first-scan)
- [Settings Dialog](#settings-dialog)
    - [Settings That Need Attention](#settings-that-need-attention)
    - [General](#general)
    - [Player Integration](#player-integration)
        - [LR2 Play Log](#lr2-play-log)
        - [beatoraja Integration](#beatoraja-integration)
        - [BMZ Player Integration](#bmz-player-integration)
    - [Appearance](#appearance)
    - [Playback](#playback)
    - [Audio](#audio)
    - [Recording](#recording)
    - [Playlist Settings](#playlist-settings)
    - [Install](#install)
        - [Installation destination](#installation-destination)
        - [New folder naming](#new-folder-naming)
        - [Import and new installation](#import-and-new-installation)
        - [Automatic destination estimation](#automatic-destination-estimation)
        - [Overwriting and source package cleanup](#overwriting-and-source-package-cleanup)
        - [Confirmation messages](#confirmation-messages)
    - [Backup](#backup)
    - [Advanced](#advanced)
        - [Startup Sort Cache Preparation](#startup-sort-cache-preparation)
        - [Temporary Folder Location](#temporary-folder-location)
        - [Temporary File Cleanup](#temporary-file-cleanup)
        - [Audio File Search Order](#audio-file-search-order)
    - [Right-click settings](#right-click-settings)
- [Startup / Reload / Progress Display](#startup--reload--progress-display)
    - [Automatic Updates](#automatic-updates)
    - [Progress Display](#progress-display)
    - [Operations That Cannot Run Together](#operations-that-cannot-run-together)
    - [Library Reload](#library-reload)
    - [Re-run Initialization](#re-run-initialization)
    - [Playlist Reload](#playlist-reload)
- [Screen Layout](#screen-layout)
- [Library List](#library-list)
    - [Viewing LR2IR Rankings](#viewing-lr2ir-rankings)
    - [Selecting and Editing Rows](#selecting-and-editing-rows)
    - [Copy Operations](#copy-operations)
    - [Context Menu](#context-menu)
    - [Checking Chart Properties](#checking-chart-properties)
    - [Tree Context Menu](#tree-context-menu)
    - [Other Popup Menus](#other-popup-menus)
- [Search](#search)
    - [Keywords and Search Conditions](#keywords-and-search-conditions)
    - [Completion, History, and Favorites](#completion-history-and-favorites)
- [Playback / Recording](#playback--recording)
    - [Playing Charts](#playing-charts)
    - [Playback Panel Controls](#playback-panel-controls)
    - [Adjusting Key Sounds, BGM, Speed, and Pitch](#adjusting-key-sounds-bgm-speed-and-pitch)
    - [Viewing the Chart and BGA](#viewing-the-chart-and-bga)
    - [Changing the Key Order](#changing-the-key-order)
    - [Adjusting the Chart Skin and Hit Effects](#adjusting-the-chart-skin-and-hit-effects)
    - [Finding and Looping a Dense Passage](#finding-and-looping-a-dense-passage)
    - [Converting to Audio Files](#converting-to-audio-files)
- [Playlists](#playlists)
    - [Playlist Summary](#playlist-summary)
    - [Playlist Detail](#playlist-detail)
    - [Downloading Main Packages and Additional Charts](#downloading-main-packages-and-additional-charts)
    - [Playlist Lamp Viewer](#playlist-lamp-viewer)
    - [Managing beatoraja Difficulty Tables](#managing-beatoraja-difficulty-tables)
    - [Import External Playlist](#import-external-playlist)
    - [Built-in Difficulty Estimates and Recommendations](#built-in-difficulty-estimates-and-recommendations)
    - [Playlist Properties](#playlist-properties)
    - [Custom Folder Output](#custom-folder-output)
    - [URL1/URL2 Completion](#url1url2-completion)
- [Install / Pending Packages](#install--pending-packages)
    - [Installation Steps](#installation-steps)
    - [New](#new)
    - [Pending](#pending)
    - [Install-Destination Estimation](#install-destination-estimation)
    - [Smart Overwrite](#smart-overwrite)
    - [Advanced Features](#advanced-features)
- [Maintenance](#maintenance)
    - [Unregistered in chart viewer](#unregistered-in-chart-viewer)
    - [LR2 Compatibility Warnings](#lr2-compatibility-warnings)
    - [Zero-Note Search](#zero-note-search)
    - [Parse Errors](#parse-errors)
    - [Garbled Text Check](#garbled-text-check)
    - [Duplicate File Check](#duplicate-file-check)
    - [Split Placement Check](#split-placement-check)
    - [Duplicate Audio Check](#duplicate-audio-check)
    - [Compare WAV and OGG](#compare-wav-and-ogg)
    - [Resource Shortage Check](#resource-shortage-check)
- [Play Log](#play-log)
    - [Displayed History](#displayed-history)
    - [Periods and Unfinalized / Diagnostics](#periods-and-unfinalized--diagnostics)
    - [Summary](#summary)
        - [BMZ Player Judgment Count, Play Count, and Playtime](#bmz-player-judgment-count-play-count-and-playtime)
    - [Reading Rows](#reading-rows)
    - [Display Target and FOLDER](#display-target-and-folder)
    - [Play Log Context Menu](#play-log-context-menu)
    - [Notes for beatoraja](#notes-for-beatoraja)
- [Backup / Uninstall](#backup--uninstall)
    - [Playlist Backup and Restore](#playlist-backup-and-restore)
    - [Automatic LR2 File Backups](#automatic-lr2-file-backups)
    - [Protecting Application Settings and the BMS Library](#protecting-application-settings-and-the-bms-library)
    - [Uninstalling Application Data](#uninstalling-application-data)
- [FAQ / Troubleshooting](#faq--troubleshooting)
    - [Logs / Bug Reports](#logs--bug-reports)
    - [Startup / Initialization](#startup--initialization)
    - [Download / Install](#download--install)
    - [Playlists / External Sites](#playlists--external-sites)
    - [LR2 Integration](#lr2-integration)
    - [Play Log Troubleshooting](#play-log-troubleshooting)
    - [Audio Playback and Conversion](#audio-playback-and-conversion)
    - [Maintenance Troubleshooting](#maintenance-troubleshooting)
    - [Search Troubleshooting](#search-troubleshooting)
- [References](#references)

## Introduction

BeMusicSeeker combines BMS / bmson library management, search, audio playback, installation, playlists, and maintenance. Choose standalone mode or link your library with LR2. You can load scores and play history from LR2, beatoraja, or BMZ Player, and export difficulty tables for beatoraja.

Start by registering your library in [Initial Setup](#initial-setup). Then use [Search](#search) to find charts and [Playback / Recording](#playback--recording) to preview or convert them. To add new works or additional charts, see [Install / Pending Packages](#install--pending-packages).

> [!CAUTION]
> Installing and organizing charts can move, delete, or overwrite actual files. LR2 integration also updates databases and configuration files. Make a [backup](#backup--uninstall) before major cleanup, and regularly keep a separate copy of your BMS library.

## Initial Setup

BeMusicSeeker Unofficial Fork is a portable application that does not require installation. Download the latest version from the [release page](https://github.com/Neeted/bemusicseeker-unofficial-fork/releases), extract it to any folder, and start it. Do not run it directly from the ZIP file; always extract it to a writable folder first.

Before extracting the ZIP, right-click the downloaded file, open `Properties`, and if an `Unblock` checkbox appears near the bottom of the window, check it and press `Apply`. This clears the safety mark Windows adds to files downloaded from the internet before the package is extracted. Applying it to the ZIP first helps avoid Windows applying extra restrictions to `BeMusicSeeker.exe` or bundled DLL files after extraction.

![Unblock the downloaded ZIP from Properties](img/allow_zoneid3.png)

The application creates files such as `config/user.config` and `data/song.db` near the executable. If you place it under `Program Files`, in a read-only folder, or in a location where sync conflicts are likely, saving settings or creating the standalone DB may fail. When updating manually, keep `config` and `data` and overwrite the main application files with the new version.

### Preparing Everything 1.5 (x64)

If possible, install [Everything 1.5 (x64)](https://www.voidtools.com/everything-1.5/) first.

During initialization, BeMusicSeeker enumerates a large number of BMS chart files, audio files, images, videos, and related resources. When Everything is available, chart and resource-file searches can be accelerated. The application can run without it, but first scans and reloads may take a long time for large libraries.

Start BeMusicSeeker after Everything has finished indexing your BMS-related folders and can search them.

> [!CAUTION]
> When Everything is available, BeMusicSeeker treats Everything's search results as all of the charts in your BMS directories. Charts in locations that are not in Everything's index (such as drives or folders you have not added to the index, network drives, or junction targets that Everything does not follow) are not found and are removed from the library by the startup scan or a reload. In LR2-linked mode, they are also removed from `song.db`. The chart files themselves are not deleted, but information stored for each chart cannot be restored. If you register such a location as a BMS directory, add it to the index in Everything's options and confirm that Everything can search it, or exit Everything before using BeMusicSeeker. When Everything is unavailable, ordinary file searching is used and a warning says so.

### Migrating Existing Settings

In an environment where the traditional BeMusicSeeker is already installed, existing settings are copied automatically on first launch. The destination is `config/user.config` under the folder where this application is placed. The original BeMusicSeeker settings file is not modified.

If you enabled “Load beatoraja scores” in an earlier version, [Player Integration](#player-integration) uses beatoraja as the source. If you left it off, the source is LR2.

### First Launch

On first launch, an initial setup dialog with language selection is shown.

![Initial setup](img/manual/en/initial-setup.png)

Choose a language, configure the required settings, add BMS directories, and press `Confirm BMS directories`. Then press `Start with this environment` to begin the first scan. Once preparation is complete, the Settings dialog closes and the first scan and other initialization continue in the main window. If initialization fails, the Settings dialog opens again after you close the error message, so you can correct the cause and press `Start with this environment` to retry. In LR2 linked mode, set the LR2 directory on the General page first. While any setting still needs correction, `Start with this environment` is unavailable. Use the entries under `Settings that need attention` at the bottom of the Settings dialog to go to each field and correct it.

The bottom of the Settings dialog shows a message about what to do next. While settings still need attention, it asks you to configure the items under "Settings that need attention"; once everything is ready, it asks you to press `Start with this environment`. While startup or initialization is running, `Start with this environment` and this message are hidden.

### Operating Mode

Choose the operating mode in the `General` settings category.

| Mode | Purpose | Required setup |
| --- | --- | --- |
| Standalone, not linked with LR2 | Manage BMS / bmson using `data/song.db` under the application folder. | Register BMS directories in `General` and a new-install destination in `Install`. |
| Linked with LR2 | Link the library, scores, and custom folders with LR2. | In addition to the above, configure the LR2 directory and custom folder output destinations. |

Standalone mode does not use LR2 scores, custom folders, or IR integration. You can still display scores from beatoraja or BMZ Player.

> [!CAUTION]
> Before saving your first LR2 linked setup, back up LR2's `song.db`, the selected LR2 configuration file (`config.xml` or `config.xmh`), and each player's `score.db`. BeMusicSeeker updates the LR2 library and configuration.

In LR2 linked mode, `song.db` is updated when charts are installed or organized. bmson is managed within BeMusicSeeker. See [General](#general) for setup and [Custom Folder Output](#custom-folder-output) for destinations. Changing the operating mode or LR2 directory while the library is running opens a restart confirmation. Canceling restores the saved settings.

### First Scan

After settings are complete, the first scan starts. The first scan checks all chart files, registers them in the DB, and creates the basic data required for install estimation and maintenance information.
Depending on library size, disk speed, and Everything availability, this may take several minutes or longer.

Once the first build is complete, later launches mainly use differential updates. If you move the entire BMS folder tree significantly, or rebuild the DB from an empty state, the heavy processing will run again.

## Settings Dialog

Changes to appearance, volume, and network settings take effect as soon as you confirm them. BeMusicSeeker saves consecutive changes together and saves pending changes when you close Settings. Press Enter or leave a text field to confirm its value. Sliders confirm the value when you finish adjusting them.

For settings with a confirmation button, such as BMS directories, press the button after editing to save your changes. If a save fails, see [When a settings operation cannot finish](#when-a-settings-operation-cannot-finish).

### Settings That Need Attention

![Settings that need attention and the corresponding field](img/manual/en/settings-guidance.png)

When a setting required to start using the library has a problem, `Settings that need attention` appears at the bottom of the Settings dialog and lists each problem as "Page: reason". Click an entry, or select it and press Enter or Space, to open that page and bring the field into view. Pages with problems show a `!` mark in the category list, and the reason also appears below the field.

In LR2 linked mode, while the LR2 settings cannot be loaded, the LR2 directory entry is listed first. If the LR2 directory is not set, it reads `Set the LR2 directory.` The playlist output destinations, the install destination, and the entry asking you to add and confirm a BMS directory are not listed until the LR2 settings can be loaded. If no BMS directory is registered, a single entry on the General page's BMS directories field asks you to add a BMS directory, select a new install destination, and confirm.

If player integration, external images, BMT output, or external players require a file or directory, the field explains what is missing. Select the required file or directory, choose another score source, or disable the affected feature. If settings saved by an earlier version need attention, select an entry in the list to go directly to the field.

### General

![General Settings](img/manual/en/settings-general.png)

Configure the language, operating mode, LR2 directory, and BMS directories.

#### Registering BMS Directories

In either mode, edit the search-root list with `Add`, drag and drop, and removal, then press `Confirm BMS directories`. Until you confirm, the message "Changes are not confirmed yet." appears below the field and nothing is saved. Multiple edits apply once using the final list. In LR2 linked mode, the list cannot be edited while the LR2 settings cannot be loaded (for example, when the LR2 directory is not set); you are asked to set the LR2 directory first.

While no new install destination is decided, a `New install destination` field appears only during list edits. If exactly one BMS directory is in the list, it is shown as already selected; if there are several, select one before confirming. Selection alone does not save changes. When removing the current install destination, check `Current install destination (to be removed)` and select a remaining BMS directory under `New install destination` before confirming. If no directories remain, add a BMS directory or use `Discard these changes` to restore the list and install destination.

Removing a folder from search unregisters its charts and leaves the original files in place. To switch to an empty folder, select it as the new-install destination and confirm the directory list. You can then install charts there.

Registered paths adopt the actual folder-name casing confirmed during scanning.

In LR2 linked mode, registrations are saved as absolute paths, including paths entered in relative form. If you move the LR2 installation to another location, register the BMS directories at their new locations.

When an LR2 directory is configured, its built-in `LR2files\CustomFolder` and subfolders cannot be explicitly registered as BMS directories in either mode. Its parent folders and drive root remain available for registration.

#### Linked with LR2

Normally, specifying the `LR2 directory` automatically sets the standard locations for `song.db` and `config.xml` / `config.xmh`. Use each file's `Browse` button only when the standard location cannot be used. The status display identifies standard and individually configured paths.

Even when the `LR2 directory` is empty, if `song.db` and `config.xml` / `config.xmh` are in the standard locations of the same LR2 folder, BeMusicSeeker uses that folder as the LR2 directory and shows the inferred path in the warning under the field. Setting the `LR2 directory` is still recommended.

> [!CAUTION]
> When the `LR2 directory` is empty and cannot be determined from the locations of `song.db` and `config.xml` / `config.xmh`, the LR2 score DB cannot be used, LR2's built-in custom folders (`LR2files\CustomFolder`) are not synchronized to the LR2 song DB, and LR2 backup does not save the score DB.

To select files individually, open `Details` in the environment section. Select both paths, then use `Apply environment (restart when running)` in that Details section to apply them with one restart. During initial setup, this only saves the settings. Complete the required settings and press `Start with this environment` to begin initialization.

Add or remove BMS directories through BeMusicSeeker's `General` category. LR2 database auto-update is set to manual-only when saving the initial setup and on startup.

> [!CAUTION]
> BeMusicSeeker also manages charts that LR2 cannot read. Check [LR2 Compatibility Warnings](#lr2-compatibility-warnings) and address charts that may cause problems during LR2 selection or playback.

### Player Integration

![Player integration settings and score source selection](img/manual/en/settings-player-integration.png)

Choose LR2, beatoraja, or BMZ Player as the source for both scores and play history. The default is LR2. In standalone mode you can start with LR2 selected and leave scores and play history empty. To use LR2 scores, enable LR2 linked mode on the General page.

`Resync LR2 song.db data` is unnecessary during normal use. If you encounter problems with LR2 integration, see [LR2 Cannot Select a Chart](#lr2-cannot-select-a-chart).

#### LR2 Play Log

In LR2 linked mode, you can record plays made after installing this feature. Plays made before installation cannot be restored.

> [!CAUTION]
> Installation or repair changes the selected player's `score.db`. Check the player and back up `score.db` before proceeding.

Check the `LR2 Play Log` status and use the button beside it to install or repair the feature. View recorded history in [Play Log](#play-log). For stopping recording or deleting history, see [Uninstalling Application Data](#uninstalling-application-data).

#### beatoraja Integration

Specify the beatoraja directory. BeMusicSeeker reads table and player locations from `config_sys.json` in that directory and reads scores from the selected player folder's `score.db`.

First choose the beatoraja directory. Expand Details to check the player, score database, and table output location. To load scores and play history, choose `beatoraja` as the source. If you use several players, select the one you want. Once a valid score database is available, BeMusicSeeker saves the selection and updates scores and play history without a restart.

See [Managing beatoraja Difficulty Tables](#managing-beatoraja-difficulty-tables) for table import and export. For updating beatoraja's song database, you can use the separate [songdata-updater](https://github.com/Neeted/songdata-updater) tool.

#### BMZ Player Integration

![Browse button for the BMZ Player data folder and the profile selector](img/manual/en/settings-bmz-player.png)

Scroll to `BMZ Player` and click `Browse` to select the data folder containing `library.db` and `profiles`. The default for an installer setup is `%APPDATA%\BMZ Player`. For a portable setup, select the `data` folder beside the executable.

When you select a folder, the profile currently in use by BMZ Player is suggested if available. Choose the profile you want, then open `Details` to check its score database path. For example, a profile named `main` uses `profiles\main\score.db` inside the data folder.

Choose `BMZ Player` as the source to load that profile’s best scores and play history. If you later switch profiles in BMZ Player, you can select the new profile here.

### Appearance

![Settings Appearance](img/manual/en/settings-appearance.png)

Change settings related to themes and display.

Use **App font** to choose the font for the tree, menus, settings, and dialogs. The default is Yu Gothic UI.

Under **List**, choose **Font** to change the headers, cells, and cell editors in the chart, playlist, and merge candidate lists. The default is Meiryo UI. You can also adjust the font size in steps of 0.5, the row height, and the header height.

Both settings use fonts installed on Windows. Characters missing from the selected font use the default for that setting. Icons, clear lamps, and DJ LEVEL indicators use their own fonts.

### Playback

![Playback settings with Internal player selected and the Chart parsing and Draw style lists visible](img/manual/en/settings-playback.png)

**Expanded panel view** chooses what the expanded panel shows while a chart is playing: the chart with **BMS player** (default), or only the artwork and song title with **Sound only**. This is the same setting as the button on the playback panel. See [Viewing the Chart and BGA](#viewing-the-chart-and-bga).

Choose how to play charts from the list.

| Player | When to use it |
| --- | --- |
| Internal player | Listen to BMS, BME, BML, PMS, and bmson charts and [view the chart and its BGA](#viewing-the-chart-and-bga). Also select this option to preview a pending chart that needs temporary placement in its `INSTL DST` folder. **Open and close the panel automatically** is on by default. The panel opens when playback starts and closes when it ends. |
| mBMplay | Select `mBMplay.exe` to open BMS, BME, BML, and PMS charts in a separate window. If your version supports bmson, turn on **Also play bmson charts** to open those charts too. This setting is off by default. The default arguments are `{filePath}`. Use `-nobga {filePath}` to skip loading BGA. |
| Custom external player | Set the executable and its arguments on this page. BeMusicSeeker replaces `{filePath}` with the selected chart’s absolute path. Choose a player that supports bmson to open bmson charts. |

**Chart parsing** sets the timing for audio, BGA, chart duration, and seeking the next time you start a BMS, BME, BML, or PMS chart. Change it in the application's **Playback** settings or in **Player settings** on the playback panel. **LR2-style** skips ahead at a negative STOP, reverses on a negative extended BPM, and ignores SCROLL and SPEED. To apply the setting to the current chart, double-click it in the list to start it again. This setting does not affect bmson playback or audio file conversion.

Select **Internal player** to change **Draw style**. This is the same setting as in [Player settings on the playback panel](#viewing-the-chart-and-bga). On BMS charts playing with Standard chart parsing, the SCROLL and SPEED display changes immediately without affecting playback timing or audio.

### Audio

![Audio Settings](img/manual/en/settings-audio.png)

Configure the internal player's output driver, device, sample rate, format, and volume. Choose `WASAPI (Shared)` (default), `WASAPI (Exclusive)`, or `ASIO`. Selecting a driver and device displays their capabilities. Changing the driver or device resets sample rate and format to Auto; changing the sample rate resets only the format to Auto.

Click `Stop playback and test` to stop current playback and test the output settings being edited. Valid output combinations save automatically. Running the test itself does not save again. Audio output changes keep current playback running and apply from the next playback start. For problems, see [Audio Playback or Conversion Fails](#audio-playback-or-conversion-fails).

Advanced audio settings let you adjust low latency and buffer size for the selected driver. Smaller buffers reduce latency but may cause audio dropouts.

| Setting | Choices and default | How to choose |
| --- | --- | --- |
| Sample-rate conversion quality | `2`–`6`, default `2` | Higher values reduce conversion error and increase CPU load. Shared by playback, tests, and audio conversion. |
| Playback SRC parallelism | `1`–`4`, default `1` | `2`–`4` may improve processing speed. Audio file conversion always uses `1`. |

Changes apply from the next playback or conversion start.

> [!CAUTION]
> Playback parallelism `2`–`4` has a known issue that can omit a very short tail from resampled audio sources. Select `1` when preserving the tail matters.

Playback volume can also be adjusted from the panel. Conversion volume uses [Recording](#recording) normalization and gain, independently of playback volume and mute.

### Recording

![Recording Settings](img/manual/en/settings-recording.png)

Configure the format, quality, sample rate, sample format, volume, and filename used by `Convert to audio file`. See [Converting to Audio Files](#converting-to-audio-files) for the operation.

#### File Types and Encoders

| File type | Required external executable |
| --- | --- |
| WAVE | None |
| MP3 LAME | `lame.exe` |
| AAC Nero | `neroAacEnc.exe` |
| Opus | `opusenc.exe` |
| FLAC | `flac.exe` |
| Ogg Vorbis | `oggenc2.exe` |

For external formats, select the folder containing the required executable in `Executable search folder`. AAC Nero produces `.m4a` files. The default file type is WAVE and default quality is `0.8`. Quality is adjustable from `0.0` to `1.0` and is unused for WAVE. Sample rates are `Auto` (default), `11025`, `22050`, `32000`, `44100`, `48000`, `88200`, `96000`, `176400`, and `192000` Hz. Sample format choices are `Auto` (default), `8bit`, `16bit`, `24bit`, `32bit`, and `32bit (IEEE Float)`. The actual output format depends on the encoder.

#### Volume Normalization and Gain

| Volume normalization | Result |
| --- | --- |
| None | Output without normalization. |
| Peak level | Match volume using the maximum amplitude. |
| RMS level | Match volume using the RMS level of the entire track. |

Normalization defaults to `None` and gain to `1.0`. `Gain` adjusts the normalized volume from `0.5` to `1.5` times in `0.1` steps. Playback-panel volume and mute do not affect converted files.

> [!CAUTION]
> Conversion fails when RMS normalization or gain exceeds the range of integer audio output. Reduce gain, or choose `Peak level` with gain `1.0`. `32bit (IEEE Float)` WAVE can preserve amplitudes beyond that range.

#### Output Filenames

The default format is `[%ARTIST%] %TITLE%`. Combine the following placeholders.

| Placeholder | Content |
| --- | --- |
| `%ARTIST%` | Artist |
| `%TITLE%` | Title |
| `%GENRE%` | Genre |
| `%NO%` | Sequence number |
| `%FILE%` | Original chart filename |
| `%HASH%` | Original chart MD5 |

If an output filename already exists, an available numbered filename is used.

### Playlist Settings

![Playlist Settings](img/manual/en/settings-playlist.png)

Configure custom folder destinations and default folder types, the external table-list URI, URL completion, and play-log display presets.

- See [Custom Folder Output](#custom-folder-output) for LR2 destinations and folder types.
- See [URL1/URL2 Completion](#url1url2-completion) for main-package and additional-chart URLs.
- See [Import External Playlist](#import-external-playlist) for using external table lists.

#### Play Log FOLDER Display Presets

Click `Add` or `Edit`, enter a preset name, and select several playlists. Use these presets in the [Play Log Display Target and FOLDER](#display-target-and-folder) drop-down. `Remove from list` saves only when you choose `OK` in the confirmation.

### Install

![Install Settings](img/manual/en/settings-install.png)

Configure the installation destination, folder naming, import, destination estimation, overwriting and source cleanup, confirmation messages, and sound set directories.

#### Installation destination

Select a new-install destination from the registered BMS directories and configure new-folder naming. `Edit BMS directories` next to the selector takes you to the BMS directories field on the General page. Custom folder output destinations are excluded from the choices. See [Install / Pending Packages](#install--pending-packages) for installation steps.

#### New folder naming

`Folder name format` supports `%ARTIST%` (artist) and `%TITLE%` (title); include at least one of them. The default is `[%ARTIST%] %TITLE%`. For example, artist `Artist` and title `Song` produce `[Artist] Song` with the default format. This format is used both when creating folders during installation and by `Automatic folder renaming`.

`Restrict usable characters to Shift_JIS set` is ON by default. It replaces unsupported folder-name characters with characters representable in Shift_JIS to prioritize compatibility. It applies both to folder creation during installation and to automatic folder renaming.

#### Import and new installation

![Import and new installation options in Install settings](img/manual/en/settings-install-intake.png)

| Setting | Default | Purpose |
| --- | --- | --- |
| Try automatic download and installation when clicking the URL1/URL2 columns | OFF | Clicking a URL1/URL2 cell in a single row tries automatic retrieval and installation instead of opening a browser. Also enable startup BMS file scanning under `Advanced settings` → `Initialization`. This does not affect multi-row URL import. |
| Add packages to pending instead of automatically installing them, even when identified as new | OFF | Review packages in Pending even when identified as new. Use this to check destinations for owned works with changed chart hashes, or to keep difficulty table packages together. New packages held by this setting are not estimated automatically; run estimation manually as needed. |
| Minimum audio completeness for automatic new installation | 99% | Each chart's audio completeness is evaluated from the bundled files only. A package whose charts all meet or exceed this value is eligible for automatic new installation. You can choose 90% to 100% in 1% steps. Missing-resource warnings remain after installation. This is separate from the minimum for automatic destination selection. |
| Also require images, videos and other used resources for automatic new installation | OFF | When OFF, a package whose audio completeness meets the value above is eligible for automatic new installation even if images or videos are missing. When ON, all used resources such as images and videos are also required; incomplete packages remain pending. When the audio meets the condition, automatic searches for new candidates are skipped. After checking the missing resources, use `Install as new` from Pending if acceptable. |

#### Automatic destination estimation

![Install Settings: Automatic Destination Estimation](img/manual/en/settings-install-estimation.png)

| Setting | Default | Purpose |
| --- | --- | --- |
| Automatically select the top candidate with a strong title and artist match, even when multiple candidates remain | OFF | When candidates remain tied, select the top candidate if it meets the automatic selection conditions. When OFF, review and select a candidate. A uniquely determined candidate is selected automatically regardless of this setting. |
| Minimum audio completeness for automatic destination selection | 99% | Automatic selection requires each chart’s audio completeness, combining the candidate destination and bundled files, to meet this value. Choose 90–100% in 1% steps. Missing-resource warnings remain, and this does not change the conditions for allowing new installation. |
| Install automatically when estimation after import determines a destination | OFF | After packages are added to Pending, install without confirmation those whose destination is determined by that automatic estimation. Manual estimation is excluded. Other settings control overwriting and source package deletion. |

If a used resource name contains a parent-folder reference (`../` or `..\`), you can inspect the candidates, but automatic destination selection and automatic installation are held. Select a candidate or enter a destination, then install explicitly if needed. The warning remains.

See [Install-Destination Estimation](#install-destination-estimation) for reviewing candidates and running manual estimation.

#### Overwriting and source package cleanup

![Install Settings: Overwriting and Confirmation](img/manual/en/settings-install-files.png)

> [!CAUTION]
> Installation moves, overwrites, or deletes actual files. Make a separate copy before proceeding if you want to keep the original distribution. Moved source files are removed even when source package cleanup is OFF.

| Setting | Default | Purpose |
| --- | --- | --- |
| Exclude unnecessary files from installation | ON | Skip entire `__MACOSX` folders, `.DS_Store`, `desktop.ini`, `Thumbs.db`, and AppleDouble files whose names start with `._`. This also applies when installing from Pending. |
| Enable smart overwrite | ON | Compare the size and modification time of same-name files during differential installation, resource overwrites in owned packages, and duplicate folder merges. When OFF, overwrite with the source file. See [Smart Overwrite](#smart-overwrite) for the comparison rules. |
| Keep same-name .bmx/.pmx/.txt files with numbered names during smart overwrite | OFF | Only when smart overwrite is ON, install applicable same-name files with numbered names as needed. Identical content is not duplicated. |
| Delete owned charts remaining in the source package after normal installation | OFF | Clean up owned charts remaining after installation and empty source folders. If you exclude unnecessary files, cleanup also deletes the excluded originals. Cleanup is skipped if any other remaining files are unowned or unclassified. Moved files do not remain at the source even when OFF. |

#### Confirmation messages

| Setting | Default | Purpose |
| --- | --- | --- |
| Show a confirmation message for differential installation | ON | Confirm before operations that insert files into existing folders, such as differential installation to an estimated destination. |
| Show a confirmation message when installing a pending package as new | ON | Confirm when installing a pending package as new with no destination set. If a destination is already set, confirmation is required even when OFF. |

#### Sound set directories

Register folders that contain general-purpose sounds, such as MUSIC BOX, along with charts made for them. Even in the correct destination, the TITLE / ARTIST of such charts often does not resemble the existing charts. Registered folders remain candidates in [Install-Destination Estimation](#install-destination-estimation) without TITLE / ARTIST similarity as long as their audio files match.

Click `Add` and select folders, or drop folders onto the list. You can register BMS directories applied on the General page and folders inside them. Only the registered folder itself is covered, so register each subfolder you also want to use. To remove an entry, select it in the list and click `Remove`. The folder itself is not deleted. Changes are saved immediately.

When you rename, move, or merge folders in the application, their registrations change to the new location.

### Backup

![Backup Settings](img/manual/en/settings-backup.png)

Back up or restore playlists and configure automatic backups of LR2 files. See [Backup / Uninstall](#backup--uninstall) for operations, destinations, and restoration.

### Advanced

![Settings Advanced](img/manual/en/settings-advanced.png)

Configure message display, initialization, LR2 integration, network, the temporary folder, the audio file search order, and dangerous operations. Installation settings and installation confirmation messages are grouped under [Install](#install).

If startup scanning is OFF, [reload the library](#library-reload) before estimating install destinations.

#### Advanced Settings Reference

| Group | Setting | Default | Description |
| --- | --- | --- | --- |
| Message Display | Show confirmation message on registering to the chart viewer | ON | Shows a confirmation before chart viewer registration operations. |
| Message Display | Show a confirmation message when merging or cleaning up in “Duplicate file check” | ON | Shows a confirmation before duplicate-file-check operations that merge folders or clean up same-folder duplicate-hash charts. |
| Message Display | Show Recommend update messages | ON | Shows a notification when a recommendation update is applied and the estimated skill changes. |
| Initialization | Scan BMS files and component files at startup | ON | Check owned-file changes on startup. When OFF, reload the library manually before using install-destination estimation. |
| Initialization | Do not check playlist updates at startup | OFF | Skips external playlist update checks on startup. Reload playlists manually if needed. |
| Initialization | Set initial selection to Install > Pending at startup | ON | Opens the pending package screen as the initial view from the next startup. When OFF, the library root is selected. Changing the setting does not change the current selection. Intended for users who want to prioritize new installs and pending cleanup. |
| Initialization | Startup sort cache preparation | Basic only | Choose which columns to sort in advance after startup. See the [column comparison](#startup-sort-cache-preparation). Changes apply from the next application start. |
| LR2 Integration | Update LR2IR ranking cache on startup | OFF | Shows the selected LR2 player’s rankings and update dates after startup when LR2’s `Ir` folder is present. See [Viewing LR2IR Rankings](#viewing-lr2ir-rankings). |
| Network | Simultaneous external table downloads | 32 tables | How many external difficulty tables are fetched at the same time when registering or reloading. Enter `1` to `64`. |
| Network | Maximum size per chart or archive file | 512 MiB | Upper limit for one chart or archive file downloaded from a URL. Larger files are not downloaded. Enter `1` to `16384`. |
| Network | Distribution page size limit | 10 MiB | Maximum size of a page read when looking for download links during chart URL import or automatic BMS collection. Enter `1` to `512`. |
| Network | Download wait time | 30 seconds | For file downloads from a URL, how long to wait for a response to start, and for more data after the transfer stalls. While data keeps arriving, the download continues beyond this time. Enter `5` to `600`. |
| Network | Main and diff URL import concurrency | 5 items | Maximum number of simultaneous downloads and package inspections when importing selected main or diff URLs. Enter `1` to `16`. |
| Network | Concurrent downloads per host | 5 items | Maximum number of requests sent at the same time to the same distribution host during chart URL import and automatic BMS collection. The BMS SEARCH API always receives one request at a time, regardless of this value. Enter `1` to `16`. |
| Network | External table fetch time limit | 300 seconds | Time allowed for each HTML, header, or data request of an external table, from sending the request until the whole body is read. Enter `10` to `3600`. |
| Network | External table HTML size limit | 10 MiB | Upper limit for the size of an external table's HTML after decompression. Enter `1` to `512`. |
| Network | External table JSON size limit | 100 MiB | Upper limit for the size of an external table's header and data JSON after decompression. Enter `1` to `512`. |
| Network | Automatic BMS collection sources | See below | Check the sources to use and change their priority with the up and down buttons. Sources at the top have higher priority. You can turn off all sources. |
| Network | Automatic BMS collection concurrency | 5 items | How many items automatic BMS collection processes at the same time. Enter `1` to `16`. |
| Network | BMS SEARCH query interval | 600 milliseconds | Interval between queries sent to the BMS SEARCH API. Enter `0` to `10000`. |
| Temporary folder | Temporary folder location | Blank (Windows temporary area) | Where downloaded files are stored and archives are extracted. See [Temporary Folder Location](#temporary-folder-location). Changes apply from the next application start. |
| Temporary folder | Clean up the temporary folder automatically | ON | Deletes temporary files when you exit the app or remove packages from the Pending list. Turn it off to keep them. See [Temporary File Cleanup](#temporary-file-cleanup). |
| Audio file search order | Audio file search order | See below | The order used to find the audio files specified by a chart. See [Audio File Search Order](#audio-file-search-order). Changes apply from the next playback or recording. |

Enter a whole number in a `Network` field and press Enter or move to another field to confirm it. The up and down buttons adjust the value by 1. When the number field has keyboard focus, you can also use the Up and Down keys or the mouse wheel. If the input is invalid, the allowed range appears below the field and the last valid value stays in effect.

The default collection priority is GingerRush (ON), Konmai (OFF), URL1/URL2 (ON), BMS SEARCH (ON), and LR2IR Archive (ON). Changes to check boxes or priority order apply to downloads started afterward.

> [!CAUTION]
> Use 5 or fewer parallel tasks to reduce server load. A warning appears below the field if you set the automatic BMS collection concurrency to 6 or higher. LR2oraja Endless Dream and Ginger-Downloader both use a concurrency of 5. Keep the BMS SEARCH query interval at 600 milliseconds or more. A warning appears below the field if you set it below 600.

#### Startup Sort Cache Preparation

In `Advanced` → `Initialization`, use `Startup sort cache preparation` to choose how much sorting to prepare in advance for the regular library list after startup. The results are cached for use when you select a prepared column. The default is `Basic only`, and changes apply from the next application start.

Both ascending and descending orders are prepared. `Standard` includes every column in `Basic only`, and `All` includes every column in `Standard`, adding the columns shown below.

| Setting | Columns sorted in advance |
| --- | --- |
| None | No sorting is prepared in advance. |
| Basic only (default) | `TITLE`, `FOLDER`, `PATH`, `ARTIST`. |
| Standard | **In addition to Basic only:** `CLEAR`, `DJ LEVEL` / `RATE`, `BP`, `JUDGE` / `JUDGE%`, `NOTES`, `LONG`, `SCRATCH`, `MAINBPM`, `MINBPM`, `MAXBPM`, `SOFLAN`, `TOTAL`, `T/N`, `DURATION`, `DENSITY`, `PEAK`, `END`. |
| All | **In addition to Standard:** `GENRE`, `KEYS`, `TAG`, `MD5 HASH`, `SHA256 HASH`, `INSTL DST`, `INSTL DST TITLE`, `INSTL DST ARTIST`, `PLAYLIST`, `SCORE`, `COMBO`, `BP%`, `RANKING`, `RANK UPDATE`, `LEVEL`, `DIFFICULTY`, `FEATURE`. |

`DJ LEVEL` / `RATE` and `JUDGE` / `JUDGE%` are grouped because each pair uses the same sort order. Resource health columns `WAV`, `BGA`, and `MOVIE`, along with `ENCODING` and `WARNING`, are sorted when selected. Columns outside the prepared range, or all columns when `None` is selected, can still be sorted normally.

#### Temporary Folder Location

In `Advanced` → `Temporary folder`, use `Temporary folder location` to change where files downloaded from URLs are stored and archives are extracted. When the field is blank (the default), BeMusicSeeker uses the Windows temporary area, usually `%TEMP%` on the C drive. If you import many large packages, specify a folder on a drive with more free space.

Choose a folder with `Browse`, or type a path and press Enter or move to another field to save it. BeMusicSeeker creates a `BeMusicSeeker` folder under the folder you specify and keeps its temporary files there. Changes apply from the next application start. The location currently in use is shown in the same `Temporary folder` group.

Specifying a folder on the same drive as your BMS directories makes it faster to move extracted packages to their install destinations.

You can specify an existing folder that BeMusicSeeker can write to. Folders registered as BMS directories, and folders inside them, cannot be used. If a folder cannot be used, the reason appears below the field and the previous saved value stays in effect.

#### Temporary File Cleanup

In `Advanced` → `Temporary folder`, use `Clean up the temporary folder automatically` to choose whether packages temporarily extracted from archives or URLs stay in Pending.

| Setting | When you exit the app | `Remove from list` in Pending |
| --- | --- | --- |
| ON (default) | Deletes temporary files. Pending packages extracted there do not remain on the next startup. | Also deletes the temporary files. |
| OFF | Keeps temporary files. Pending packages are shown in Pending again on the next startup. | Removes the package from the list and keeps its temporary files. |

> [!CAUTION]
>
> - If you turn the setting back on, the remaining temporary files are deleted on the next startup. This includes pending packages, so install the ones you need first.
> - Files deleted with `Delete temporary files...` do not go to the Recycle Bin and cannot be restored. Files of packages pending in another `song.db` are also deleted.

While the setting is off, use `Delete temporary files...` to delete files you no longer need. Press `OK` in the confirmation to delete temporary files that are not in Pending and see the result. Files of pending packages are kept. Of the temporary files created since the app started, only those of packages removed with `Remove from list` can be deleted right away. You can delete the rest after the next startup.

#### Audio File Search Order

In `Advanced` → `Audio file search order`, change the order used to find the audio files specified by a chart. Files are tried from the top row, and the first one that loads is used. For example, if a chart specifies `kick.wav`, the `.ogg` row looks for `kick.ogg` in the same location.

The default order is `File name written in the chart`, `.ogg`, `.wav`, `.flac`, `.mp3`. Select a row and use the up and down buttons to move it. Press `Restore default order` to return to the default. Changes are saved automatically.

This affects both the internal player and [Recording](#recording), and [Audio comparison](#compare-wav-and-ogg) for duplicate audio uses the same order. Changes apply from the next playback or recording; the song currently playing does not change. mBMplay and custom external players are not affected.

### Right-click settings

![Right-click Settings](img/manual/en/settings-context.png)

Edit `Open web pages` and `Open with a program` entries shared by normal lists, playlists, and Play Log. Add or delete entries and change names, enabled states, and order.

#### Registering Web Pages

Specify an absolute HTTP/HTTPS URL template and target chart type: BMS, bmson, or both. Include at least one `{md5}` or `{sha256}` placeholder; placeholders are case-sensitive. Rows with an unknown format, such as unowned playlist entries and unresolved history from beatoraja or BMZ Player, can use entries for any target chart type. Rows with an unknown format that have both an MD5 and a SHA-256 therefore show both `BMS-IR` and `BMS-IR(bmson)`. LR2 history is treated as BMS. Entries are hidden for rows without a required hash. The ten default entries below are all ON.

| Order | Name | URL template | Target |
| --- | --- | --- | --- |
| 1 | BMS-IR | `https://bms-ir.org/new/song?songmd5={md5}&view=both` | BMS only |
| 2 | BMS-IR(bmson) | `https://bms-ir.org/new/song?sha256={sha256}&view=both` | bmson only |
| 3 | Mocha | `https://mocha-repository.info/songs/{sha256}` | BMS / bmson |
| 4 | MinIR | `https://www.gaftalk.com/minir/#/viewer/song/{sha256}/0` | BMS / bmson |
| 5 | rianIR | `https://rianir.link/ranking?sha256={sha256}` | BMS / bmson |
| 6 | STELLAVERSE IR | `https://ir.stellabms.xyz/charts/{md5}` | BMS / bmson |
| 7 | Kaleid IR | `https://kaleidir.com/charts/{sha256}` | BMS / bmson |
| 8 | BMZ IR | `https://bmz-player.hyrorre.workers.dev/charts/{sha256}` | BMS / bmson |
| 9 | STELLAVERSE | `https://stellabms.xyz/sha256/{sha256}` | BMS / bmson |
| 10 | Bokutachi | `https://boku.tachi.ac/charts/md5/{md5}` | BMS / bmson |

#### Registering Programs

Specify a name and executable, and include `{filePath}` in the arguments. The default argument is `{filePath}`. Choosing an executable fills a blank name from its filename.

Group arguments with double quotes, for example `--file="{filePath}"`. Chart paths containing spaces are passed as one argument. Single quotes are literal characters; `{filePath}` is the only supported placeholder. The working directory is the executable's folder. Program entries require a local chart; hash-only rows use web pages only.

Correct field errors before confirming the selected action. Disabled entries also need valid contents. Discarding the selected action restores its unconfirmed input. Reordering saves as soon as you do it. Delete saves only when you choose `OK` in the confirmation.

#### Restoring Defaults

`Open web pages` and `Open with a program` each have a `Restore defaults` button. Press it and choose `OK` in the confirmation to reset only that list to its defaults and save it. The other list does not change.

- `Open web pages`: Replaced with the ten entries in the table above.
- `Open with a program`: Becomes empty, because there are no default entries.

> [!CAUTION]
> Entries in the list you reset are lost, including any changes you made to the default entries. To keep them, do not use `Restore defaults`; register the entries you need with `Add` instead. If the saved right-click settings cannot be read, choosing `OK` in the confirmation for either `Restore defaults` button replaces both lists with their defaults and saves them.

## Startup / Reload / Progress Display

### Automatic Updates

![Automatic Update](img/manual/en/update-dialog.png)

When a newer version is found at startup, the automatic update dialog is shown. Pressing `Update` downloads the selected update package, verifies it, closes the app, and lets the updater replace the files. After the update completes, the app restarts automatically.

The dialog may offer both an app-only package and a package bundled with analyzed metadata. The app-only package updates only the application files. The metadata bundle also includes the latest analyzed metadata, making it easier to show metadata in playlists even for charts you do not currently have.

You can press `Update` before startup initialization finishes. The download starts immediately, and the status bar shows `Downloading update` with the amount received. If the download finishes first, the status bar shows `Update downloaded; waiting for startup to finish`, and the update proceeds after initialization and the startup notices are done. While data keeps arriving, the download does not time out even on a slow connection.

Use the cancel button in the status bar to cancel the update. Closing the app during the download or while it waits for startup also cancels the update and exits. A canceled update is offered again the next time you start the app.

> [!CAUTION]
> After file replacement has started, do not force-close the app or the updater until the update finishes.

If automatic update fails, or if you prefer to inspect the release manually, press `Release Page` to open the GitHub release page, download the ZIP, and overwrite the files.

### Progress Display

The status bar shows startup progress such as settings and file checks, chart loading, and preparation for install-destination estimation. Chart information completion and playlist, score, and maintenance loading may continue after the application becomes usable.

When you reload the library, the status bar shows the current task. Here it is checking and parsing changes to chart files.

![Status bar showing “Reload file differences” at step 4 of 7](img/manual/en/progress.png)

During chart viewer registration, one status bar row shows the current stage (copying, checking registration, or uploading), how many charts have been processed, and the total for that stage. Registration continues when you switch screens. You can start another registration after the current one finishes. To stop it, click the cancel button on that row. An upload that has already started waits for its response and records the result.

### Operations That Cannot Run Together

Operations that change the library or playlists cannot run at the same time. While a process in the left column is running, the operations in the right column cannot start.

| Running process | Operations that cannot start |
| --- | --- |
| Loading right after startup and chart information completion, library reload, re-running initialization | Deleting, moving, or renaming chart folders, duplicate cleanup, installation, starting a preview, and confirming settings that require library processing, such as BMS directories |
| Destination estimation and installation after import | Additional imports, changes to pending packages, starting a preview |
| Copying charts for the chart viewer | Installing, moving, or deleting charts, and previews that require placing files temporarily |
| Full LR2 synchronization | Starting a preview, confirming settings that require library processing |
| Saving, synchronizing, or importing playlists | Saving, synchronizing, or importing other playlists, editing or deleting playlists |

An operation that cannot start is not performed, and "Another library operation is in progress." is shown. The operation is not queued. Your input is kept, so check the [progress display](#progress-display) and run the operation again after the process finishes.

Browsing, searching, sorting, and selecting in lists, and changing settings unrelated to the running process, remain available. While charts are being copied for the chart viewer, you can preview and skip between charts that play from their existing folders. Once copying finishes and registration moves on to checking or uploading, you can install, move, or delete charts.

### Library Reload

`Reload` from the library context menu reflects additions, removals, and updates in your owned files. It does not rebuild the entire DB or reload scores.

Use it in cases such as these:

- You added files to a BMS folder
- You deleted files from a BMS folder
- You added or removed BMS root folders
- You moved or renamed a BMS folder outside the app

If a registered folder is unavailable, see [A Registered Folder Is Unavailable](#a-registered-folder-is-unavailable).

### Re-run Initialization

`Reinitialize` reloads library state from the database and files. Use it after editing the database with an external tool, for example. Use [Library Reload](#library-reload) for ordinary file additions and removals.

### Playlist Reload

Reloading playlists re-fetches external difficulty tables and playlist definitions.

Reloading the playlist tree root targets playlists for which external sync is enabled.
Reloading an individual playlist, or reloading from a selection in the summary, targets the selected playlists regardless of their external sync flag.

Reload failures are summarized in the playlist summary `STATUS` column and in the log.

## Screen Layout

![Navigation tree and library list in the main window](img/manual/en/overview.png)

The main screen consists of the left sidebar and the list area on the right.

The left sidebar contains trees for the library, playlists, install, maintenance, and so on. The list on the right displays the chart list, playlist detail, playlist summary, pending packages, or maintenance results depending on the selected screen.

Column widths, shown/hidden state, and display order are saved per screen. You can change visible columns from the header context menu. Column order and width can be adjusted by dragging with the mouse.

## Library List

In the library list, you can search, play, and organize registered charts.

**It has a powerful search syntax. See the [Keyword Search Syntax Guide](keyword-search-syntax-guide.md).**
You can use field specifiers such as `title:`, `artist:`, `playlist:`, and `rate:`, as well as exclusion search, OR, regular expressions, and numeric range searches. Cells with background colors in columns such as `TOTAL` and `DIFFICULTY` indicate that the value was undefined. They can be searched with terms such as `total:undef`.

![Library search example](img/manual/en/library-search.png)

Click a column header to sort. Many columns can be displayed, including `TITLE`, `ARTIST`, `PATH`, `LEVEL`, and `CLEAR`. Column visibility and order can be changed from the header context menu.

For both BMS and bmson charts, BeMusicSeeker matches LR2 scores by MD5 and beatoraja and BMZ Player scores by SHA-256. Playlist details, score searches, and sorting use the same results.

To show BP as a percentage of the displayed note count, right-click a column header in the chart list or playlist details and select `BP%`. Its default position is immediately to the right of `BP`. For example, 3 BP on a chart with 80 notes displays as `3.75%`. The cell is blank when BP is unrecorded or the note count is missing or zero.

BMZ Player shows the bests for normal song selection under the profile’s scoring rules and the chart’s long-note mode. DOUBLE OFF and FLIP share bests. BATTLE has separate records. The best clear lamp, highest EX score, lowest BP, and longest combo can each come from a different play, including an imported best. A lamp-only record leaves the numeric fields blank. A recorded EX score or BP of zero appears as `0`.

### Viewing LR2IR Rankings

Select LR2 as the score source, then go to `Advanced settings` → `LR2 integration` and turn on `Update LR2IR ranking cache on startup`. If LR2’s `Ir` folder is present, BeMusicSeeker loads saved rankings and any new or updated cache files for the selected LR2 player after startup.

Right-click a column header in the library list or playlist details and check `RANKING` and `RANKING UPDATE`. A `RANKING` of `2/100` means 2nd out of 100 participants. If a cached ranking has no entry for the player, `RANKING` is blank and `RANK UPDATE` shows the date of that ranking.

Clear lamps, scores, and other personal results come from the selected local score database. A ranking can appear even when the local database has no score for the chart.

### Selecting and Editing Rows

Click for one row, `Ctrl + click` to toggle individual rows, `Shift + click` for a range, and `Ctrl + A` for all rows. Use Up / Down to move between rows and `Shift + Up / Down` to extend the range. The arrow keys move the selected cell.

Press F2 or type to start editing the current editable cell.

When a URL column is narrow, click its icon to retrieve the linked content. Widen the column to display the URL as text; editable cells support another click, F2, or typing to edit, just like other cells.

### Copy Operations

In lists such as the library, playlist detail, and install / pending views, you can copy displayed content from the keyboard.

- `Ctrl + C`: Copies the display value of the currently focused cell. For some columns, such as URL columns, the actual URL that will be opened is copied instead of the shortened on-screen display.
- `Ctrl + Shift + C`: Copies the selected rows in TSV format. When multiple rows are selected, the selected rows are copied together as tab-delimited text. This is useful when pasting into a spreadsheet or text editor for inspection.

### Context Menu

![Library context menu](img/manual/en/library-context.png)

Right-clicking a chart row or playlist row opens operations for the selected row. The items shown vary depending on the current screen and selected row type, such as the normal library, playlist detail, unowned charts, pending, new, or maintenance screens.

#### Opening External Pages and Programs

- `Open web pages`: Enabled items from `Settings > Right-click settings` are shown in their configured order. See [Registering Web Pages](#registering-web-pages) for the default entries. Rows with a known format, such as charts you own, show only entries whose target chart type matches. Each entry is hidden when its URL template requires a missing MD5 or SHA-256.
- `Open main URL in browser` / `Open diff URL in browser`: Opens the main URL / diff URL obtained from a playlist or URL completion in a browser. When multiple rows are selected, these actions are shown as `Import selected main URLs` / `Import selected diff URLs`; after confirmation, only URLs that can be downloaded as supported files are passed to install processing. URLs that need to open in a browser are skipped without opening them, and progress is shown in the status bar.
- `Automatically collect selected charts`: Finds charts you do not own in the playlist selection and installs main packages and additional charts. See [Automatically Collecting Charts](#automatically-collecting-charts).
- `Base candidates`: Appears on unowned rows in playlist detail when main-folder candidates exist. Choosing a candidate folder opens it in Explorer. See [Checking Base Candidates](#checking-base-candidates).
- `Open in Explorer`: Opens the folder containing the chart file in Explorer.
- `Open install destination`: Opens the folder recorded as `INSTL DST` or as the install destination.
- `Open with default app`: Opens the chart file using the OS file association.
- `Open with a program`: Runs a program configured in `Settings > Right-click settings` for a locally resolved chart.
- `Open text file`: Opens document candidates such as readme files in the same folder from a submenu.
- `Open in chart viewer` / `Register chart with the chart viewer`: Shows BMS charts in the chart viewer. With one row selected, the menu shows `Open in chart viewer`. If the chart still needs registration, the app registers it before opening the viewer. A privately registered chart opens with its visibility intact. Charts you do not own and charts whose file cannot be found are opened by MD5. With two or more rows selected, the menu shows `Register chart with the chart viewer` and registers only BMS charts whose files exist, without opening the viewer. The item is hidden when there is no applicable chart. You can cancel registration from the [progress display](#progress-display). If the viewer refuses to register a file because it is too large or is not recognized as BMS, the warning shows the reason. If you tried to open a single chart, the viewer stays closed.

#### Checking Encoding and File State

- `Chart properties`: Check the [resource details](#checking-chart-properties) in a read-only window.
- `Fix character encoding`: Specifies the character encoding from options such as Japanese Shift_JIS, UTF-8, Korean KS_C_5601, Simplified Chinese GB2312, and Traditional Chinese Big5. Resource names in the chart are read again using the same encoding, and chart health is updated. `Mark as fixed` treats the current estimated result as confirmed. `Redetect character encoding` discards the specified encoding and the fixed state, and runs the same automatic detection as when the chart was first read. None of these change the ignore choice. Progress is shown while they run, and they can be canceled.
- `Resource scan`: `Rescan` checks the resources of the selected charts again and updates the health information shown in places such as the resource shortage check screen. It does not change the character encoding, title, or ignore choice. `Rescan all charts` targets all charts in the library. Both show progress and can be canceled. `Add to ignore list` / `Remove from ignore list` are settings used to exclude or include charts in displays such as the resource shortage check. Rescanning a chart or saving the same chart content again preserves the ignore choice. A change to the chart content clears it.

#### Installation and Destination Correction

- `Install` -> `Estimate install destination`: Estimates the install destination for pending charts.
- `Install` -> `Set first candidate as INSTL DST`: Sets the first destination candidate for all selected charts at once.
- `Install` -> `Install to estimated install destination`: Installs to `INSTL DST`.
- `Install` -> `Install as new`: Treats the package as an ordinary new install without using the estimated destination.
- `Install` -> `Clear install destination`: Clears `INSTL DST`, estimated-destination display, estimation warnings, and candidates.

> [!CAUTION]
> Reinstallation moves only the target chart files, leaving bundled resources and sibling files in place. Playback requires the necessary audio and other resources at the destination, so check those resources before proceeding.

- Run `Correct install destination` → `Estimate reinstall destination`, check the estimated destination, then use `Reinstall to estimated install destination` to move the target charts there. For charts that still have candidates to choose from, `Set first candidate as INSTL DST` sets the first candidate for all selected charts at once. `Clear reinstall destination` clears the candidates.

#### Moving, Deleting, and Converting Files

> [!CAUTION]
> Moving, deleting, and renaming affect actual files. `Move to` moves the entire folder, including unselected sibling charts, audio, and images. Check the target paths and keep copies of files you want to preserve. Depending on your choice in the confirmation dialog, `Delete file` can delete an entire folder, including audio and images. Files deleted with `Delete permanently` do not go to the Recycle Bin and cannot be restored.

- `Move to`: Moves the entire folder containing each selected chart to a registered BMS directory or a folder inside it. Hover over a folder or press `→` to see its subfolders. Click a folder or press `Enter` to select it, then confirm the destination. You can select a root or any intermediate folder, or use `Choose a folder…` at the top of the menu.
  Empty folders are valid destinations. Folders that directly contain a chart in your library and their descendants are excluded. You can still select a registered root itself if it contains charts. The check uses the library’s current chart list. Destination paths through junctions or symbolic links are unavailable.
- `Remove entry`: In playlist detail, removes the selected row from the playlist.
- `Delete file`: Lets you choose `Rename to invalid extension (*.bmx/*.pmx)`, `Move to Recycle bin`, or `Delete permanently`. For the deletion steps, see [Deleting Chart Files](#deleting-chart-files).
- `Automatic folder renaming`: Renames the selected chart's folder according to the folder-name format in settings.
- `Convert to audio file`: Outputs BMS / bmson chart playback as an audio file according to the recording settings in the settings dialog.

Edit a chart’s `FOLDER` cell to rename its folder. Confirming the original name, including after changing it and changing it back, leaves the folder unchanged.

With LR2 integration enabled, renaming or moving a folder also updates external custom folders beneath it to their new locations. When deleting or disabling charts leaves `folderinfo.txt` or custom folders in place, the LR2 folder hierarchy they require is retained.

#### Deleting Chart Files

> [!CAUTION]
> Files deleted with `Delete permanently` do not go to the Recycle Bin and cannot be restored. Deleting a whole folder deletes everything in it, including audio and images, not just the charts. Keep copies of any files you need before deleting.

1. Select the charts to delete, then choose how to delete them under `Delete file` in the context menu.

   | Method | Behavior |
   | --- | --- |
   | `Move to Recycle bin` | Deleted files are moved to the Recycle Bin. |
   | `Delete permanently` | Files are deleted without using the Recycle Bin. This can be faster when you delete a large number of charts. |

2. In the confirmation dialog, check the number of charts and the list of folders that can be deleted entirely.
3. Use `Delete the whole folder when it would have no charts left` to choose how folders are handled. When it is on, folders whose library charts are all selected are deleted together with their audio and images. When it is off, only the selected charts are deleted. It starts on for `Move to Recycle bin` and off for `Delete permanently`.
4. Press `OK` to start deleting. If a folder to be deleted entirely contains a registered BMS directory, that directory is also unregistered, so each such folder is confirmed separately. Choose `No` to delete only the selected charts in that folder.

Folders that contain the last BMS directory or the current install destination cannot be deleted entirely. They appear in a separate list in the confirmation dialog. To delete only the selected charts in them, turn off the option in step 3.

For pending charts, the confirmation dialog shows only the number of charts and the option.

While deletion is running, the bottom of the window shows the number of processed charts and the current target. To stop a large deletion partway, press the cancel button on the same row. Deletion stops after the current item, and only the charts deleted so far are removed from the list.

#### Removing List Items and Parse Records

- `Remove from list`: Removes the target from the new / pending / installed package display. Distinguish this from operations that delete actual files.
- `Remove metadata parse failure record`: Shown on the parse errors screen. Deletes the saved parse failure record and returns the item to the set of files to be parsed again.

In playlist detail for unowned charts, configured `Open web pages` entries, `Open main URL in browser`, `Open diff URL in browser`, `Automatically collect selected charts`, `Open in chart viewer`, and `Remove entry` remain available where their row capabilities allow them. Hash-based actions, such as web pages and external APIs, require the corresponding MD5 or SHA-256. Main and additional-chart URL actions require a valid URL; `Remove entry` requires no hash.

#### Rename to Invalid Extension

Rename BMS-family charts to `.bmx` and PMS-family charts to `.pmx` so they are no longer loaded as normal charts. Use this to exclude zero-note charts or mistakenly registered files.

> [!CAUTION]
> If an identical file already exists at the destination or a numbered candidate name, the original chart is deleted as a duplicate. Keep a copy first if you need the original.

Choose `Delete file` → `Rename to invalid extension (*.bmx/*.pmx)`. If a same-name file has different contents, or a same-name folder exists, an available numbered name such as `name(1).bmx` is used. Processed charts are removed from the library list or pending package.

### Checking Chart Properties

![Resource information in chart properties](img/manual/en/chart-properties.png)

Select one chart with a local file and choose `Chart properties` from the list context menu. Charts inside pending packages are supported too. The chart is read from its original file; resources are checked against the configured installation destination, or the first candidate if unset, or the current location if neither exists. Bundled resources that would be installed are included for destinations and candidates. Multiple selections and unowned charts are unavailable.

The window shows the title, artist, chart path, resource verification basis and verification path, with three categories:

- `Resource issues`: Check missing resources and invalid paths with the original text and a short reason. BMS entries appear in source order with line numbers. Later auxiliary-image definitions are also checked; healthy images and empty specifications are omitted.
- `Unused resource definitions`: #WAV and #BMP definitions not referenced for sound or display in this chart, with their original text and classification reason. Another definition number or chart may use the same file.
- `Undefined reference numbers`: Definition numbers referenced by the chart without a corresponding #WAV or #BMP definition, such as silent notes. `#WAV01` and `#BMP01` are listed separately.

CP932 diagnostics for LR2 are attached to the same definition when they use the normal interpretation. When the interpretation differs, the original text and line position appear under `Issues when interpreted as CP932`. The same specification may appear alongside its normal interpretation.

For BMSON, the window lists unused audio channels and `bga_header` definitions, and BGA reference numbers with no matching definition. Audio and auxiliary images use their native field names, such as `sound_channels` and `info.back_image`.

Select text in values or lists and use Ctrl+A to select all and Ctrl+C to copy. Results are read when the window opens. If reading or analysis fails, a message appears below the chart path. To check again, close the window with the title-bar close button or Esc and reopen it. You can close it while reading or after a failure.

### Tree Context Menu

The left sidebar tree also has context menus depending on location.

Library:

- Library root: You can run `Reload` and `Reinitialize`.
- Library folder: You can run `Reload`, `Reinitialize`, `Open in Explorer` and `Batch rename folders`.
  - `Batch rename folders` may take quite a long time depending on the size of the root folder, so **normally it is recommended to narrow candidates with search and then run it from the context menu for the selected range.**

Playlists:

- Playlist root: You can run `Create new`, `Import playlists`, and `Reload`. The import window lets you select multiple tables from the table list, built-in tables, URLs, or files.
- Playlist body: You can run `Reload`, `Open page`, `Override Level`, `Create new folder`, `Export`, `Remove playlist`, and `Properties`. For details on each item, see [Playlist Detail](#playlist-detail).
- Folder in playlist: You can run `Remove folder` and `Rename folder`.
- Playlist summary row: You can run `Reload`, `Open page`, `Apply current order to BMT SORT`, `Move to top of BMT SORT`, `Move to bottom of BMT SORT`, `Bulk edit...`, `Properties`, and `Remove playlist`. Reloading multiple selected rows in the summary targets the selected playlists regardless of their external sync flag.

Install:

- `New` root: `Clear all` empties the new package display.
- `Pending` root: You can run `Clear all` and `Advanced features`. For advanced features, see [Advanced Features](#advanced-features).
- Pending package: You can run `Open in Explorer`, `Open install destination`, the `Install` submenu, and `Remove from list`. The `Install` submenu contains `Estimate install destination`, `Install to estimated install destination`, `Install as new`, and `Clear install destination`.
- Installed package: You can run `Open in Explorer` and `Remove from list`.

Maintenance:

- `Search zero-note charts`: You can run `Check zero-note notation`.
- Folder under `Duplicate file check`: You can run `Open in Explorer` and `Merge to`. For duplicate folder merge, see [Merge Duplicate Folders](#merge-duplicate-folders).

From the column-header context menu, you can toggle visible columns or reset column settings to their defaults. The playlist summary also has its own column display menu and column reset command.

### Other Popup Menus

Some menus are opened from buttons at the top of the screen rather than by right-clicking.

- Playback control menu: See [Playback Panel Controls](#playback-panel-controls).
- Mode filter: Switches display targets for `5KEYS`, `7KEYS`, `9KEYS`, `10KEYS`, `14KEYS`, `24KEYS`, and `48KEYS`.
- Playlist summary ownership filter: Switches between `All`, `OWNED=100%`, and `OWNED<100%`.

## Search

### Keywords and Search Conditions

Enter text in the search box at the upper right to filter the list.

Normal search is case-insensitive, and multiple words are treated as an AND search.

```text
alpha artist
```

For more precise searching, use field specifiers.

```text
title:Satellite
artist:xi
level:12
rate:>=0.8
playlist:"Satellite Sub"
```

`RATE` is displayed as a percentage. Numeric searches and regular expressions in the chart list and playlist detail use 0 to 1: `rate:>=0.8` matches 80% or higher, and `rate:re:^0[.]8$` matches 80%. The `WAV`, `BGA`, and `MOVIE` columns can be searched the same way with `wav:` / `bga:` / `movie:` on the 0 to 1 scale: `wav:<1` matches charts with missing audio files, and `bga:undefined` matches charts whose column shows `-`.

### Completion, History, and Favorites

![Suggestions, history, and favorites in the search field](img/manual/en/search-suggestions.png)

Choose search fields, playlist names, and values from the search-box suggestions. Select with Up / Down and apply with Enter or Tab. BeMusicSeeker saves the 20 most recent searches when you exit. Deleting a history entry saves the removal immediately. You can also add a search to favorites from its history row. There is no limit on the number of favorites.
For detailed syntax, see the [Keyword Search Syntax Guide](keyword-search-syntax-guide.md).

## Playback / Recording

### Playing Charts

Double-click a chart or select it and press Enter to start playback. Choose the player in [Playback settings](#playback). The internal player automatically plays BMS, BME, BML, PMS, and bmson charts (versions `1.0.0` and legacy `0.21`). Empty-hit and mine sounds are silent. Note progress and combo counts are preview statistics.

With mBMplay, Play opens the selected chart. Click Previous or Next once to open the previous or next chart in the list. Stop closes mBMplay. Use the mBMplay window to seek or adjust the volume. With a custom external player, use that player’s controls after opening the chart.

### Playback Panel Controls

The control strip shows the buttons available for the current player. In the internal player you can play or pause, stop, skip to the previous or next chart, and hold rewind or fast-forward. The seek bar appears when you play a chart. Click it to move to a position. Dragging during playback pauses the audio. Playback resumes from the new position when you release the mouse button or move the pointer outside the bar.

Click **Player settings** (the wrench with a down arrow) to adjust the volume, toggle playback statistics with `Info`, or change how the player moves through the list. In the internal player, the **Chart viewer**, **Play options**, and **Skin** settings follow below. The menu opens below the button. If there is too little room, it tries the space above, then to the right, then to the left. Click a slider to focus it, then turn the mouse wheel to move it one step at a time. The menu stays open while you make changes. Click the same button again, click outside the menu, or press Esc to close it. The gear beside it opens application settings.

| Playback mode | Behavior |
| --- | --- |
| REPEAT | Wrap from the end of the list to the beginning. Combined with SINGLE PLAY, repeat the same chart. |
| FOLDER SKIP | When moving between tracks, skip adjacent charts in the same actual folder. Use it to avoid playing another chart of the same work immediately afterward. |
| SINGLE PLAY | Stop when the chart finishes. Manual previous / next controls remain available. |

The built-in player normally advances to the next playable chart when a chart finishes. Use search and sorting to choose the charts and order you want to hear.

### Adjusting Key Sounds, BGM, Speed, and Pitch

Open **Player settings** in the internal player to change the master volume or adjust the balance between sounds assigned to playable notes and the background music. For example, set BGM to 0% to hear the key sounds alone. The player remembers all three levels when you restart the app.

To hear a fast passage at its original pitch, leave **Link speed and pitch** off (the default) and lower SPEED. At 0.50× the chart, BGA, and audio play at half speed, and at 2.00× they play at double speed. Adjust PITCH on its own to transpose the music in one-semitone steps, up to 12 semitones in either direction, at the same speed.

Turn on **Link speed and pitch** to change both together, as on a record player. The pitch first adjusts to the current speed. From then on, changing either control adjusts the other. At 0.50×, for example, the music plays one octave lower. Turning the link off keeps both values, and both carry over to the next song. The app remembers whether the link is on. Restarting resets speed to 1.00× and pitch to 0 semitones.

The current, minimum, and maximum BPM shown in the playback panel’s `Info` display follow the playback speed. For example, a 160 BPM passage shows 120 BPM at 0.75×. The BPM marker alongside the chart still reads 160.

![Player settings with BGM at 0 percent, speed at 0.75×, pitch at 0, and Link speed and pitch off](img/manual/en/playback-audio-settings.png)

### Viewing the Chart and BGA

Start a chart in the internal player. If the panel is compact, expand it with **Show / hide player panel**. The chart appears on the left and the BGA (background images or video) on the right. The compact panel shows the artwork and seek bar, leaving more room for the list.

**Expanded panel view** chooses whether the expanded panel shows the chart or only the artwork and song title. Each click of the **Expanded panel view** button on the control bar switches between **BMS player** (default) and **Sound only**. You can choose the same setting under [Playback](#playback) in the settings. Use **Sound only** to listen without drawing the chart.

By default, the panel opens when playback starts in the internal player and closes when playback ends. To disable this behavior, turn off **Open and close the panel automatically** under [Playback](#playback) in the settings. Pausing or moving to the next song does not close it. If you open or close the panel yourself during playback, it is not opened or closed automatically until that playback ends.

![Aurora Signal paused in measure 004, with the beat grid, BGA, and loop range on the note density bar](img/manual/en/playback-panel.png)

In the seven-key chart above, red notes on the far left are scratches. Gray and blue notes are keys. A vertical bar marks a long note (LN), with a cap at the end for CN and HCN notes. On 24- and 48-key charts, blue wheel notes indicate an upward turn and red ones a downward turn.

Open **Player settings**, then choose a view under **Chart viewer → View**. You can switch views at the same position while playing or paused.

| View | What it shows |
| --- | --- |
| Play (default) | See how BPM, STOP, SCROLL, and SPEED affect note movement. Shorten **Note time** under **Play options** to make notes move faster. At the reference BPM with SCROLL and SPEED both at 1, a note takes the same time to reach the judgment line even if you change playback speed. |
| Time axis | Set the distance for one second of playback. At half speed, the gap between the same two notes doubles. This view also shows the time between hits across a STOP. |
| Beat axis | Set the distance per beat and read the notes against a grid of beats and sixteenth notes. Beat spacing stays the same across BPM and speed changes. |

For **Reference BPM** under **Play options**, choose MAIN (main BPM), START (initial), MAX (fastest), MIN (slowest), or OFF(150). For example, choose MAX to make the fastest passage easier to follow. OFF(150) uses BPM 150 as the reference regardless of the chart, so notes move faster in charts with a higher BPM. If a chart combines an extremely high BPM with STOPs and its notes appear stacked near the judgment line, choose OFF(150).

Choose **Draw style** in **Player settings** on the panel or in the application’s [Playback settings](#playback). For a BMS chart playing with Standard chart parsing, you can switch styles even while paused. The **Play** view and the speed lines on the density seek bar update immediately. The notes on the **Time axis** and **Beat axis**, playback timing, and audio stay the same. Your choice is saved but does not apply to LR2-style chart parsing, bmson, or unsupported charts. You can also choose a style before starting playback.

| Draw style | SCROLL and SPEED |
| --- | --- |
| Standard (default) | Uses the original SCROLL positions and applies SPEED, including zero and negative values. |
| OpenLR2-style | Uses the original SCROLL positions and ignores SPEED. |
| BMZ-style | Aligns SCROLL positions to BMZ Player's increments and uses only positive SPEED values. |

![Player settings with View, Chart parsing, and Draw style, plus Lane height, Cover, and Lift under Skin](img/manual/en/playback-viewer-settings.png)

**BGA** is on by default. The chart and BGA are centered together in the panel. Use **Position** to place the BGA to the right (default) or left of the chart, and choose square (default) or 16:9 under **Aspect**. Increase **Outer background transparency** to reveal the panel artwork in the margins. Turning BGA off centers the chart on its own. Each BGA layer keeps its aspect ratio. Seeking shows the image at the new position, and pausing freezes video at the current frame. The player skips the video's own audio track. If a background asset cannot be displayed, the chart and audio continue.

### Changing the Key Order

Use **Play side** to put the scratch of a five- or seven-key single-play chart on the left (1P) or right (2P) of the keys. On 24-key single-play charts, the same setting moves both wheel directions together. While a double-play chart is playing, the same field becomes **DP FLIP**. In double play, scratches and wheels stay at the outer edges. DP FLIP swaps only the left and right parts, including their scratches or wheels. Each side of the screen keeps its own key arrangement.

Under **Play options**, **Layout** applies to single play and the left side of double play; **DP right** applies to the right side of double play. Before you choose a chart, you can set both sides for seven keys. During single play, you can set **DP right** for the same key count as the left side. On 24- and 48-key charts, **DP right** appears below **Layout**.

| Layout | Order |
| --- | --- |
| Normal (default) / MIRROR | Show the original order or its mirror image. |
| RANDOM | Shuffle all keys. |
| R-RANDOM | Keep the key order but shift it, and optionally reverse it. With seven keys per side, choose one of 12 orders from the list. |
| RANDOM(2356) | With seven keys per side, shuffle the original white keys (1, 3, 5, 7) into lanes 2, 3, 5, and 6 and the original black keys (2, 4, 6) into lanes 1, 4, and 7. |
| SPLIT(1P) / SPLIT(2P) | With seven keys per side, shuffle the original black keys into the three left lanes and the white keys into the four right lanes. SPLIT(2P) puts the white keys in the four left lanes and the black keys in the three right lanes. Use the black-key and white-key lists to choose each order. |
| Enter key order | Reorder the numbered tiles or type the sequence. |

The numbers on the tiles are the original key numbers. On five- and seven-key charts other than PMS, black keys are blue and white keys are gray. RANDOM(2356) and SPLIT work only with seven keys per side; other key counts use the normal order.

RANDOM, R-RANDOM, RANDOM(2356), and SPLIT keep a separate order for each side and key count until you close the app. Changing songs, seeking, or using an A–B loop does not reshuffle the keys. Even before you choose a chart, you can reshuffle just that side and key count, or pick an order from the R-RANDOM or SPLIT lists. The shuffle button appears only when you can use it. Switching to another layout discards the random orders for all key counts on that side only.

**Enter key order** saves the order for each side and key count, even after you close the app. When you switch to it, you start with the order used by the chart on that side. If the chart has no keys on that side, or no chart is playing, you start with the random order shown there, if any. Otherwise you get your previously saved sequence, for example when switching from Normal or MIRROR before choosing a chart or on **DP right** during single play.

- **Mouse:** Drag a numbered tile. Dropping it inserts it at that position and applies the new order. Press Esc before dropping to restore the original order.
- **Keyboard:** Select a tile with the Left or Right arrow. Press Ctrl + Left or Ctrl + Right to move it one place, or Ctrl + Home or Ctrl + End to move it to the first or last position. Each move takes effect immediately.
- **Sequence:** Type the original key numbers in the order you want from left to right. Press Enter or leave the field to apply the order. For example, `1357246` places the original second key in the fifth lane on a seven-key chart. For 24 keys, the field is below the tiles; separate the numbers with spaces or commas.

### Adjusting the Chart Skin and Hit Effects

In **Player settings**, the last row of **Play options** shows **Note time** for the current view. Each view keeps its own speed, shared by all skins. Use the arrows beside a number or type a value and press Enter or move to another field to apply it.

- In **Play**, set how many milliseconds a note takes to travel from the top of the visible lanes to the judgment line. If you use a cover, the visible lanes start at its lower edge. **Green number** beside it shows the same time as an integer (milliseconds × 3/5). Enter either value and the other follows. For example, a green number of 300 equals 500 ms.
- For **Time axis**, set the distance in DIP per second of playback. For **Beat axis**, set the distance in DIP per beat.

Under **Skin**, adjust the appearance of 5KEYS, 7KEYS, 9KEYS, 10KEYS, 14KEYS, 24KEYS, and 48KEYS separately. The editor starts on 7KEYS and switches to the matching skin whenever a chart starts playing. Five-lane PMS charts use 9KEYS but keep their five lanes.

You can select a different skin to edit while playing or paused. For example, changing the 14KEYS lane width while playing a seven-key chart leaves the current chart untouched. **Reset selected skin** restores only that skin. It keeps your draw style, speeds, key arrangements, BGA, seek bar, and other skins.

- In the **Play** view of a BMS chart, **Cover (%)** hides part of the lanes from the top down toward the judgment line. Set it from 0 to 100.0% in steps of 0.1%. At 0% (default) there is no cover; at 50% it covers half the distance to the judgment line. Note travel adjusts to the visible height. At 100%, the judgment line and notes are hidden, but side annotations, hit explosions, judgments, and combo remain visible. Cover does not apply to Time axis, Beat axis, or bmson.
- Use **Cover** next to **Notes** to choose the **Default** panel, **Solid (gray)**, or **Solid (black)**. For 9KEYS, only the black **Default** cover is available.
- **Lift** raises the lanes from the bottom of the view. In **Play** view, all modes except 9KEYS have a white border on the sides and just below the judgment line. With a lane height of 321 DIP, a lift of 80 DIP, and a 2 DIP border, the bottom of the judgment line sits 239 DIP from the top. If the panel gets too small, the viewer leaves at least one pixel above the line and restores the full lift when space permits.
- **Bar opacity** defaults to 50%. Set it to 0% to hide measure lines without hiding measure numbers, beat grid lines, or event markers. Setting **Lane shade** or **Divider shade** to 0% makes the corresponding areas black. Divider widths, the white border, and the center line on 48-key charts stay the same.
- White keys, black keys, and scratches or wheels have separate width settings. On 10- and 14-key charts, use **DP gap** to adjust the gap between the two sides (42 DIP by default). In 9KEYS, **Lower width** controls odd-numbered lanes from the left (36 DIP by default) and **Upper width** controls even-numbered lanes (30 DIP).

The **Notes** list changes with the selected skin. You can also adjust note width and thickness. Thickness defaults to 10 DIP for 9KEYS and 6 DIP for the other skins.

| Part | Choices |
| --- | --- |
| Notes (except 9KEYS) | Default is the initial style. Simple, Pastel, and Light are also available. |
| Notes (9KEYS) | POP (animation on) is the default. POP (animation off) keeps the eyes and size fixed. PMS-beat stays still, while PMS-beat (beat pulse) expands on the beat. For both POP and PMS-beat, read the hit at the center of the note. Simple(PMS) and four “(beat)” styles are also available. |
| Hit explosion | Choose ninth (default) or Original. |
| LN bomb | Smog-Star (default) appears while a long note is held. Choose None to turn it off. The regular hit explosion appears at the end of the long note. |
| Judgment text | 9KEYS uses its own Default style (COOL!!). For other skins, choose Original, Tricolor (default), or Default. The “Not glow” versions keep the style static. |

In **Play**, judgments and combos are on by default. The glow above the line pulses on each beat and is on by default except in 9KEYS. In 9KEYS, **Pulse judgment line** controls the line itself separately. Note animations work independently of both settings and also appear in Time axis and Beat axis.

On keyboard charts, judgments and combos appear at the center of each play area. On PMS charts, COOL!! appears over each button group hit (left, middle, or right). The combo for the whole chart appears below the most recently hit group.

You can adjust the explosion diameter, key beam length, and the vertical position and scale of the judgment and combo. **Bomb** controls both the hit explosion and the LN bomb. **Key beam**, **Highlight held LN**, and **Judgment text** have separate switches. Playback speed doesn’t change how long regular explosions or judgments are visible, or how fast Smog-Star loops.

In 9KEYS, turn on both **Key beam** and **LN key beam** to show beams for LN, CN, and HCN notes. **LN key beam** is off by default.

Toggle measure numbers, BPM changes, SCROLL changes, STOP markers, and invisible notes individually. Each skin stores its own annotations and effects.

![The Play view with the judgment line raised using Lift. The hit explosions, key beams, judgment, and combo are visible.](img/manual/en/playback-hit-effects.png)

### Finding and Looping a Dense Passage

1. Under **Player settings → Chart viewer → Seek bar**, choose **With note density** (the default). Taller bars mean more notes in that second. Blue represents keys and red represents scratches or wheels. The vertical red line marks the current position. In either panel size, click or drag anywhere from the left edge to the right edge of the graph to seek.
2. Pause near a peak. Use **Previous measure** and **Next measure** in **Player settings** to move to a measure line and inspect the notes while paused. From the middle of a measure, **Previous measure** takes you to the start of that measure.
3. Seek to the start of the passage and click **Set A**, then seek to its end and click **Set B**. When A comes before B, turn on **Loop A–B**. The seek bar shows the endpoints and range. During playback, the player returns to A each time it reaches B.

The loop works independently of the list's REPEAT and SINGLE PLAY options. Seeking outside the range turns looping off and keeps the markers. Stopping playback or starting a new chart, including restarting the same chart, clears both endpoints.

On charts with speed changes, turn on **Speed lines** to show the effective speed of each section. For BMS charts using Standard chart parsing, the lines use your draw style's SCROLL and SPEED rules. LR2-style chart parsing ignores SCROLL and SPEED. Speed is zero during a positive STOP.

Zero and negative speeds appear in magenta at the bottom. The graph shows positive speeds on a logarithmic scale from one eighth to eight times the main BPM. Speeds below this range appear at the bottom, and speeds above it appear at the top. A speed matching the main BPM appears in green at the center, even if it is the lowest or highest. Otherwise, blue marks the chart’s lowest positive speed, red its highest positive speed, and yellow all others. If the lowest and highest positive speeds are equal, blue takes precedence over red.

### Converting to Audio Files

Export selected owned charts to audio files without waiting for real-time playback. Both BMS / bmson and their referenced audio resources are required.

1. Configure file type, quality, volume, and filename in [Recording](#recording).
2. Select charts in the list. You can select several rows at once.
3. Right-click and choose `Convert to audio file`, then select an output folder.
4. Normal playback stops and conversion begins in selection order. You can cancel from the progress display.
5. Review the success, failure, and unprocessed counts and the output format at completion, and check the files in the output folder.

If the encoder for the saved file type cannot be found, a warning appears before you choose the output folder. Select `OK` to convert only this time as WAVE, or `Cancel` to stop without converting. Either way, the file type saved in the recording settings does not change.

Omitted audio resources are reported as warnings at completion. For failures, see [Audio Playback or Conversion Fails](#audio-playback-or-conversion-fails).

## Playlists

In BeMusicSeeker, installed difficulty tables and custom playlists can be managed as `playlists`. Playlists have a summary view for listing overall ownership status and a detail view for checking individual charts.

### Playlist Summary

![Playlist summary](img/manual/en/playlist-summary.png)

The playlist summary lists each playlist's chart count, owned count, unowned count, ownership rate, external sync status, and beatoraja `.bmt` output settings. You can click `NAME`, `PREFIX`, or `SYMBOL` cells to edit them inline; If you show the hidden-by-default `FOLDER NAME` column, you can edit the playlist properties folder name from the list. When the folder name is unset, the playlist-name-derived folder name is shown with a background color indicating that it is actually unset. If you show the hidden-by-default `HEADER` and `DATA` columns, you can open the resolved header and data URIs, including relative URIs resolved from the page/header URI.

From the search field at the upper right, you can switch the ownership filter between `All`, `OWNED=100%`, and `OWNED<100%`. Enter a condition such as `date:2026-08-27` or `month:2026-08` in the search box to narrow the list by the update date in the `LAST UPDATE` column.

When you find a table whose number of unowned charts has increased, **double-click the row to move to that playlist's detail view.**

The `STATUS` column shows the result of external playlist sync performed after startup or during reload. Broken links, header retrieval failures, data retrieval failures, and similar issues can be checked here. Details are shown in the tooltip.

#### BMT SORT

`BMT SORT` controls the order of BeMusicSeeker-managed `.bmt` URLs registered in `config_sys.json` `tableURL`. Drag-and-drop reordering is available **only when the playlist summary is displayed in `BMT SORT` ascending order**. If filters are active, hidden rows keep their relative positions. Drag reorder is disabled for descending `BMT SORT` and for other sort columns. The row context menu also provides `Apply current order to BMT SORT`, `Move to top of BMT SORT`, and `Move to bottom of BMT SORT`.

`BMT OUTPUT` controls whether that playlist is included in `.bmt` output. Before stopping output, read the caution in [Hash Output and Stopping Output](#hash-output-and-stopping-output).

#### Bulk edit...

Select multiple rows and open `Bulk edit...` from the context menu to apply custom folder output types, `OUTPUT`, root folder, external sync, `.bmt` output, or initialization from external data to the selected rows. The dialog has no global OK; only the apply button in each section changes that section.

`OUTPUT` selects the normal output destination or an additional normal output. The saved `OUTPUT` value is updated even for playlists with `Make root folder` enabled, but the actual output destination remains the root folder output destination.

For custom folder output types, checked means output, unchecked means no output, and indeterminate means no change. Bulk custom folder output changes show progress in the status bar and do not regenerate `.bmt` files.

When external sync is turned on, playlists without valid URL information remain OFF and are skipped without a notification. Playlists already ON are unchanged; only newly enabled playlists are saved and output. If none can be enabled, applying still finishes normally and the dialog input returns to “No change”.

The external-data initialization section reloads the external playlist URL regardless of the external sync flag and resets only the checked fields. Playlists whose external URL cannot be read are skipped. While applying changes, the status bar shows progress for external data loading, saving, and custom folder output.

- Playlist name: Resets the name from the external data.
- Symbol: Resets the symbol from the external data.
- Folder prefix: Resets the folder prefix inferred from the external data.
- Folder name: Clears the saved folder name and generates it from the playlist name with invalid filename characters normalized away.

### Playlist Detail

![Playlist Detail](img/manual/en/playlist-detail.png)

Inspect owned and unowned charts in the playlist. If the same chart is listed more than once in a folder, the playlist uses the comment and URL from the first row. Unowned charts appear as `[NO SONG]`. See [Context Menu](#context-menu) for playback and external pages, and [Downloading Main Packages and Additional Charts](#downloading-main-packages-and-additional-charts) for obtaining files.

The `ADD DATE` column shows when each chart was added to the playlist. It uses the added date (`adddate`) from the difficulty table data if there is one, or the time BeMusicSeeker imported the chart otherwise. Charts copied or moved from Playlist detail to another folder or playlist keep the added date of the original row. Click the column header to sort by the added date, or enter a condition such as `date:2026-08-27` or `month:2026-08` in the search box to show charts added on that day or in that month. If you do not need the column, hide it from the context menu of the column headers.

#### Playlist Operations and Export

> [!CAUTION]
> `Override Level` changes saved library values. Deleting a playlist also deletes related custom folder output. [Back up](#playlist-backup-and-restore) any data you need before proceeding.

Right-click the playlist itself to use these operations.

- `Reload`: Re-fetch the selected playlist regardless of its external sync setting.
- `Open page`: Open its page URI in a browser.
- `Override Level`: Apply the table's levels to matching local library charts. Actual chart files are unchanged. Some tables, such as recommend tables, do not support this.
- `Create new folder`: Add a manually managed folder to a playlist without external sync.
- `Export`: Choose the header and data destinations in the export window, review both, then press `Export`. Both fields are required and must point to different files.
- `Remove playlist`: Remove the playlist from management.
- `Properties`: Edit [names, URIs, and folder output](#playlist-properties).

#### Creating and Editing Local Playlists

Right-click the playlist tree root and select `Create new`. With external sync OFF, drag chart rows onto the playlist itself or a folder to add them. Play-log rows corresponding to owned charts can also be added.

Edit levels, URL1 / URL2, comments, and similar fields in the detail list. Drag charts onto another folder in the tree to change their membership within the same playlist. If the destination folder already contains the chart, it keeps its existing comment and the source comment is discarded. `Remove entry` removes a row from the playlist.

Edit folder names in the tree. Confirming a blank name or a name containing only whitespace combines its charts into the single `No folder name` group. This group disappears from the tree when its last chart is moved or removed. Previously saved whitespace-only names remain unchanged.

Adding charts to the root of a folder-based playlist selects a suitable existing named folder and creates one if necessary. To add charts to `No folder name`, drop them onto that folder explicitly.

### Downloading Main Packages and Additional Charts

Open main-package and additional-chart URLs from the `URL1` / `URL2` columns. [URL completion](#url1url2-completion) may fill empty URLs. To automatically retrieve and install files by clicking a single URL cell, turn ON `Try automatic download and installation when clicking the URL1/URL2 columns` under `Install` and `Scan BMS files and component files at startup` under `Advanced settings` → `Initialization`. If either is OFF, clicking opens the URL in a browser. The single-row `Open main URL in browser` / `Open diff URL in browser` context-menu commands open a browser. You can also cancel a single automatic download from its progress display.

Automatic retrieval from a URL cell, multi-row URL imports, and automatic collection try a work's main package or additional-chart files and their mirrors in the same order. They skip extras such as optional BGA files and try the next mirror when a link is broken or an archive cannot be read. For URL2, the downloaded chart is checked against the expected MD5 when available. Manual imports use the selected URL and the distribution links it provides. Automatic collection can proceed to the next enabled source.

#### Checking Base Candidates

For an unowned chart, BeMusicSeeker tells you in two places when it estimates that you already have the song's main folder. Use this to spot rows where you only need the additional chart.

| Display | Description |
| --- | --- |
| `BASE` column | An unowned row with at least one main-folder candidate shows a folder icon. Hovering over the icon lists up to five candidate folders. Unowned rows without candidates and owned rows are blank. |
| `Base candidates` in the context menu | Right-clicking an unowned row lists up to five candidate folders. Choosing one opens that folder in Explorer. The menu does not appear on rows without candidates. |

The `BASE` column and `Base candidates` in the context menu use the same condition, regardless of whether `URL1` / `URL2` are set.

Clicking the `BASE` column header sorts rows in the order of unowned rows with candidates, unowned rows without candidates, and owned rows. In the search box, `base:true` narrows the list to unowned rows with candidates, and `base:false` to unowned rows without candidates. Owned rows match neither. When your owned charts change and a row gains or loses its candidates, the sort order and the filtered result are updated as well.

Candidates are found by comparing the `TITLE` and `ARTIST` written in the playlist with those of the charts you own. After notation differences such as difficulty names and chart authors are removed, a folder becomes a candidate when it contains a chart whose title matches and whose artist matches or is close. Rows whose playlist entry has no artist are compared by title only.

> [!CAUTION]
> Base candidates are an estimate. An unowned chart has no file on your computer, so the only information available is the playlist's `TITLE` and `ARTIST`. A candidate may be missing even though you own the main package, and a different work with the same title may be listed. Loosening the conditions reduces misses but adds wrong candidates, so the current conditions are a balance between the two. Before installing an additional chart, open the folder from `Base candidates` and check it.
>
> Preparing data that records the correct main package for each chart hash is another possible approach, but it cannot cover newly released charts, so there are no plans to adopt it.

#### Importing Multiple URLs

To import additional charts from a whole table, select its `[NO SONG]` node in the playlist tree and click `Import unowned additional charts` above the list. The same command is available when you right-click a table in the tree. In the summary, select several tables and use the command to process them together. After confirmation, BeMusicSeeker imports unowned charts with a valid `URL2` across the target tables, regardless of filters or selected chart rows. A chart can be included without an MD5 or a `BASE` candidate.

Select several rows and choose `Import selected main URLs` / `Import selected diff URLs` from the context menu. After confirmation, downloads and package inspections run concurrently using `Main and diff URL import concurrency` under `Advanced` → `Network`. Each accepted package is sent for automatic installation once, in selection order, regardless of the single-download setting. Cancel through the progress display. Packages already accepted for installation proceed as one batch. Completion reports retrieved, skipped, size-limit, failed, and unprocessed counts.

Supported charts are `.bme`, `.bms`, `.bml`, `.pms`, and `.bmson`; archives are `.zip`, `.7z`, `.rar`, and `.lzh`. By default, charts and archives can be up to `512 MiB` per file. The app looks for download links in pages up to `10 MiB`. If a page exceeds this limit, importing a single URL opens the original URL in your browser. Bulk import counts it under `Skipped (browser)`. You can change the limits and the wait time under `Advanced` → `Network` (see [Advanced Settings Reference](#advanced-settings-reference)). Supported sources include direct links and some distribution pages on Google Drive, Dropbox, OneDrive, MediaFire, manbow, `venue.bmssearch.net`, and `bmssearch.net/bmses`. Bulk import skips Google Drive shared folders, MEGA, AXFC, and pages requiring login, CAPTCHA, or JavaScript interaction. Download those in a browser and [install by drag and drop](#installation-steps).

For a BMS SEARCH work URL, BeMusicSeeker reads the linked public page and follows the download links it lists.

See [Temporary Download Storage](#where-are-downloaded-files-and-temporary-extraction-files-stored) for download and extraction locations.

#### Automatically Collecting Charts

> [!CAUTION]
> Prefer the author's official distribution source.

In playlist detail, select the charts, right-click, and choose `Automatically collect selected charts`. Charts with the same MD5 count once. BeMusicSeeker looks for charts you do not own, installs main packages in new folders, and adds additional charts to their folders when it can determine the destination. If it finds a missing main package, it installs that package and checks the destination for the additional chart again. You can review packages with an unresolved destination in Pending.

To collect charts from a whole table, select its `[NO SONG]` node and click `Automatically collect unowned charts` above the list. You can also right-click a table in the tree, or select several tables in the summary and run the command on them together. BeMusicSeeker looks for unowned charts with a valid MD5 across the target tables, regardless of list filters.

When BMS SEARCH is enabled, BeMusicSeeker can search for a work by song title and, when known, artist name if the other sources do not provide the chart or its required main package. BeMusicSeeker sends these details to BMS SEARCH when it runs this search.

Both commands also install unowned charts from the packages downloaded during the search, grouped by work. This includes works outside the selected rows or tables. Charts with an unresolved destination stay in Pending. Requests are limited to finding the target charts.

The status bar shows how many charts have been processed and which searches, downloads, checks, and installations are in progress. Use Cancel on the parent row to stop searching. Collection then installs the packages already downloaded or places them in Pending.

The result shows how many target charts you already owned, were installed, were placed in Pending, could not be obtained, or were left unprocessed by cancellation. It also shows any charts outside the selection that were installed or placed in Pending. The breakdown for missing charts shows whether there were no candidates, a file exceeded the size limit, a source was paused or a request failed, a package could not be extracted or did not contain the chart, or only unsupported URLs were available. Paused sources are listed by host name.

### Playlist Lamp Viewer

![Playlist Lamp Viewer](img/manual/en/playlist-lamps.png)

#### How to Open

From a playlist tree item or a single playlist-summary row, choose `Open lamp viewer`. Every activation creates a fresh window, so multiple viewers for the same playlist can remain open independently. Closing the main window closes all viewers.

#### Screen Layout

The top area shows total charts, owned, missing, ownership rate, active score source, and playlist last update. It also shows played, unplayed, play rate, average EX score rate, and whole-playlist clear rate.

The graph area has clear lamps on the left and DJ levels on the right. Each normal folder appears in playlist order in one shared scrollable area. Both halves of a row use `folder name | stacked bar | chart count`. Empty ordinary folders remain visible with a count of zero.

Use `Percentage` or `Song count` at the top right to change the graph. New windows start in `Percentage`, with 100% representing all entries in each folder. In `Song count`, all folders share a scale whose upper limit is the number of entries in the largest normal folder. The upper limit for the overall bars is the total number of playlist entries. Segment labels show percentages or chart counts according to the selected mode.

A segment label appears only when it fits. Hover over a segment to see its count and percentage; the percentage always refers to that folder's own chart count. Each window keeps its own display mode through date changes and data updates. Newly opened windows start in `Percentage`.

The clear order is `MAX`, `PERFECT`, `FC`, `EXHARD`, `HARD`, `NORMAL`, `EASY`, `ASSIST`, `FAILED`, `NP`. With an LR2 score source, `MAX` and `EXHARD` are omitted from every viewer surface. The DJ level order is `AAA`, `AA`, `A`, `B`, `C`, `D`, `E`, `F`, `NP`; value `MAX` is included in `AAA`. `ASSIST` includes the `INVALID` and `L_ASSIST` clear states. The `Owned` and `Missing` cards show ownership. Unplayed charts count as `NP` on both sides. BMZ Player also counts a recorded `NO PLAY` lamp in the clear-side `NP` segment. For example, a play with that lamp, an EX score of zero, and a known positive scoring note count appears under clear `NP` and DJ level `F`.

> [!NOTE]
> When LR2 is played with an option that disables score saving, the EASY clear lamp may remain even when an EASY-gauge clear history is not recorded. BeMusicSeeker treats that record as `ASSIST` in the viewer.

Average EX score rate includes entries with a recorded EX score and a positive scoring note count, including scores of zero. Whole-playlist clear rate is `(ASSIST or better) / total`. A zero denominator displays `Unavailable`.

When scores are unavailable, only ownership and similar information is shown. See [Lamp Viewer Scores Are Unavailable](#lamp-viewer-scores-are-unavailable).

Segments with at least one chart show their label and count. Click a segment with the mouse, or focus it and press Enter or Space. Its tooltip shows the label, count, and percentage; very small positive percentages use a lower-bound label instead of appearing as 0%. The selected segment is visibly marked by color, border, and text. Choosing a folder segment opens the same normal folder in the main window and filters the list by that segment. Choosing a top overall segment opens the playlist root and filters across its normal folders. The current keyword search is replaced by the selected segment's condition. In the latest view, clear-side `NP` uses `clear:np|nosong`, which includes unowned charts. On the DJ level side, `NP` uses `rank:np`, and `F` uses `rank:f -rank:np` to show played charts with rank F.

#### Reproducing Past Clear Status

Select an `As of` date in the header to show clear status through the end of that day in the cards and graphs. Choose `Latest` to return to current scores.

When the active score source has history, dates range from the oldest recorded day through today. Day boundaries use system local time. Playlist membership, ownership, folders, and last update remain current. Each viewer has its own date selection; it is not saved for the next session.

For BMZ Player, both `Latest` and past dates use the best clear lamp and best EX score independently. The EX score determines the DJ level. For a past date, the viewer uses the bests that records can confirm by the end of that day. For example, a chart cleared on EASY on Tuesday and HARD on Thursday shows EASY on Wednesday. An imported lamp without a known date may appear only under `Latest`.

If only the lamp or DJ level is known, that side of the graph still shows it. Unknown values leave part of the bar blank. A recorded play counts as played even when both values are missing. If current scores show the chart has been played but no record establishes a play by the selected date, its status for that date is unknown and it is counted in neither the played nor the unplayed total. Play rate, clear rate, and segment percentages include all current entries in their denominators, even those with missing values.

Selecting a segment on a past date opens a list filtered by current scores. On the DJ level side, `NP` shows charts that are currently unplayed, and `F` shows played charts currently ranked F.

If historical scores are unavailable, see [Lamp Viewer Scores Are Unavailable](#lamp-viewer-scores-are-unavailable).

### Managing beatoraja Difficulty Tables

Update difficulty tables in BeMusicSeeker and export `.bmt` caches for beatoraja. Specify the beatoraja directory in `Player integration`. It must contain `config_sys.json` and either `beatoraja.jar` or `beatoraja.exe`. Output uses `tablepath` in `config_sys.json`.

#### Importing Table URLs and Exporting

1. Click `Import beatoraja Table URLs` to import tables registered in beatoraja. Existing tables with the same URL are retained; if a new table cannot be retrieved, restoration from beatoraja's `.bmt` cache is attempted.
2. Enable `Output .bmt files (compatibility processing for difficulty table loading)`.
3. Enable `BMT OUTPUT` for the playlists you want and arrange [BMT SORT](#bmt-sort). Table URL import places beatoraja's tables first in their existing order and moves BeMusicSeeker-only tables to the end.
4. Enable `Register .bmt URLs in config_sys.json (stabilizes song-select order)` to register managed URLs in BMT SORT order. Unmanaged URLs keep their current order.

This reduces the need to download and update the same tables separately in beatoraja.

#### Hash Output and Stopping Output

| .bmt hash output | Content |
| --- | --- |
| Original (default) | Use MD5 / SHA-256 stored in the playlist. |
| Fill missing MD5 / SHA-256 where possible | Fill missing hashes that can be resolved from owned charts or metadata. |
| Prefer SHA-256 only where possible | Use only SHA-256 when resolved; retain MD5 for other charts. |

Course hashes use the original data. This setting applies when the target table is next exported.

> [!CAUTION]
> Turning a playlist's `BMT OUTPUT` OFF removes its managed `.bmt` and registered URL at the next output. Before disabling output globally, enable `Keep existing .bmt files when output is disabled` if you want to preserve them.

With the keep-existing-files option enabled, disabling global output stops automatic re-export while retaining the existing `.bmt` files and registered URLs.

### Import External Playlist

Register multiple playlists together from the table list, URLs, local HTML pages, or JSON headers. Right-click the playlist tree root and choose `Import playlists`. By default, external table HTML is limited to `10 MiB`; header and chart-data JSON are each limited to `100 MiB`. Compressed responses are measured after decompression. You can change the limits, the fetch time limit, and the number of tables fetched at the same time under `Advanced` → `Network` (see [Advanced Settings Reference](#advanced-settings-reference)).

![Import playlists](img/manual/en/playlist-import.png)

| Tab | How to choose |
| --- | --- |
| Table list | Search by name, symbol, category, or part of a URL, then check the tables to import. |
| Built-in tables | Check the [built-in difficulty estimates and recommendations](#built-in-difficulty-estimates-and-recommendations) to import. |
| URL / file | Enter one table URL or file path per line, then press `Add to selection`. Use `Open difficulty table file` to append the path of a table page (`.html` or `.htm`) or a header (`.json`). |

At startup, BeMusicSeeker makes the last saved table list available while it checks for updates. Reopen the import window to see any updates received while it was open.

The table’s update time comes from `last_update`. If that field is missing or invalid, BeMusicSeeker reads `update`. Both the update time and the date a chart was added (`adddate`) accept eight-digit dates such as `20250102` and Unix timestamps of `883580400` seconds or more. Unix timestamps are converted to local time.

Missing or invalid dates do not prevent import. New tables and charts use the import time when no valid date is available. Syncing preserves the dates added for existing charts.

Use category checkboxes, or `All` in the table list, to select or clear all tables matching the display conditions. `Hide registered URLs` is ON by default. To also hide candidates whose names match existing tables, turn on `Hide matching names`.

Selections stay on the right when you change tabs or search conditions. Use `Remove` for individual items or `Clear all` for the whole selection. Review the selection, then press `Import`.

> [!CAUTION]
> Items marked `Same URL` are skipped. `Matching name` warns of a possible duplicate name; the item is skipped if the loaded table name duplicates another table. Check the result dialog for skipped or failed items.

Open registered tables from the playlist tree. Reload externally synced playlists to update them from the original difficulty tables. Check the sync result in the [playlist summary](#playlist-summary) `STATUS` column.

### Built-in Difficulty Estimates and Recommendations

The built-in difficulty estimates and recommendations integrate [Walkure Offline](https://github.com/naktazdim/walkure-offline/), the offline version of [Walkure's Insane BMS difficulty estimates and recommendations](http://walkure.net/hakkyou/index.html). No internet connection, LR2 player ID, or score upload is required.

Right-click the playlist tree root, open `Import playlists`, and choose the `Built-in tables` tab. Select multiple types to register them in one import.

Difficulty estimates have four types: EASY, NORMAL, HARD, and FC. To view each difficulty's star rating, right-click the chart list's column header and enable the `ENTRY LEVEL` column.

Recommendations use scores from the source you choose in [Player Integration](#player-integration). Targets above the current lamp with at least a 20% clear probability appear under EASY, NORMAL, HARD, or FC, sorted by probability within each group. A chart can have multiple targets. The star rating in the table name is estimated player skill; the clear probability (%) is shown in the same `ENTRY LEVEL` column.

| Recommendation type | Records used for estimation |
| --- | --- |
| Standard | Actual play records; unplayed charts are excluded. |
| Treat unplayed as FAILED | Fills unplayed model charts with FAILED, including charts outside your library. |
| Treat FAILED as unplayed | Excludes FAILED records and uses EASY or better records. |

All three types can be registered together. Reload the relevant tables after playing. Recommendation names are generated from the type and estimated skill on every reload, replacing any manual name. Display symbols, output settings, and memos are retained.

Turn on `Show Recommend update messages` to see the new skill and signed change when estimated skill changes after a reload.

### Playlist Properties

When creating a playlist or saving its properties manually, enter a name containing at least one non-whitespace character.

Right-click a playlist and open `Properties` to view and edit the playlist name, display symbol, external sync settings, page URI, header URI, and data URI.

For an externally synced playlist, changing and saving its page URI (or header URI when no page URI is set) reloads it from the new source. Saving a change from external sync OFF to ON also reloads the playlist. Saving the same source again or changing only the data URI does not trigger a reload unless you also turn external sync ON.

Properties such as the playlist name and folder settings are saved in the in-app DB even in standalone mode. Only in LR2 linked mode is LR2 custom folder output also updated after saving.

> [!NOTE]
> The folder prefix is saved as a local setting. Even for externally synced playlists, a folder prefix changed from Properties or the playlist summary is not reset from external data during normal reloads. To restore the external-data default, use `Bulk edit...` in the playlist summary and run `Initialize from external data`.

![Playlist properties general](img/manual/en/playlist-properties-general.png)

In the `Folder` category, you can set the sort key and ascending / descending order for items inside folders, as well as the order of folders. For externally synced playlists, editing items that conflict with the sync source is restricted. If synchronization replaces a row while you are editing it, saving the old row is rejected. Select the latest row and make the edit again.

![Playlist properties folder](img/manual/en/playlist-properties-folder.png)

In the `Custom folder` category, you can set the output folder types, `OUTPUT`, and output names. Save changes with `OK`.

Enter a single folder name without a path. Names containing `\` or `/`, absolute paths, `.` and `..` are not accepted. Leave the name blank to use the default derived from the playlist name.

When the entry unit is folder, level-folder output and sorting by level or added date are unavailable.

![Playlist properties custom folder](img/manual/en/playlist-properties-custom.png)

### Custom Folder Output

In LR2 linked mode, playlists can be output as LR2 custom folders. LR2 custom folders are a feature that uses SQL conditions to create chart sets and show them as virtual folders on the song selection screen without moving the actual files.

BeMusicSeeker outputs difficulty tables and local playlists in this format. It is intended for uses such as selecting `★1`, `★2`, and similar folders from difficulty tables in LR2, finding only unplayed charts, or placing frequently used tables at the root of the song selection screen.

> [!CAUTION]
> Use a dedicated output folder for each playlist and keep important data elsewhere, whether using the normal, root, or additional normal destination. Output updates overwrite and clean up the playlist output folder and its contents, including files already present. Changing destinations or deleting playlists removes the old playlist output folder entirely.
>
> Output files use Shift_JIS. Conditions containing characters that this encoding cannot represent may fail to match charts when LR2 itself rereads the files.

#### Setup Flow

1. Set the LR2 directory on the General page first; while the LR2 settings cannot be loaded, the output destinations cannot be edited and a message explains why. Then, in the `Playlist` category in the settings dialog, select the `Normal output destination` and `Root folder output destination` separately and accept any migration confirmation shown to save each selection. Add `Additional normal output destinations` if needed. If processing remains incomplete, use the retry button in that section. To change the initial state for new playlists and tables added from external URLs, also configure `Output folder defaults`.
2. From playlist `Properties`, configure `OUTPUT`, the output name, `Make root folder`, and the folder types to output.
3. To change multiple playlists at once, use `Bulk edit...` from the playlist summary and apply `OUTPUT`, folder output types, or `Make root folder` to the selected rows.

`OUTPUT` selects the `Normal output destination` or one of the `Additional normal output destinations` from settings. While `Make root folder` is enabled, the saved `OUTPUT` value is kept, but the actual output destination is the `Root folder output destination`. When root folder output is turned off, the playlist returns to the saved `OUTPUT` destination.

Choose playlist output folders that are neither identical nor nested. Use different output names under the same base. This is checked before saving changes to names, output destinations, root folder mode, bulk edits, or removal of an additional output base.

Custom `.lr2folder` files placed directly under an output base or in separate folders outside playlist output folders continue to be read. Playlist output cleanup does not delete the entire base or unrelated separate folders.

> [!IMPORTANT]
> LR2 custom folder output is an LR2 linked mode feature. Even in standalone mode, playlist names and folder settings are saved in the in-app DB, but LR2 `.lr2folder` output is not updated.

> [!NOTE]
> Names saved by older versions of the app or by editing the DB directly, such as `TableName\sub` or `TableName/sub`, are displayed and used for output as `TableNamesub`, with the separators removed. A table whose resulting output location is identical to, or nested with, another playlist's output location stops outputting its LR2 folders, and a warning shows the table name and location. See [Table Output Stops Because Output Locations Overlap](#table-output-stops-because-output-locations-overlap). Files in the old hierarchy are not automatically moved or deleted.

#### Output Destination Usage

Choose these locations in the `Playlist` settings category.

| Destination | Purpose | Registration conditions |
| --- | --- | --- |
| Normal output | Default location. | An existing BMS root can be adopted after confirmation; its parent or child cannot be used. |
| Additional normal output | Separate major tables, chart-author tables, personal tables, and similar groups. OUTPUT displays the folder name. | An existing BMS root can be adopted after confirmation; its parent or child cannot be used. |
| Root-folder output | Display playlists with the root-folder option ON at the root of LR2 song selection. | An existing BMS root or a parent containing existing registrations can be adopted after confirmation. A child cannot be used. |

Output destinations cannot be identical or nested. Previously used output folders can be configured again while still registered in LR2, subject to these conditions. Confirmation also identifies locations removed from song search.

Normal, additional, and root output bases cannot be LR2's built-in `LR2files\CustomFolder`, its subfolders, or its immediate parent `LR2files`. Higher parent folders are allowed. If an existing setting is in the prohibited range, startup returns to settings so you can correct the destination. This correction does not move or delete old files in the built-in area.

`Output folder defaults` applies to newly created or imported playlists. Use properties or [Bulk edit](#bulk-edit) for existing tables.

> [!IMPORTANT]
> Normal output remains part of song search; additional and root output do not. None appears in BMS directory settings, new-install destination choices, or the library folder tree. Changing normal output removes the old location from search and from LR2 registration unless it remains another output destination. Removing an additional destination returns its playlists to normal output.
>
> Normal output is part of song search to stay compatible with the original BeMusicSeeker. It is intended, however, as the output location for playlists managed by this app, so we recommend not mixing it with the folders where songs are placed.

#### Folder Types To Output

In the `Custom folder` category, use the checkboxes to choose which folders to output for each playlist.

| Item | Output and Usage |
|---|---|
| `All charts ALL` | Outputs the `ALL` folder that gathers every chart in the playlist. Use this when you want to open the whole table at once, or when you want clear status, DJ level, and sort folders for the whole playlist. |
| `By folder` | Outputs `.lr2folder` files for each playlist folder. This is the basic setting when you want to select folders that match the table structure, such as `★1`, `★2`, and other symbol + numeric difficulty levels. Folder sort order is configured in the `Folder` category in playlist properties. |
| `Level` | Outputs numeric level folders such as `LEVEL 1` and `LEVEL 2`. Use this when you want to gather charts by numeric level regardless of the table symbol. If the playlist contains charts without levels, `LEVEL ???` is also output. |
| `Alphabet ALL` | Outputs whole-playlist ALL folders grouped by the first letter of the title, such as `A.B.C.D.`. Use this when you want to find charts by title. Titles outside the alphabet ranges are placed in `OTHERS`. |
| `Clear` | Outputs folders by clear status. Folder names are numbered from `0 NO PLAY` through `7 P.A` so LR2's TITLE sort keeps them in status order. The output scope follows the `All charts ALL` and `By folder` selections. |
| `DJ Level` | Outputs folders split into `AAA`, `AA`, `A`, and `UNDER A`. Use this when looking for score-improvement targets. The output scope follows the `All charts ALL` and `By folder` selections. |
| `Chart category ALL` | Outputs ALL folders that gather charts matching category conditions, such as `ALL LONG NOTES`, `ALL VERY HARD JUDGES`, `ALL HARD JUDGES`, `ALL NORMAL JUDGES`, and `ALL EASY JUDGES`. Use this when you want to search from perspectives such as LN or judge difficulty. |
| `Auxiliary folders` | Outputs `MY BEST`, `NEW SONGS`, and `REMOVED SONGS`. |
| `Random` | This is not an independent folder type. It adds `#MAXTRACKS 1` RANDOM variants to `All charts ALL`, `By folder`, `Level`, `Clear`, and `DJ Level`. In each output location, normal folders are written first and RANDOM folders are grouped after them. |
| `BPM sort` | Outputs folders sorted by BPM ascending. Use this when choosing practice targets by BPM. The output scope follows the `All charts ALL` and `By folder` selections. |
| `BP sort` | Outputs folders sorted by lower BP first. Use this when you want to see priorities for BP improvement. The output scope follows the `All charts ALL` and `By folder` selections. |
| `Play count sort` | Outputs folders sorted by higher play count first. Use this to review charts you often play. The output scope follows the `All charts ALL` and `By folder` selections. |
| `Last play sort` | Uses play history and outputs folders sorted by newest last-play time first. Use this when you want to return to charts you played recently. The output scope follows the `All charts ALL` and `By folder` selections. |

`All charts ALL` adds the whole-playlist output scope, and `By folder` adds the per-playlist-folder output scope. `Clear`, `DJ Level`, `BPM sort`, `BP sort`, `Play count sort`, and `Last play sort` output `.lr2folder` files according to those two scope settings.

> [!NOTE]
> `2 ASSIST` under `Clear` is a folder for separating charts that received an EASY clear lamp while using assist-type options. In this state, LR2's clear lamp is equivalent to EASY, but no history remains showing that the chart was cleared with the EASY gauge, so BeMusicSeeker detects it separately from `3 EASY`.

> [!NOTE]
> LR2 / OpenLR2 reads the DB when opening a custom folder. Clear status, DJ level, BP, play count, and similar values are reflected as long as the DB has been updated, even without regenerating `.lr2folder` files after playing a chart.

> [!IMPORTANT]
> To use `Last play sort` in LR2 / OpenLR2, install [LR2 Play Log](#lr2-play-log) first.

> [!TIP]
> Increasing the number of output `.lr2folder` files may make LR2 display or DB access slower. It is easier to manage if you start with `All charts ALL`, `By folder`, and only the few types you need, then keep unused classifications turned off.

### URL1/URL2 Completion

When playlist `URL1` / `URL2` are empty, or when they point to a known dead site, URLs can be completed from external TSV files or Stella Uploader-derived information based on MD5.

Known dead sites are detected by checking whether the URL contains `gnqg.rosx.net` or `absolute.pv.land.to`. HTTP/HTTPS notation variants and URLs routed through web.archive.org are also treated as completion targets. If no completion data is available, the original URL is kept.

Completed results are first treated as runtime display information. Only when row edits are saved in a local playlist are the completed values also saved to the playlist. Editing restrictions for externally synced playlists are preserved.

In the `Playlist` category in the settings dialog, you can configure the following:

- Try completion when playlist URL1/URL2 are empty or point to a known dead site
- Also overwrite non-empty URL1/URL2 using the completion feature
- MD5-URL mapping TSV retrieval URI
- Complete URL1/URL2 using Stella Uploader (Full) data

At startup, BeMusicSeeker uses the last saved TSV and Stella Uploader data for URL completion while it checks for updates. If the connection fails, it keeps using saved data from the same source. Local TSV files are read directly.

The TSV URI can specify either HTTP/HTTPS or a local TSV file path. If the same MD5 has multiple completion sources, the TSV takes priority. Priority is judged per MD5, so if the TSV has a row for the same MD5, values from Stella Uploader (Full) are not used to fill in missing values even if URL1 or URL2 is empty on the TSV side.

## Install / Pending Packages

Supported inputs are BMS / bmson charts, work folders, and `.zip`, `.7z`, `.rar`, or `.lzh` archives. New works go to the new-install destination; additional charts for existing works can be installed from Pending.

> [!CAUTION]
> Installation moves charts and bundled resources from the source package and may delete source files or folders. Make a separate copy before drag and drop if you want to keep the original distribution.

### Installation Steps

To install packages as soon as automatic estimation during import determines their destination, turn ON `Install automatically when estimation after import determines a destination` under `Install` → `Automatic destination estimation` before importing. Eligible packages are installed without a confirmation dialog, and results appear in `New`. This setting is OFF by default.

1. Drag and drop a BMS work, differential chart, or a folder / archive containing them onto the window.
2. New unowned works whose bundled audio completeness meets `Minimum audio completeness for automatic new installation` (99% by default) are normally installed to the `New install destination` configured in the settings dialog. To require images and videos too, turn ON `Also require images, videos and other used resources for automatic new installation` under `Install` → `Import and new installation`. If `Add packages to pending instead of automatically installing them, even when identified as new` is enabled, they remain in Pending even when judged as new.
3. Packages containing a chart below the minimum audio completeness are added to `Pending`, and install-destination estimation is performed. When a package whose audio meets the minimum completeness remains in `Pending` because of missing images or videos or the pending setting, searching for new candidates is skipped. Candidates known from owned charts still undergo TITLE/ARTIST matching, and the destination is set when the conditions are met. You can estimate its destination manually from Pending.
4. For packages still pending, check `WARNING`, `TITLE`, `ARTIST`, `INSTL DST TITLE`, `INSTL DST ARTIST`, and related columns. If necessary, manually enter `INSTL DST` or choose it from the suggested candidates.
5. Select rows that look correct, then run `Install` -> `Install to estimated install destination` from the context menu.

You can drop multiple files or folders at once. Inputs cannot be added during installation, so wait for the current operation to finish and drop them again (see [Operations That Cannot Run Together](#operations-that-cannot-run-together)).

If the chart's folder directly contains audio whose filename starts with `preview` or `_preview` (`.wav`, `.ogg`, `.mp3`, or `.flac`), dropping even one chart imports the entire folder as one package. Filename matching is case-insensitive, and sibling charts and charts in subfolders are included in that package.

Cancelling estimation preserves registered packages and already applied results; you can manually estimate the remaining pending packages. Cancelling during automatic installation finishes the current package before stopping. Packages not yet started remain pending with their destinations intact. The result message shows successful installations and the number not started.

Use [multiple-row selection](#selecting-and-editing-rows) to estimate and install several packages together.

### New

`New` shows packages immediately after installation. Temporary warnings shown before installation are re-evaluated according to the post-installation state.
For example, a differential chart by itself is typically added to `Pending` with `WAV 0%`, but after successful installation it appears under `New` with `WAV 100%`.

![Install New](img/manual/en/install-new.png)

### Pending

![Install Pending](img/manual/en/install-pending.png)

`Pending` contains packages not yet installed. Check or correct their destination before installation. For pending packages restored at startup, select them and run `Install` → `Estimate install destination` from the context menu. You can also re-estimate using [Install-Destination Estimation](#install-destination-estimation).

> [!CAUTION]
> With the default settings, packages temporarily extracted from archives or URLs are deleted when the app exits, even while shown in Pending, and are not restored on the next startup. Install packages you need before exiting. To keep them, turn off the setting described in [Temporary File Cleanup](#temporary-file-cleanup). Source folders and source archives you select directly are excluded from this temporary-file cleanup.

When you open the Pending root or an individual package, an operation bar with `Estimate`, `Set first candidate`, `Install`, and `Clear` appears below the search field. Select charts in the central list and use these buttons for the same actions as `Estimate install destination`, `Set first candidate as INSTL DST`, `Install to estimated install destination`, and `Clear install destination` in the context menu. Use Ctrl / Shift to select multiple charts. Charts belonging to the same package are processed together as a package, just as with the context menu. All four buttons are disabled when no charts are selected.

`Estimate` only estimates the destination. Check the results before clicking `Install`. Estimation that keeps unrelated candidates and installation as new remain available from the context menu.

The checkboxes on the right of the operation bar let you change the following settings without leaving Pending. You can use them even when no charts are selected. Changes are saved automatically and also appear in the settings window.

| Checkbox | Corresponding setting | Effect |
| --- | --- | --- |
| Hold new packages | `Install` → `Add packages to pending instead of automatically installing them, even when identified as new` | Adds packages to Pending even when they are identified as new. Applies from the next import. |
| Auto-clean temp folder | `Advanced` → `Temporary folder` → `Clean up the temporary folder automatically` | Deletes temporary files when you exit the app or remove packages from the Pending list. See [Temporary File Cleanup](#temporary-file-cleanup) for details. |

Turning ON automatic installation leaves existing pending packages in place. For destinations determined through manual estimation, candidate selection, or text entry, use `Install to estimated install destination` to install them.

#### Checking Destinations and WARNING

| Column | What to check |
| --- | --- |
| INSTL DST | Actual destination directory |
| INSTL DST TITLE / ARTIST | Title–artist pair representing the destination folder |
| WARNING | Missing resources, ambiguous candidates, unconfirmed title–artist matches, and similar issues |

`INSTL DST TITLE` and `INSTL DST ARTIST` show the title and artist from the same chart that supports the match, after removing subtitles and chart-author annotations. Strong matches show the candidate folder’s most frequent pair; other related candidates show a pair that meets the similarity conditions. The artist may be blank. When the destination is still unset, the displayed pair belongs to the first candidate. Both columns are blank when there is no displayed candidate or valid title.

`WARNING` shows a `[type count] label` summary; hover for details. Several missing-resource types can share one label. Resource shortages in pending packages remain in the summary after a destination is set.

| Main warning | How to decide |
| --- | --- |
| Multiple estimated / install destinations | Compare candidate locations, titles, and artists. |
| TITLE/ARTIST unconfirmed / Install estimation | Matching resources may still give a low-confidence result. Check that it is the correct work. |
| Audio missing after installation / Audio after installation unverified | Estimation found that the group would lack audio after installation, or its completeness could not be verified. This reason also appears on rows whose own WAV is 100%. It remains after manual destination changes and is updated by re-estimation. |
| Missing resources | For pending charts, check each chart against the configured destination, or the first candidate if unset, or the current location if neither exists. Bundled resources that would be installed are included for destinations and candidates. |
| Install destination unknown / Unsupported resource path / Search limit | Read the details and specify a destination manually or re-estimate. |
| Already installed | The package contains owned charts. For resource updates, consider merging or [Advanced Features](#advanced-features). |

Estimation compares referenced audio, images, videos, owned charts, TITLE / ARTIST, and similar information. References with different relative paths, such as `sound/foo.wav` and `foo.wav`, are treated separately. If startup scanning was skipped, [reload the library](#library-reload) first.

#### Selecting or Entering a Destination

Cells with candidates show `Select a candidate…` or `▼` before the current path. Click the cell to show up to `3` candidates, check their locations, and choose one. This also works in the `Resource shortage check` list. Multiple-candidate warnings may remain after selection.

To set destinations for several charts at once, select them in the list and use `Set first candidate` in the operation bar or `Install` -> `Set first candidate as INSTL DST` in the context menu. In `Resource shortage check`, choose the same item under `Correct install destination` in the context menu. Charts whose `INSTL DST` is already set and charts without candidates are not changed. In Pending, if any chart in a package already has a destination, the whole package is left unchanged. After checking the destinations, run `Install to estimated install destination` or `Reinstall to estimated install destination`.

You can enter an owned chart's full path or its containing directory. Full paths are converted to directories. Unregistered or nonexistent locations cannot be selected.

#### Removing or Deleting Pending Packages

> [!CAUTION]
> `Move to Recycle bin` and `Delete permanently` under `Delete file` delete actual files. When `Delete the whole folder when it would have no charts left` is on and all charts in the package are selected, audio and images are deleted too. Files deleted with `Delete permanently` cannot be restored.

`Remove from list` removes ordinary user folders or manually selected archives from Pending without deleting their source files. For application-managed temporary packages created by URL import, the temporary files are also deleted when the setting in [Temporary File Cleanup](#temporary-file-cleanup) is on.

### Install-Destination Estimation

Use `Install` → `Estimate install destination` for both additional charts and packages containing only already-owned charts. It compares how many files used by the charts will be available after combining bundled resources with each candidate folder. When combined coverage is equal, candidates with more matching files of their own rank higher.

When the bundled files alone verifiably cover at least 90% of the used audio, candidates are retained if TITLE / ARTIST match strongly or both the title and artist of the same chart are similar. Otherwise, similarity in either field is sufficient. This 90% uses audio brought in by the package before adding the destination, so it can differ from the displayed `WAV` value. If renamed titles or artists leave no suitable candidates, use `Estimate installation location (keep unrelated candidates)` to inspect candidates by their resource matches.

For charts that use general-purpose sounds such as MUSIC BOX, register the sound folder under [Sound set directories](#sound-set-directories) in Settings to keep it as a candidate in normal estimation. It is listed after any candidates with similar TITLE / ARTIST. A candidate with no confirmed relation to the work is not set automatically, so select it from the candidates.

Automatic confirmation of `INSTL DST` requires a strong TITLE / ARTIST match and each chart’s used-audio coverage from the package and candidate together to meet the configured threshold (99% by default). If audio is missing, you can still inspect and select a candidate manually. Missing images or videos alone do not prevent automatic confirmation. Enabling automatic selection among multiple candidates keeps the same audio requirement.

With automatic installation during import enabled, packages whose destinations were determined by that import’s automatic estimation are installed after estimation completes successfully. Manually started estimation only sets destinations. If charts from the same source folder are grouped into one package and any unowned chart was not automatically assigned a destination by this import, the entire package remains pending.

An explicit `INSTL DST` selects an existing folder. If that folder is renamed or deleted before installation, the chart stays at its source; select the destination again. Re-estimation preserves a package’s confirmed destinations. Clear all destinations first to estimate the package again.

Confirming search roots removes pending inputs beneath those roots from Pending so they do not overlap with owned charts. Their source files remain in place.

`Install to estimated install destination` installs pending packages whose `INSTL DST` is set into their estimated destinations, one package at a time in list order. Check results in New after installation. Packages whose charts all have an empty `INSTL DST` remain in Pending. Same-name collisions among bundled files are handled according to [Smart Overwrite](#smart-overwrite) in the settings dialog.

`Install as new` ignores the estimated destination and treats the package as an ordinary new installation. If a destination is configured, confirmation that it will not be used is always required. If no destination is configured, confirmation is shown by default to explain that the pending package is intentionally being installed as new, even if WARNINGs such as missing resources remain. Only the latter confirmation can be skipped by turning OFF `Show a confirmation message when installing a pending package as new` under `Install` → `Confirmation messages`. Rejected packages remain pending. **A typical use case is when the package shows something like `WAV 97%`, but that is known to be the original distribution state of the work.**

`Clear install destination` clears `INSTL DST`, estimated-destination title / artist, install-destination-estimation warnings, and candidate suggestions for the selected rows. Resource health and missing-resource warnings return to the original-location results calculated when the package entered Pending, including restoration at startup. Clearing does not check files added or removed afterward. Use it when you want to redo estimation.

### Smart Overwrite

Control same-name audio, BGA, images, readme files, and other resources during additional-chart installation, resource overwrite for owned packages, and duplicate-folder merging. Configure it under `Install` → `Overwriting and source package cleanup`; the default is ON.

> [!CAUTION]
> These operations can overwrite destination files and delete source files. Make copies of the destination and source package if you need to preserve particular audio or images. Comparisons use size and modification time, not audio quality.

| Same-name file state | When ON |
| --- | --- |
| No destination file | Move the file as-is. |
| Equal size and modification times within 2 seconds | Keep the destination and delete the source. |
| Source is newer | Overwrite the destination. |
| Destination is newer or has the same modification time | Keep the destination and delete the source. |

If equal-size files differ by more than `2` seconds, the newer file is kept. Different-size files are also compared by modification time. When OFF, same-name destination files are overwritten by the source.

Enable `Keep same-name .bmx/.pmx/.txt files with numbered names during smart overwrite` to retain overwrite candidates ending in `.bmx`, `.pmx`, or `.txt` under available names such as `name(1).txt`. If an identical numbered file already exists, the source is deleted.

BMS / PMS / bmson chart files use adjusted names such as `chart_.bms` on same-name collisions regardless of this setting. For file/folder type conflicts, see [File Moving or Merging Fails](#file-moving-or-merging-fails).

### Advanced Features

> [!CAUTION]
> Permanent package deletion bypasses the Recycle Bin, and resource overwrite can replace existing files. Check the package and destination and keep any files you need before proceeding.

![Install Pending Advanced Features](img/manual/en/install-advanced.png)

The pending tree provides advanced cleanup features.

`Delete packages containing only owned charts without using the Recycle Bin` targets pending packages where every contained chart can be identified as already owned. Folder packages are deleted as folders, single-file packages are deleted as files, and the rows are removed from the pending list. Because this bypasses the Recycle Bin, mistakes cannot be undone.

`Overwrite resources for packages containing only owned charts` is for cases where you already own the charts themselves, but want to update bundled resources such as audio files or BGA files. BeMusicSeeker resolves the destination from the hashes of already-owned charts, and processes only packages whose destination can be determined uniquely. Packages are skipped when destinations are split across multiple folders, the destination cannot be determined, there are no resources to overwrite, or similar conditions occur. Same-name file collisions follow the [Smart Overwrite](#smart-overwrite) setting. After processing, a summary shows success counts, skip reasons, and failure counts.

`Rename zero-note charts to invalid extensions (*.bmx/pmx)` reads pending chart files from disk and batch-processes only charts judged to have 0 notes. BMS-family extensions are renamed to `.bmx`, and PMS-family extensions are renamed to `.pmx`, then removed from the pending list. Files already ending in `.bmx` / `.pmx`, unsupported extensions, and charts that are not 0-note charts are skipped. Duplicate deletion or automatic numbering when the destination filename collides follows the same behavior as [Rename to invalid extension](#rename-to-invalid-extension) in the library context menu.

## Maintenance

`Maintenance` contains dedicated views for checking library state.

### Unregistered in chart viewer

Select `Maintenance > Unregistered in chart viewer` to find installed BMS charts that may still need registration. Use the search box and key-count filter to narrow the list, then click `Register all displayed charts`. The button includes matching charts below the visible portion of the table. If the same chart appears in several folders, it counts once in the confirmation.

After you confirm, BeMusicSeeker checks each chart and uploads it only if the viewer reports it as unregistered. Charts already registered privately keep their visibility. You can switch screens and cancel the operation from the [status bar](#progress-display). If the list fails to load, select the tree item again to retry.

The result warning shows counts by reason for files that exceed the viewer's size limit or were not recognized as BMS. The candidate list hides those charts and confirmed private registrations, including every copy in other folders, even after you restart the app. You can still use the right-click menu to check registration status again and retry. If an error occurs while preparing a file, checking its status, or uploading it, the warning gives the number of processing failures and directs you to the log.

### LR2 Compatibility Warnings

![LR2 Compatibility Warnings](img/manual/en/maintenance-lr2.png)

`LR2 compatibility warnings` lists charts that may cause problems during song selection or playback in LR2. LR2 assumes CP932 / Shift_JIS filenames and old path-length limits in many parts of its processing, so BeMusicSeeker checks both the chart-file path itself and resource definitions inside BMS files, such as audio, image, and video references.

- LR2 path incompatible: The full chart-file path contains characters that cannot be represented in CP932 / Shift_JIS. LR2 may be unable to select the chart.
- LR2 path too long: The full chart-file path may exceed LR2's old path-length limits. Consider using shallower folder nesting or shorter folder / file names.
- LR2 resource incompatible: Resource definitions inside the BMS file, such as `#WAV`, `#BMP`, and `#BGA`, contain strings that LR2 cannot handle as CP932 / Shift_JIS filenames. Even if the chart itself can be selected, audio or BGA resources may fail to load correctly.
- LR2 resource path too long: The actual resource path LR2 would reference, formed by combining the chart folder and resource definition, may be too long. Consider moving the chart folder to a shorter location or shortening resource folder / file names.

A resource definition containing a parent-directory reference such as `..` is not treated as LR2-incompatible by itself. However, if the actual referenced path including the placement location becomes too long, it is subject to `LR2 resource path too long`.

With character restriction turned OFF, renaming a folder to include unsupported characters keeps the charts managed at their new location in BeMusicSeeker. Folders that LR2 cannot represent are omitted from its folder hierarchy. Renaming them back to CP932 / Shift_JIS-compatible names restores that hierarchy.

BeMusicSeeker does not delete these charts; it only visualizes them as warnings. LR2 may still fail to select or play them. If necessary, rename chart files, resource files, or parent folders to CP932 / Shift_JIS-compatible names and shorter paths.

### Zero-Note Search

![Zero-Note Search](img/manual/en/maintenance-zero.png)

Inspect charts parsed as `0 notes`. Run `Check zero-note notation` from the context menu to check the actual file for notation resembling normal or long notes. A WARNING appears when the metadata and file contents disagree.

This display alone does not prove a chart is empty. `#RANDOM` / `#IF` branches and player interpretation can produce different results. Check in a player or chart viewer before excluding a chart.

### Parse Errors

![Chart Metadata Parse Failure](img/manual/en/maintenance-errors.png)

Inspect charts whose metadata parsing failed and read the WARNING details for the cause. To retry after temporary load or similar problems, see [Retrying Metadata Parsing](#retrying-metadata-parsing).

### Garbled Text Check

![Garbled Text Check](img/manual/en/maintenance-encoding.png)

This view checks charts with character-encoding estimation issues. Manual correction lets you choose from candidates such as Japanese, Korean, and Chinese encodings.

### Duplicate File Check

![Duplicate File Check](img/manual/en/maintenance-duplicates.png)

This view finds files that can be judged as the same chart and lets you inspect duplicate charts together. Both BMS-family files and bmson are compared by MD5 to find duplicate candidates.

Duplicate charts receive the `Duplicate chart` WARNING, and rows are highlighted in the list. Selecting `Duplicate file check` in the left tree shows all duplicate candidates; selecting a group under it shows that group; selecting a folder below that shows the charts inside that folder. Group and folder views include sibling charts that are not duplicates, so you can inspect the bundled contents.

Duplicate groups are built by connecting folders that contain charts with the same hash. For example, if `A` and `B` contain the same chart, and `B` and `C` contain another identical chart, `A / B / C` are treated as one cleanup target. This lets you inspect packages that are partially duplicated across multiple folders.

#### Merge Duplicate Folders

> [!CAUTION]
> Merging moves source files and may delete already-owned duplicate charts or the source folder. Same-name audio and BGA resources follow [Smart Overwrite](#smart-overwrite). Check the quality and formats you want to keep, and make copies of source files you need.

Select **the folder you want to merge away** in the duplicate-file-check tree and choose the folder to keep from `Merge to`. By default, confirm source and destination before proceeding. Turning OFF `Show a confirmation message when merging or cleaning up in “Duplicate file check”` in `Advanced settings` skips confirmation.

When the source folder contains subfolders, the confirmation also shows the number of those folders and states that they are moved to the destination keeping their relative layout.

BMS / bmson and bundled resources are merged. Same-hash charts are deduplicated; different charts with the same filename are retained under adjusted names. The source folder is deleted when empty or containing only already-owned charts. It remains when unidentifiable files or similar items are left.

The merge is not performed and the reason is shown when any of the following is a symbolic link or junction: the folder being merged away and the files and folders inside it, the folder to keep itself, or a file or folder in the folder to keep at the same position as one in the folder being merged away. Remove the link and try again.

#### Continuous Cleanup with `Ctrl + G`

> [!CAUTION]
> Use `Ctrl + G` on the folder you want to merge away. Cleanup within one folder keeps one chart and moves the others to the Recycle Bin.

When a folder item is selected, pressing `Ctrl + G` works as a duplicate-cleanup shortcut.

- If there are exactly two duplicate folders, the selected folder is merged into the other folder.
- If there are three or more duplicate folders, the destination is not chosen automatically; instead, the `Merge to` context menu is opened. Check the candidates and choose the destination.
- If there is only one duplicate folder, BeMusicSeeker treats it as a case where multiple charts with the same hash exist inside the same folder, and performs duplicate-hash cleanup.

For duplicate-hash cleanup inside the same folder, one file is kept for each hash and the rest are moved to the Recycle Bin. The file to keep is chosen by preferring older modified timestamps, and if timestamps are equal, shorter filenames. By default, a confirmation dialog shows the number of files to be moved to the Recycle Bin before execution. Turn off `Show a confirmation message when merging or cleaning up in “Duplicate file check”` on the `Advanced settings` category to skip this confirmation.

After a two-folder merge or cleanup within one folder, the next duplicate group is selected if one remains. After a merge involving three or more folders, selection returns to the same group heading. Using `Ctrl + G` while checking from top to bottom lets you organize many duplicates with relatively few operations.

For failed moves or merges, see [File Moving or Merging Fails](#file-moving-or-merging-fails).

#### Organize Multiple Groups from Merge Candidates

![Merge candidates](img/manual/en/maintenance-merge.png)

> [!CAUTION]
> `Organize selected groups` moves the files in every folder other than `KEEP` into the `KEEP` folder and deletes the source folders. This cannot be undone. For same-name audio, BGA, and other files with different content, only one remains according to [Smart Overwrite](#smart-overwrite). Review groups whose `STATUS` is `Caution` or `Unchecked` before organizing them.

Selecting `Merge candidates` at the top of the duplicate-file-check tree shows duplicate groups as a list of folders. Each row is one folder, and rows of the same group share a background color. You can check whether merging several groups looks safe and then organize them together.

| Column | Description |
| --- | --- |
| `SELECT` | Check mark for the groups to verify or organize. One per group. |
| `STATUS` | Result of the safety check. Hover to see the reasons and the files involved. |
| `CONFLICTS` | The number of distinct names with WAV/OGG conflicts, including those judged equivalent. A hyphen (`-`) indicates an unchecked group, a group that cannot be merged, or a single folder. |
| `EQUIV%` | The percentage of conflicting names for which every WAV/OGG pair was judged equivalent. Hover to see the counts of equivalent and non-equivalent names. A hyphen (`-`) means no percentage is available. |
| `KEEP` | The folder to keep. Choose one per group. The default is the folder with the most charts. |
| `PATH` / `FOLDER` | Folder path and folder name. |
| `TITLE` / `ARTIST` | Representative title and artist of the folder. |

Click `CONFLICTS` or `EQUIV%` to sort groups by that column. If you skipped the equivalence check, only the conflict count is available. To see the percentage for groups with conflicts, enable `Check WAV/OGG collisions for equivalence` and verify the groups again. Changing the checkbox alone leaves the last results in place.

After the stage and reasons, `STATUS` shows supplementary notes that do not affect the safety rating or whether the group can be organized, all in one pair of parentheses. When there are several, they are separated by commas in the following order, as in `Caution: same audio name, different extension (Representative TITLE mismatch, .bmx/.txt collision)`. Notes appear whether the stage is `Safe`, `Caution`, or `Cannot merge`.

| Note | Meaning |
| --- | --- |
| `WAV/OGG equivalent` | Every colliding same-name WAV and OGG pair was judged equivalent by `Check WAV/OGG collisions for equivalence`. |
| `Representative TITLE mismatch` | Folders in the same group show different values in the `TITLE` column. |
| `Representative ARTIST mismatch` | Folders in the same group show different values in the `ARTIST` column. |
| `.bmx/.txt collision` | Same-name `.bmx`, `.pmx`, or `.txt` files exist in more than one folder and differ in content. The `STATUS` tooltip explains what happens to them when the folders are merged. |

`Representative TITLE mismatch` and `Representative ARTIST mismatch` appear before verification in both the duplicate file check and the split placement check. The comparison distinguishes case, full-width and half-width characters, and whitespace. Two empty values match. An empty value and a nonempty value differ. You can also filter by notes. Enter `status:"Representative TITLE mismatch"` in the search box to show matching groups or in the exclusion box to hide them.

The basic steps are as follows.

1. Press `Select all shown`, or check the target groups in `SELECT`.
2. Press `Verify selected groups`. When verification finishes, the result is shown in `STATUS` and the verified groups are unchecked.
3. Check the groups to organize. To organize only the `Safe` groups, enter `status:Safe` in the search box to filter the list, then press `Select all shown`.
4. Change `KEEP` if needed.
5. Press `Organize selected groups`, review the confirmation dialog. If the selection includes a `Caution` or `Unchecked` group, check `Continue organizing caution or unchecked groups`. Press `OK` to proceed.

`Verify selected groups` only reads and compares the contents of each folder; it does not change any file. The result is shown in `STATUS`.

| `STATUS` | Meaning |
| --- | --- |
| `Unchecked` | Not verified yet. |
| `Safe` | Nothing was found that gets in the way of merging. |
| `Caution` | The group can be merged, but there is something you may want to review. |
| `Cannot merge` | The group cannot be organized. `SELECT` cannot be checked. |

The reasons are as follows. `STATUS` lists every applicable reason separated by commas, such as `Caution: parent directory reference, files with different content`.

| Reason | Level | Description |
| --- | --- | --- |
| `parent directory reference` | `Caution` | A chart to be moved refers to audio or other files outside its folder with `..`. The reference may break after merging. |
| `same audio name, different extension` | `Caution` | For example, if one folder has only `foo.wav` and another has `foo.ogg` at the same relative location, a chart may play a different audio file after merging. If every folder containing that audio name already has the same set of formats, this warning does not appear. A same-name WAV and OGG that are judged equivalent with `Check WAV/OGG collisions for equivalence` are also excluded from this warning. |
| `files with different content` | `Caution` | Files with the same name have different content. The folders may be works that use different audio. |
| `no identical files shared` | `Caution` | When folders that share a file with identical content are connected to each other, the folders in the group do not all connect and split into separate sets. Unrelated works may be mixed in. Folders that have no files other than charts and `.bmx`, `.pmx`, and `.txt` files are not considered. |
| `chart folder inside` | `Caution` | A folder to be moved contains another folder with charts. That folder is moved as well. |
| `contains a link` | `Cannot merge` | A folder contains a symbolic link or junction. |
| `registered root` | `Cannot merge` | Two or more folders in the group are registered as BMS directories. When there is only one, that folder is fixed as `KEEP`. |
| `nested folders` / `overlaps another group` | `Cannot merge` | Folders in the group, or a folder in another group, are in a parent-child relationship. |
| `file/folder name conflict` | `Cannot merge` | The same name is a file in one folder and a folder in another. |
| `unreadable items` | `Cannot merge` | Some items could not be checked because of permissions or read failures. Use `Verify this group` from the context menu to check again. |

When comparing content, same-name files with different sizes are treated as different; files with the same size are read and compared. When content is read, audio files (WAV, OGG, MP3, FLAC) and still images (PNG, BMP, JPG, JPEG) are read in full. Videos up to 192 KiB and other files up to 32 MiB are also read in full. Above those limits, only the beginning, middle, and end are read. `.bmx`, `.pmx`, and `.txt` files are compared in the same way.

`Quick check for speed` is disabled by default. When you check it, files whose size and modified time are exactly the same are treated as identical without being read, which makes verification faster. The check box tooltip also gives this explanation.

> [!CAUTION]
> Content comparison does not guarantee that whole files are identical. Partial comparisons can miss differences outside the sampled regions. While `Quick check for speed` is enabled, files with different content may be judged identical. Files with the same name, size, and modified time almost always have the same content, but a file whose content has changed through corruption is missed. With old BMS packages, mismatches that appear to be audio files corrupted by a single flipped bit have actually been found, depending on where the files were obtained. Leaving it disabled is recommended when you handle old BMS packages.

`Check WAV/OGG collisions for equivalence` is a check below the search box row. It is enabled by default. When it is enabled and you press `Verify selected groups`, a same-name WAV and OGG that collide are both read and compared by waveform to judge whether the OGG was converted from the WAV. The files are decoded for the comparison, so verification takes longer. Only names that have just WAV and OGG are judged; a name that includes mp3 or flac is not judged.

A name judged equivalent is removed from `same audio name, different extension`. When every colliding WAV and OGG in a group was judged equivalent, `STATUS` gets the `WAV/OGG equivalent` note, and becomes `Safe (WAV/OGG equivalent)` if nothing else gets in the way. A group that still has even one collision that is not equivalent keeps `same audio name, different extension`. The `STATUS` tooltip shows how many names were judged equivalent.

When some names were not judged equivalent, the `STATUS` tooltip shows the count for each reason, such as `Breakdown: Length differs (comparison stopped) 5, Insufficient correlation 3`. When the OGG or the WAV looks like a lower-quality version, it also shows the number of such names, such as `Quality hints: OGG has a low bitrate 3`.

| Reason | Description |
| --- | --- |
| `WAV cannot be decoded`, `OGG cannot be decoded` | The file could not be read as audio. A file with the `.wav` extension whose content is not uncompressed PCM becomes `WAV cannot be decoded`. |
| `Channel count differs`, `3 or more channels` | A mono and stereo pair, or audio with three or more channels. |
| `Unsupported sample rate pair` | The sampling rates differ, and the pair is not a 48 kHz WAV with a 44.1 kHz OGG. |
| `Length differs (comparison stopped)` | The lengths differ beyond the tolerance. The waveforms are not compared. |
| `Length differs, excess is audible (comparison stopped)` | The length difference is within the tolerance, but the extra part of the longer file contains sound. The waveforms are not compared. |
| `Only one side is silent` | Only one of the files is silent. |
| `Low-band waveform mismatch`, `Insufficient correlation`, `Volume difference`, `Per-segment volume difference` | The waveform or the volume differs beyond the change caused by conversion. |
| `Non-finite values` | The audio data contains values that cannot be treated as numbers. |
| `Read failure` | The file could not be opened or read. |

| Quality hint | Condition |
| --- | --- |
| `OGG has a low bitrate` | The OGG is at least one second long and its average bitrate is below 96 kbps for stereo or 48 kbps for mono. |
| `WAV is 8-bit` | The bit depth of the WAV is 8 bits. |
| `WAV has a low sample rate` | The sampling rate of the WAV is below 44.1 kHz. |
| `OGG sample rate is lower than WAV` | The sampling rate of the OGG is lower than that of the WAV. |
| `Only the WAV is mono`, `Only the OGG is mono` | Only one of the files is mono. |

Choosing `Copy inspection details` from the context menu copies the inspection result of every WAV and OGG pair in the groups of the selected rows to the clipboard. The text is tab-separated with a header on the first line, so you can paste it straight into a spreadsheet. Every pair is included, including pairs judged equivalent.

| Columns | Description |
| --- | --- |
| `FOLDER`, `NAME` | The `KEEP` folder and the colliding name. |
| `RESULT`, `REASON`, `QUALITY_HINT` | The judgment (`Equivalent`, `Not equivalent`, or `Read failure`), the reason it is not equivalent, and the quality hints. |
| `WAV_PATH`, `WAV_FORMAT`, `WAV_BITS`, `WAV_RATE`, `WAV_CHANNELS`, `WAV_FRAMES`, `WAV_SECONDS`, `WAV_BYTES` | The full path, format (`PCM`, `FLOAT`, or the format tag otherwise), bit depth, sampling rate, channel count, frame count, duration in seconds, and file size of the WAV. |
| `OGG_PATH`, `OGG_RATE`, `OGG_CHANNELS`, `OGG_FRAMES`, `OGG_SECONDS`, `OGG_BYTES`, `OGG_KBPS` | The full path, sampling rate, channel count, frame count, duration in seconds, file size, and average bitrate (calculated from the file size and duration) of the OGG. |
| `FRAME_DIFF`, `EXCESS_SILENT` | The difference in frame count (OGG − WAV), and whether the extra part of the longer file is silent. |
| `CORRELATION`, `VOLUME_DB`, `LOW_VOLUME_DB`, `LOW_ERROR_1K`, `LOW_ERROR_4K`, `SEGMENT_MIN_DB` | For pairs whose waveforms were compared: the correlation, the volume difference (overall and at 4 kHz and below, in dB), the low-band waveform error (at 1 kHz and below and at 4 kHz and below; above 1 means not equivalent), and the smallest per-segment volume difference (in dB). |

For pairs whose waveforms were not compared (a file that cannot be decoded, a length difference, and so on), the comparison columns are empty. When no selected group was verified with `Check WAV/OGG collisions for equivalence` enabled, a message tells you that there is nothing to copy.

The tolerance of the judgment is based on the change in sound caused by converting to Ogg Vorbis at about 128 kbps. The following differences are treated as part of the conversion and can be judged equivalent.

| Difference | Range that can be judged equivalent |
| --- | --- |
| Sound quality | The change caused by converting to Ogg Vorbis at about 128 kbps or higher. A lower-quality OGG may not be judged equivalent. |
| Sampling rate | A 44.1 kHz OGG paired with a 48 kHz WAV. |
| Length | A difference only in the length of the silence at the end, where the OGG is up to 1152 samples longer or up to 128 samples shorter. |

`Collision cleanup` is the combo box on the same row. It sets which of a colliding same-name WAV and OGG `Organize selected groups` keeps. It applies to every colliding WAV and OGG name in verified groups, whether or not the pair was judged equivalent. Only pairs of WAV and OGG are covered. Names that include mp3 or flac are not cleaned up.

| Choice | Description |
| --- | --- |
| `Keep both` | The default. Neither the WAV nor the OGG is cleaned up, and merging follows the usual rules. |
| `Keep OGG` | For each colliding name, the WAV in the `KEEP` folder is deleted. |
| `Keep WAV` | For each colliding name, the OGG in the `KEEP` folder is deleted. |

> [!CAUTION]
> When `Collision cleanup` is `Keep OGG` or `Keep WAV`, `Organize selected groups` deletes the file of the other format for each colliding name found by verification where the `KEEP` folder has both the WAV and the OGG. Pairs that were not judged equivalent also keep only one file, so a different sound may be lost. Verify with `Check WAV/OGG collisions for equivalence` enabled, and check the contents of groups whose `STATUS` still shows `same audio name, different extension` before organizing them. Equivalence is judged by comparing waveforms, so a different sound that is too similar to tell apart by ear may also be judged equivalent. Groups that were not verified keep both. The confirmation dialog shows how many groups keep one format and how many include pairs not judged equivalent.

`Delete` is the combo box at the end of the same row. It sets how `Organize selected groups` deletes files: duplicate charts in the same folder, and the audio of the format that `Collision cleanup` does not keep.

| Choice | Description |
| --- | --- |
| `Move to Recycle Bin` | Deleted files are moved to the Recycle Bin. |
| `Delete permanently` | The default. Files are deleted without using the Recycle Bin. This can be faster when you organize a large number of audio files. |

> [!CAUTION]
> Files deleted with `Delete permanently` do not go to the Recycle Bin and cannot be restored. The confirmation dialog also shows a warning. Keep copies of any files you need before organizing.

The values of `Check WAV/OGG collisions for equivalence`, `Collision cleanup`, and `Delete` are kept per list until you close the application. `Delete` returns to `Delete permanently` each time the application starts.

`Organize selected groups` processes the shown, checked groups in order. The confirmation before it runs is shown even when confirmation messages are turned off. For a group with two or more folders, every folder other than `KEEP` is merged into the `KEEP` folder. Files are moved and overwritten by the same rules as [Merge Duplicate Folders](#merge-duplicate-folders). Then, for duplicate charts in the same folder, one is kept and the rest are deleted by the method chosen with `Delete`. For a group with only one folder, only this duplicate-chart cleanup is performed. The chart to keep is chosen in the same way as in [Continuous Cleanup with `Ctrl + G`](#continuous-cleanup-with-ctrl--g).

A progress dialog is shown during processing, and other operations are unavailable. Pressing `Cancel` stops after the group being processed is finished. When processing ends, the numbers of completed, partially completed, skipped, failed, and unprocessed groups are shown, together with the numbers of charts and audio files deleted. Up to 20 groups other than completed ones are listed, with the reason for a skip or failure. Verification results of groups that were not affected by the operation are kept. The organized groups are unchecked, even when they remain in the list.

Other operations are as follows.

- Filtering with the search box shows every row of a group when at least one row matches. Entering a condition in the exclude box to its right removes every row of a group from the list when at least one row matches. Both accept `path:`, `folder:`, `title:`, `artist:`, and `status:`. `Select all shown`, `Verify selected groups`, and `Organize selected groups` apply only to the shown groups.
- Both boxes suggest available fields when empty. After `status:`, you can choose a stage, reason, or note in the current display language. Suggestions are available even when the list shows no results.
- Clicking a column header sorts by group. Rows inside a group are always in path order.
- When you register folders with `Preferred destinations...` and confirm, for every group, a folder that is the same as or under one of them becomes `KEEP` when it is the only such folder in its group. The registered folders are kept until you close the application.
- Double-clicking a row moves to that folder in the duplicate-file-check tree.
- From the context menu, you can `Check`, `Uncheck`, `Verify this group`, [`Audio comparison`](#compare-wav-and-ogg), or `Copy inspection details` for the groups of the selected rows, and `Open in Explorer` for the folders. The `Space` key also toggles the check mark. Clicking a `SELECT` or `STATUS` cell selects every row of that group.

### Split Placement Check

This view finds songs whose files are split across several folders and lets you merge those folders together. Duplicate file check finds folders that contain the same chart (charts whose MD5 matches). Split placement check finds folders that share many audio file names even when they have no chart in common. It is useful, for example, when only the additional charts of a song are stored in a separate folder.

> [!CAUTION]
> The results are merge candidates. The check does not read the audio files and compares file names only, so different songs can appear as candidates. Before organizing, check the contents with `Verify selected groups` in the merge candidates list.

Selecting `Split placement check` in the left tree starts the search. A progress dialog is shown during the search, and `Cancel` stops it. No result is shown when you cancel. When the search finishes, the candidate groups appear in the tree. Selecting `Split placement check` shows all candidates, selecting a group shows that group, and selecting a folder shows the charts in that folder.

Two folders become candidates when all of the following are true. Folders connected through candidates are put into one group. 95% and 10 folders are the default values and can be changed in [Adjust the Search Conditions](#adjust-the-search-conditions).

- Each folder has at least 10 audio files that are used for the comparison.
- At least 95% of the audio names in the folder with fewer audio files also exist in the other folder.
- The two folders have no chart in common. Use duplicate file check for folders that contain the same chart.

Audio names are compared as the path relative to the folder, without the extension. `sound/kick.wav` and `sound/kick.ogg` are the same name; `kick.wav` and `sound/kick.wav` are different names. The following audio files are not used for the comparison.

- `preview`, `_preview`, and `__preview` directly under the folder
- Audio names that exist in more than 10 folders. This keeps folders that only share names used by many works, such as `01.wav`, out of the candidates.
- Audio files inside a child folder that has its own charts

When the library changes, for example by deleting or moving charts or by installing packages, the result is discarded and the groups disappear from the tree. Click `Split placement check` again to search again.

#### Merge Candidate Folders

Folders are merged from `Merge candidates` at the top of the tree. Reading the list and using `Verify selected groups` and `Organize selected groups` work the same way as in [Organize Multiple Groups from Merge Candidates](#organize-multiple-groups-from-merge-candidates) for duplicate file check. Only the following points differ.

- Groups whose `STATUS` is `Unchecked` cannot be organized. If you press `Organize selected groups` while an `Unchecked` group is checked, a message asks you to verify first and nothing is organized. Run `Verify selected groups` before organizing.
- When organizing finishes, the search runs again automatically. `KEEP` and the verification results of groups that were not affected are kept.
- The check marks, `KEEP`, verification results, the conditions in the search and exclude boxes, the folders registered with `Preferred destinations...`, and the values of `Check WAV/OGG collisions for equivalence`, `Collision cleanup`, and `Delete` are kept separately from the merge candidates list of duplicate file check.

In the split-placement-check tree, `Merge to` in the folder context menu and `Ctrl + G` are not available.

#### Adjust the Search Conditions

When there are too many candidates, or a pair you expect does not become a candidate, change the search conditions above the operation buttons of the merge candidates list and search again. `Merge candidates` is shown even when there are no candidates.

| Item | Default | Description |
| --- | --- | --- |
| `Share rate` | 95% | The share of audio names that must be common for a pair to become a candidate. Choose from 50 to 100% in steps of 5%. Raising it reduces the candidates; lowering it also finds versions where some audio files were replaced. |
| `Folder count treated as generic names` | 10 | Audio names that exist in more folders than this number are not used for the comparison. Choose from 2 to 100. Raise it when you have many copies of the same song and that song does not become a candidate. Lower it when unrelated folders are put into one group. |
| `Share rate basis` | `Folder with fewer audio files` | With `Folder with fewer audio files`, a pair becomes a candidate when the share rate is met for the folder that has fewer audio files. With `Both folders`, the share rate must be met from both folders. Choose it to exclude pairs where a large folder merely contains the audio of a small folder. |

Choosing a value does not change the result. Press `Search again` to search with the chosen values. While the chosen values are not applied yet, `Search again` is shown in bold. After searching again, the check marks, `KEEP`, and verification results are kept for groups whose folders and charts did not change.

The applied values are kept until you exit the app and return to the defaults at the next start. Searches started from the left tree and the search after organizing also use the applied values.

### Duplicate Audio Check

This view finds chart folders that contain the same audio name as both WAV and OGG (for example `foo.wav` and `foo.ogg`) and lets you keep only one format. It is useful for works where both the WAV version and the OGG version were installed into the same folder. It does not merge folders.

Selecting `Duplicate audio check` in the left tree starts the search. A progress dialog is shown during the search, and `Cancel` stops it. No result is shown when you cancel. When the search finishes, the folders that contain a same-name WAV and OGG appear in the tree. Selecting `Duplicate audio check` shows all folders that were found, and selecting a song title or a folder shows the charts in that folder.

A pair is a WAV and an OGG in the same folder whose names match without the extension. Subfolders of a chart folder are searched too, so `sound/kick.wav` and `sound/kick.ogg` count as one pair. mp3 and flac files are not covered and are never changed.

When the library changes, for example by deleting or moving charts or by installing packages, the result is discarded and the folders disappear from the tree. Click `Duplicate audio check` again to search again.

#### Organize Audio from Cleanup Candidates

Selecting `Cleanup candidates` at the top of the tree lists the folders that were found, one per row. The search and exclude boxes and the check marks work the same way as in [Organize Multiple Groups from Merge Candidates](#organize-multiple-groups-from-merge-candidates) for duplicate file check. From the context menu, you can `Check`, `Uncheck`, `Check this folder`, [`Audio comparison`](#compare-wav-and-ogg), or `Copy inspection details` for the selected rows, and `Open in Explorer` for the folders. Double-clicking a row moves to that folder in the tree. There is no `KEEP` column because folders are not merged.

| Column | Description |
| --- | --- |
| `SELECT` | The check mark for folders to check or organize. |
| `STATUS` | The result of the check. It is `Unchecked` before you check the folder. |
| `CONFLICTS` | The number of same-name WAV and OGG pairs. |
| `EQUIV%` | The percentage of same-name WAV and OGG pairs judged equivalent. Click the heading to sort by percentage. Hover over a value to see the counts of equivalent and non-equivalent pairs and the total. A hyphen (`-`) means the folder is unchecked, cannot be organized, or has no conflicting pairs. |
| `PATH`, `FOLDER` | The path and name of the folder. |
| `TITLE`, `ARTIST` | The representative title and artist of the folder. |

> [!CAUTION]
> Organizing a folder marked `Caution: WAV/OGG not equivalent` keeps only one file of each pair, including pairs that were not judged equivalent, so a different sound may be lost. The confirmation dialog shows the number of folders marked as caution, and `OK` stays disabled until you tick the box to continue. Check the contents before organizing. Equivalence is judged by comparing waveforms, so a different sound that is too similar to tell apart by ear may also be judged equivalent. Files deleted with `Delete permanently` do not go to the Recycle Bin and cannot be restored.

Organize in the following order.

1. Check the folders you want to organize and press `Check selected folders`. Each same-name WAV and OGG pair is compared by waveform to judge whether the OGG was converted from the WAV. The method and the differences treated as equivalent are the same as for `Check WAV/OGG collisions for equivalence` in the merge candidates list (see [Organize Multiple Groups from Merge Candidates](#organize-multiple-groups-from-merge-candidates)).
2. Review `STATUS`.

   | `STATUS` | Meaning |
   | --- | --- |
   | `Safe (WAV/OGG equivalent)` | Every pair was judged equivalent. |
   | `Caution: WAV/OGG not equivalent` | Some pairs were not judged equivalent. The tooltip of `STATUS` lists the names with their reasons, the count for each reason, and the quality hints. |
   | `Cannot organize: Link`, `Cannot organize: Unreadable` | The folder is a link, or the folder or its audio could not be read, so it cannot be organized. |

3. Choose the format to keep with `Collision cleanup` (`Keep OGG` or `Keep WAV`). The default is `Keep OGG`.
4. Choose how files are deleted with `Delete` (`Move to Recycle Bin` or `Delete permanently`). The default is `Delete permanently`.
5. Check the folders to organize again and press `Organize selected folders`. When you press `OK` in the confirmation dialog, the files of the other format are deleted by the chosen method.

The reasons for not being judged equivalent, the quality hints, and the columns written by `Copy inspection details` are the same as in the merge candidates list (see [Organize Multiple Groups from Merge Candidates](#organize-multiple-groups-from-merge-candidates)). The `FOLDER` column contains the folder of the row.

Folders are unchecked when their check finishes. If you press `Organize selected folders` while a folder whose `STATUS` is `Unchecked` is checked, a message asks you to check it first and nothing is organized. Folders that have been organized disappear from the list.

The check marks, check results, the conditions in the search and exclude boxes, and the values of `Collision cleanup` and `Delete` are kept separately from the merge candidates lists of duplicate file check and split placement check. The values of `Collision cleanup` and `Delete` are kept until you close the application, and `Delete` returns to `Delete permanently` each time the application starts.

### Compare WAV and OGG

After running a check in Duplicate File Check, Split Placement Check, or Duplicate Audio Check, choose `Audio comparison` from the context menu of a candidate row. The `Inspection results` table in the middle lists non-equivalent pairs first. Select a pair to load its audio and waveforms under `Sample comparison`. Expand `Inspection details` to view and copy file properties, inspection measurements, and full paths for WAV and OGG.

To listen to a sample, select `A: WAV` or `B: OGG` and press `Play` (▶). While audio is playing, switch between A and B to hear the other side from the same position. Press the play button again to pause and hold the position. Press `Stop` (■) or let playback finish to return to the start. Choose `Side by side`, `Overlay`, or `Difference` to change the waveform display. To hear both sides at a similar level, turn on `Match volume`. This changes only the playback volume.

In `Chart comparison` below the table, you can hear what the whole chart would sound like after keeping WAV or OGG. Select a chart, choose `A: Keep WAV` or `B: Keep OGG`, and press `Play`. The first time, both versions are prepared and the selected side starts playing. You can follow the progress and press `Stop` to cancel. Once prepared, the same chart is ready to play again after stopping. Preparing a long chart requires free space in the temporary folder.

Selecting another sample in the same group keeps the chart playing. When the chart finishes, the last sample you selected loads. To hear the sample sooner, choose A or B under `Sample comparison` and press `Play`. Using this window leaves the original files and inspection results intact.

### Resource Shortage Check

![Resource Shortage Check](img/manual/en/maintenance-resources.png)

This view checks missing WAV, BGA, video, image, and similar resources. `Resource shortage check` in the tree lists charts with any missing resource. Its child `Missing audio` lists only those whose WAV coverage is below 100%. Neither lists charts added to the ignore list; use `Ignore list` to see them.

`WAV`, `BGA`, and `MOVIE` show existing / required files used by the chart. Multiple IDs referencing the same file count once, and unused definitions are excluded. All files defined for the same used ID are checked, without excluding conditional branches or LNOBJ references. For example, three existing files out of four required files give 75%. A category with no used files shows `-`. Empty names, extension-only names and images of unknown type are excluded. Invalid paths with a filename count as individual missing requirements. A chart with no audio requirements is not treated as missing audio. `-` also appears when the chart or resources cannot be checked.

`-` also appears before a check or when coverage cannot be determined. IDs without a resource definition are excluded from missing-resource checks. Rescanning also updates older saved counts to the used-file basis.

An explicitly specified invalid auxiliary image path or parent-folder reference (`../`) in BMSON also produces a missing-image warning. When the audio meets the minimum completeness, requiring images, videos and other used resources keeps the package pending when ON and permits automatic new installation when OFF.

`Rescan all charts` is an explicit heavy operation. Ordinary startup does not revalidate resources for all charts. After adding missing resources externally, follow [Maintenance Troubleshooting](#maintenance-troubleshooting) to update their status.

## Play Log

![Play Log](img/manual/en/play-history.png)

Open `Play Log` in the lower tree to see history from the source selected in [Player Integration](#player-integration).

### Displayed History

With LR2 selected as the source in LR2 linked mode, the view shows play logs recorded in LR2's score DB. To use LR2 play logs, install them first from [LR2 Play Log in the settings dialog](#lr2-play-log). **For LR2, only plays made after installation are shown. Past plays made before installation cannot be restored as play-log rows.**

With beatoraja selected as the source, the view shows update history for the selected beatoraja player.

BMZ Player shows single-chart plays from the selected profile with autoplay off. These include failed plays, plays that set no new best, plays under other rules or in BATTLE, and BMZ plays restored from IR. To find a chart you no longer own, enter `hash:` or `sha256:` followed by the SHA-256 saved with the play.

Scores and play history are loaded together at startup and when the score source, player, or DB path changes. Installing, repairing, or deleting LR2 play logs also reloads them. Play Log and the lamp viewer use these loaded results. Changing periods, search conditions or display targets, or reinitializing the library does not reload external scores; new plays appear at the next load. Playlist membership and ownership continue to follow current library information.

### Periods and Unfinalized / Diagnostics

Choose `All`, `Today`, `Yesterday`, `Recent 7 Days`, `Recent 30 Days`, `By Date`, or `Unfinalized / Diagnostics`. `By Date` lets you choose a year, month, or day. Periods use local midnight boundaries, and recent 7/30-day ranges include today.

`Unfinalized / Diagnostics` is an LR2-only view of rows with potentially inconsistent history. See [What Is Unfinalized / Diagnostics?](#what-is-unfinalized--diagnostics).

### Summary

The dedicated summary row below the list header shows judgment count, play count, playtime, SCORE / BP / COMBO / CLEAR updates, and a compact clear breakdown such as ASSIST, EASY, NORMAL, HARD, and FC. beatoraja and BMZ Player also show an `EXH` card for EX HARD clear updates. Clicking an update-type or clear-breakdown card filters the list by that condition.

Multiple selected cards are combined with OR, and the card filter is combined with the search box by AND. Selected cards are visually highlighted; click them again to clear the card filter.

For LR2, playtime and judgment count are calculated from eligible records remaining in the filtered list. For example, filtering 60-second and 120-second records down to the 60-second record changes playtime from 3:00 to 1:00.

For beatoraja, judgment count, play count, and playtime are values for the period selected on the screen. They do not change when the search box, summary cards, or the top-right drop-down reduces the visible row count. If beatoraja period-summary data cannot be read, the value is shown as `-`. For loading problems, check the [logs](#logs--bug-reports).

#### BMZ Player Judgment Count, Play Count, and Playtime

The judgment count, play count, and playtime cards cover the entire profile for the selected period. Their values stay the same when you filter the list by a search, card, or display target. The judgment count includes all six judgments from PGREAT through empty POOR. Update cards count improvements recorded on single-chart plays.

| Period | Records included |
| --- | --- |
| `All` | BMZ Player’s totals, including imported totals and assists that have no individual play records. |
| `Today`, `Recent 7 Days`, `By Date`, and other date ranges | Recorded BMZ plays with autoplay off, plus daily totals imported from beatoraja and its variants for days wholly within the period. Each course stage counts once. |

`By Date` lists days that have single-chart plays. When you open one of those days, the cards also include its course stages and imported daily totals.

For a date range, BeMusicSeeker estimates playtime from the chart length for a completed play. Early exits and FAILED plays use the recorded ending position. It adjusts for the speed saved in the replay and assumes normal speed if none is available. For example, reaching the one-minute mark at double speed counts as 30 seconds.

BMZ Player can mark a course stage that fell short of a full combo as `NO PLAY`. The stage counts as a play. If its ending position is missing, its duration is unknown. The card adds the durations it can determine and any playtime from imported daily totals. If there are plays in the period and neither source provides a duration, it shows `-`. A known total of zero seconds or a period with no plays displays `0:00`.

### Reading Rows

Play-log rows show best-update transitions such as `old -> new` for SCORE, BEST DJ, BEST RATE, BP, COMBO, and CLEAR. CLEAR uses compact labels such as `NP`, `EASY`, `NORMAL`, `HARD`, `EXH`, and `FC`; CLEAR and BEST DJ color the source, arrow, and destination separately when the row is not selected. Initial BP values are shown as the value only. `TYPE` can contain multiple update kinds, such as `score bp clear`; `play` is used only when no more specific update kind applies. LR2 `OP HISTORY` shows newly achieved option history by name.

For BMZ Player, `PLAY CLEAR`, `PLAY EXSCORE`, `PLAY BP`, and `PLAY COMBO` show the result of that play. Right-click a column header to show any hidden columns.

For beatoraja, only rows where a best value was updated are shown. Plays without an update, including interrupted plays, do not become list rows.

### Display Target and FOLDER

The drop-down menu at the top-right of the Play Log view switches the display target and how the FOLDER column is projected. `All` shows all history rows in the range selected in the period tree. `Preset: <name>` filters the rows to charts included in the playlists selected in `Play Log FOLDER Display Presets`, and the FOLDER column shows each playlist symbol plus level. `FOLDER: <name>` does not filter rows; it keeps the rows selected by the period tree and search box, and only projects the FOLDER column using that preset. Charts outside the preset have an empty FOLDER value. Selecting a single playlist filters to charts in that playlist and shows the playlist folder name in the FOLDER column. The last selected display target is saved and automatically selected again on the next startup when the same item is available.

History and archived dates cover single charts, including charts you do not own. All matching records in the selected period can be displayed and searched without a row limit.

### Play Log Context Menu

The play-log context menu uses the same configured `Open web pages` entries, order, and chart-kind rules as the normal list. Hash-only rows expose those entries; rows resolved to a local chart can use `Open with a program`. Explorer and chart viewer operations are also available. To copy MD5 or SHA256, show the `MD5 HASH` / `SHA256` columns from the header context menu, then use `Ctrl + C` for the current cell or `Ctrl + Shift + C` for the selected rows.

Play-log rows that resolve to owned charts can be dragged onto a non-externally-synced playlist body or folder to add them. If the selection includes unresolved rows, that drag is not accepted as a playlist add operation.

### Notes for beatoraja

The selected score player's folder must contain `scorelog.db`. History is read-only and shows best updates for SCORE / CLEAR / BP / COMBO. BEST DJ / BEST RATE are shown when note counts are available.

Judgment count, play count, and playtime come from daily totals in `score.db` for the selected period. They may differ from the row count after searching or card filtering. These values are `-` under `Unfinalized / Diagnostics`.

### When a settings operation cannot finish

If BMS directories or output locations report an incomplete save, return to that section and apply it again. You can revise the paths there if a folder has moved or disappeared. Unrelated normal settings can still be saved. Closing and reopening Settings keeps the information needed to finish that operation; it does not undo completed changes.

If BeMusicSeeker cannot save ordinary settings, your changes remain in effect while the app is running. Check that you can write to the `config` folder, then retry from the notice in Settings or the main window. If saving still fails when you exit, you can retry, exit without saving, or cancel the exit. If you exit without saving, the next session starts with the last saved values.

If processing is incomplete after a beatoraja change, retry from that same section.

## Backup / Uninstall

### Playlist Backup and Restore

In the `Backup` settings category, click `Backup playlists` and choose where to save the SQL file. The default filename is `BeMusicSeeker_backup.sql`. This backup contains playlists, not actual chart or audio files.

> [!CAUTION]
> Restoring replaces current playlists with the backup contents. Back up playlists you want to retain to another file before restoring.

Click `Restore playlists`, confirm, and select the saved SQL file. The application exits after restoration; start it again afterward.

### Automatic LR2 File Backups

> [!CAUTION]
> Choose a destination folder dedicated to this feature. Folders directly inside it named with a date on or before today (`yyyy-MM-dd`) may be deleted during backup rotation, regardless of who created them or what they contain.

In LR2 linked mode, enable `Backup and optimize LR2 data` in `Backup`. If no existing destination folder is set, a folder selection opens when you enable it. Choosing a folder saves the option and the destination together and shows that backups start from the next startup. Cancelling the selection leaves the option off. You can also choose the destination with `Browse` before enabling the option, and turning the option off keeps the destination. Then select `config.xml`, `song.db`, and score databases as needed. Schedule choices are daily, weekly, and monthly; retention is `1`–`10` generations.

When the schedule is due at startup, files are saved in a `yyyy-MM-dd` folder under the destination. A date is saved only once; older generations exceeding retention are removed. Successful backup also optimizes the databases. Saving the setting does not run a backup immediately, so make manual copies when you need protection just before an operation.

Folders dated in the future are excluded from scheduling, retention counts, and deletion until the current date reaches them. The total number of folders may therefore exceed the configured retention count.

> [!CAUTION]
> If score databases are selected for backup and the `Score` folder itself or any folder inside it is a folder link (such as a junction), the entire backup attempt fails. If database optimization cannot be completed after saving, a warning is shown and the saved backup is retained.

To restore, close BeMusicSeeker and LR2, then copy the required date folder's files back to their original locations.

### Protecting Application Settings and the BMS Library

With the application closed, copy `config/user.config` and, in standalone mode, `data/song.db`. Restore by copying them back while the application is closed. In LR2 linked mode, also protect `song.db`, the selected LR2 configuration file (`config.xml` or `config.xmh`), and each player's `score.db`.

Back up the BMS library itself regularly to another drive or location. Versioned or differential backups can help recover accidental deletion while reducing storage cost.

### Uninstalling Application Data

> [!CAUTION]
> Removing data from LR2 databases cannot be undone. Close LR2 and copy any `song.db` and player `score.db` files you need before proceeding.

Use `Advanced settings` → `Danger zone` in settings.

| Operation | Result |
| --- | --- |
| Disable / delete LR2 play log… → Remove triggers only | Stop future recording and retain existing history. |
| Disable / delete LR2 play log… → Delete tables and triggers | Stop future recording and delete existing play-log history. |
| Remove BeMusicSeeker data… | Remove BeMusicSeeker-managed data from the LR2 song database. Stop running tasks before removal and exit the application whether removal succeeds or fails. |

To remove the portable application itself, save needed settings, databases, and backups elsewhere, close the application, and delete its installation folder.

## FAQ / Troubleshooting

### Logs / Bug Reports

Logs are written by default to `log/application.log` and `log/install-performance.log`. Initialization, DB loading, file scanning, playlist synchronization, and similar information are recorded without a special launcher.

For how to read logs, see [BeMusicSeeker INFO Log Guide](log-level-info-guide.md).

When log files grow, older files are rotated under `log/archive/`. For bug reports, start by checking the latest `log/application.log` and `log/install-performance.log`.

### Startup / Initialization

#### A Registered Folder Is Unavailable

At startup, BeMusicSeeker checks every registered BMS directory regardless of the `Scan BMS files and component files at startup` setting. In LR2-linked mode, it also checks the normal, additional, and root folder custom output destinations. If any location cannot be found or accessed, initialization stops and a warning identifies the location. Unavailable registrations are not removed automatically.

If an external or network drive is temporarily disconnected, reconnect it. If a registered location is incorrect, correct BMS directories under `General` and custom folder output destinations under `Playlist` in Settings. If you have not yet created a folder at the intended location, create it; if access is denied, check its permissions. Creating an empty folder does not restore the charts that were previously stored there.

After correcting the problem, confirm the corrected sections in Settings and press `Start with this environment` to retry initialization. You can also reconnect the drive and restart the application. For this check, both BMS directories and LR2 custom output destinations only need to be readable.

#### Startup Asks You to Check Settings

If a required setting has a problem at startup or when you press `Start with this environment`, "Please check that the setting is correct." is shown followed by each setting that needs correction as "Page: reason". After you close the message, the same entries are listed under `Settings that need attention` in the Settings dialog. At startup, the Settings dialog opens after you close the message; if you pressed `Start with this environment`, they appear in the Settings dialog that is already open. Go to each field from its entry, correct it, and press `Start with this environment` to retry initialization.

#### Startup or Initialization Is Slow

- Install Everything 1.5 (x64) and check that it can search your BMS folders.
- A first build, empty DB, or large changes to BMS folders take longer than usual.
- A warning appears when Everything is unavailable and ordinary file searching is used. Check the search locations and connections.
- If no charts are found while songs remain in the existing DB, the update is skipped with a warning. Check that the BMS directories point to your song folders.

If the problem remains, check the logs described in [Logs / Bug Reports](#logs--bug-reports).

### Download / Install

#### Where Are Downloaded Files and Temporary Extraction Files Stored?

When importing playlist URLs in bulk or collecting selected charts, BeMusicSeeker creates downloaded files and temporary extraction files in its managed temporary folder. By default, this is in the Windows temporary area, usually under `%TEMP%` on the C drive. When importing many URLs or large main packages, make sure the C drive has enough free space, or specify a folder on another drive in `Advanced` → `Temporary folder` in Settings. See [Temporary Folder Location](#temporary-folder-location) for how to specify it.

If the specified folder cannot be used at startup, for example because its drive is not connected, BeMusicSeeker shows a warning and uses the default location. The setting is not changed, so the specified location is used again when you restart after the folder becomes available.

#### When Are Temporary Files Deleted?

Archives downloaded by URL import are deleted after successful extraction. Extracted folders remain while needed for installation or Pending during the current run. They are cleaned up when no longer needed during processing, and any remaining folders are deleted at shutdown. When `Clean up the temporary folder automatically` is on (the default), this includes folders shown in Pending. When it is off, they are kept, so delete them with `Delete temporary files...` when you no longer need them. See [Temporary File Cleanup](#temporary-file-cleanup). This cleanup does not delete source folders or source archives you select directly. When the setting is on, old temporary files left by forced termination are cleaned up on the next startup. However, if you change the [temporary folder location](#temporary-folder-location) to a different folder, files left in the previously specified folder are not cleaned up.

> [!CAUTION]
> Delete only folders whose names start with `session-`. The `BeMusicSeeker` folder may contain files other than temporary files.

To remove the leftover temporary files, close BeMusicSeeker, open the `BeMusicSeeker` folder in the previously specified folder, and delete the folders whose names start with `session-`.

#### Does Removing an Item from Pending Delete the Actual Files?

Ordinary user folders and manually selected source archives are not deleted by `Remove from list` alone. To delete actual files, use `Move to Recycle bin` or `Delete permanently` under `Delete file` in the context menu. However, if the package was created in BeMusicSeeker-managed temporary storage by URL import or a similar flow, removing it from Pending also deletes the temporary files when `Clean up the temporary folder automatically` is on (the default).

### Playlists / External Sites

#### Cannot Retrieve Data from External Services

IR and source searches depend on external services. Check whether the destination is available and try again later for temporary problems. Service shutdowns or data-format changes can also prevent retrieval. Check the destination and cause recorded in the log.

#### Cannot Generate Recommendations

Check the score source in `Player integration` settings.

- **LR2** — In `General`, check that LR2 linked mode is enabled and that the LR2 directory and configuration XML paths are correct. The ID of the player selected in LR2 determines which score database is used.
- **beatoraja** — In `Player integration`, check the beatoraja directory and player. Open `Details` to see that player's score database path.
- **BMZ Player** — Check the data folder and profile under [BMZ Player Integration](#bmz-player-integration).

Once you have confirmed the score database is readable, reload the table.

#### Playlist `STATUS` Fails

The external difficulty-table URL may be returning 404, 403, timeout, or similar errors. Check the tooltip for `STATUS` in the playlist summary, or `playlist_reload_target_failed` in `log/application.log`.

When beatoraja Table URL import restores a table from cache, `STATUS` still shows the retrieval result for the original URL. Import success and external-sync failure can therefore appear together.

If the external site is temporarily failing, wait and reload later. If the URL has changed, you need to update the URI in playlist properties.

#### JSON Export Fails

Check the destination folders, write permissions, and free space. Close other applications using the files, then export again. If saving the header fails, the data file remains unchanged. If only the header is saved, a partial failure is reported and the existing data file is kept. On a first export, no data file is created.

### LR2 Integration

#### LR2 Cannot Select a Chart

Check whether the chart appears in `LR2 compatibility warnings`. Charts containing chart paths or resource definitions that cannot be represented in CP932 / Shift_JIS, or overly long chart paths / resource reference paths, may fail selection or playback in LR2.

In LR2 linked mode, also check the `Syncing LR2 song.db` state in the status bar. If incomplete or failed work remains, LR2 may be reading an old `song.db`. Use `Resync LR2 song.db data` on the `Player integration` settings page and let synchronization finish before starting LR2.

If you cannot browse folders or open custom folders in the LR2 song selection screen, use `Resync LR2 song.db data` on the `Player integration` settings page. This rebuilds all generated information in the `folder` / `song` tables and restores levels to the values defined in the charts.

#### Table Output Stops Because Output Locations Overlap

The warning "The LR2 folders of the following tables were not output because their output locations overlap with other tables." appears when a table saved by an older version with a hierarchical output name such as `A\B` now has an output location that is identical to, or nested with, another playlist's location under the current single-name rule (`AB`). Only the listed tables stop outputting. Startup, the other playlists' output, and LR2 synchronization continue.

In the playlist `Properties` or the `FOLDER NAME` column of the playlist summary (hidden by default), change the output name of each listed table to a name that does not overlap other output locations. The changed table is output to its new location. The table it overlapped is output the next time its output is needed, such as the next startup, a change to that table, or a playlist reload.

Files left in the old hierarchy (for example `A\B`) are not moved or deleted automatically. If outdated folders remain in the LR2 song selection screen, delete the old hierarchy folders under the output base yourself.

### Play Log Troubleshooting

#### Past LR2 Plays Are Not Shown

The LR2 play log records only plays made in LR2 after the play-log feature has been installed. Plays made before installation cannot be restored in the Play Log view.

#### beatoraja Play-Log Counts or Summary Values Do Not Match the List

The beatoraja list shows only plays where a best value was updated. Judgment count, play count, playtime, and similar summary values are calculated from player daily totals for the selected period. Because of this, they may not match the visible row count or search-result count.

#### Why Does the BMZ Player Total Differ from the Sum of the Days?

`All` includes imported totals without dates and assists for which no individual play records exist. A day shows only results that can be assigned to it. See [BMZ Player Judgment Count, Play Count, and Playtime](#bmz-player-judgment-count-play-count-and-playtime).

#### What Is `Unfinalized / Diagnostics`?

This is an LR2-only diagnostic period. It shows rows that may not be consistent as a single play history item, such as when LR2 exits after updating the score but before updating player data.

### Audio Playback and Conversion

#### Audio Playback or Conversion Fails

For internal playback, check the driver and device in `Audio`, then use `Stop playback and test`. Increase the buffer and test again for dropouts. Check panel volume and mute, and Windows volume when using WASAPI Shared.

For conversion, check the source chart, referenced audio, output folder, and external encoder executable. For integer-range overflow, follow the completion message to reduce gain, or retry with peak normalization and gain 1.0. Logs provide target and cause details.

### Maintenance Troubleshooting

#### Missing Resources Remain Reported After Adding Files Externally

Close BeMusicSeeker before changing charts or resources in the library with external tools. After the changes, start the app and run the library's `Reload`. Once reload finishes, use `Resource scan` → `Rescan` on the affected charts to update missing-resource status. Reload alone may not update that status.

#### File Moving or Merging Fails

Close other applications holding the files, and check permissions and free space. A same-name file/folder conflict stops the affected package before changes and reports the conflicting path. Check both source and destination, resolve the conflict, and retry.

#### Retrying Metadata Parsing

If the cause appears to be a temporary read failure or a timeout under high load, right-click the Parse Errors list and choose `Remove metadata parse failure record`. The next parsing run checks it again. If the same error persists, check the chart contents and supported parsing behavior.

#### Lamp Viewer Scores Are Unavailable

In [Player Integration](#player-integration), check that the selected source is the one whose scores you want to see. When historical scores are unavailable, choose `Latest` or another valid reference date. If an aggregation failure closed the viewer, check the log before reopening it.

If a BMZ Player lamp or DJ level is missing only for a past date, check whether a dated record establishes the value by that day.

### Search Troubleshooting

#### Search Syntax Is Unclear

See the [Keyword Search Syntax Guide](keyword-search-syntax-guide.md). It explains field-qualified searches such as `title:`, `artist:`, `playlist:`, and `rate:`, as well as exclusion search, OR, regular expressions, and numeric range search.

## References

- [Keyword Search Syntax Guide](keyword-search-syntax-guide.md)
- [BeMusicSeeker INFO Log Guide](log-level-info-guide.md)
- [Original BeMusicSeeker Release Article](https://tumblr.ribbit.xyz/post/129562866015/bemusicseeker-%E6%AD%A3%E5%BC%8F%E7%89%88%E3%82%92%E5%85%AC%E9%96%8B%E3%81%97%E3%81%BE%E3%81%97%E3%81%9F-v034)
- [Original BeMusicSeeker Manual](https://tumblr.ribbit.xyz/post/129562878360/bemusicseeker-%E3%83%9E%E3%83%8B%E3%83%A5%E3%82%A2%E3%83%AB-v030-%E5%AF%BE%E5%BF%9C%E7%89%88)
