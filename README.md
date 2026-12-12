# BeMusicSeeker Unofficial Fork

[![Japanese](https://img.shields.io/badge/lang-Japanese-blue.svg)](README.ja.md)
[![English](https://img.shields.io/badge/lang-English-red.svg)](README.md)
![header](docs/img/header.jpg)

## Overview

This project is an unofficial fork created by decompiling, modifying, and rebuilding `BeMusicSeeker.exe` bundled with `Sayaka / 黒皇帝`'s [BeMusicSeeker-installer](https://github.com/SayakaIsBaka/BeMusicSeeker-installer).

This fork was not made with direct permission from the original binary author, [`@rib_2_bit`](https://x.com/rib_2_bit). However, because the original binary was distributed under the MIT License, we believe creating and publishing this derivative version is permissible.

This repository publishes the application source reconstructed from decompilation and subsequently modified, along with tests, development history, and releases. Development takes place on `dev`; `main` contains officially released code and published data. To use the application, download a package from [Releases](https://github.com/Neeted/bemusicseeker-unofficial-fork/releases).

## Installation

For first-time setup, operating modes, and screen-by-screen usage, see the [User Manual](docs/manual.md).

1. **Install [Everything 1.5 (x64)](https://www.voidtools.com/everything-1.5/) if possible**
   - The app can run without Everything, but startup, reload, and install-destination estimation are much faster in large libraries when Everything is available.
   - After installing Everything, let it finish indexing the directories that contain your BMS files before starting BeMusicSeeker.
2. **Download the release package**
   - Download the latest package from the [Releases](https://github.com/Neeted/bemusicseeker-unofficial-fork/releases) page.
   - Before extracting it, right-click the downloaded ZIP, open `Properties`, and if an `Unblock` checkbox appears near the bottom of the window, check it and press `Apply`. This clears the safety mark Windows adds to downloaded files before the files are extracted.
     ![Unblock the downloaded ZIP from Properties](docs/img/allow_zoneid3.png)
   - Do not run the app directly from the ZIP. After applying `Unblock`, extract it into any writable directory. The app is portable and does not require installation.
3. **First launch and settings**
   - The first launch opens the language selection and settings dialogs. Choose the operating mode and configure BMS directories, and when using LR2 mode, `song.db`, `config.xml`, score DB, and related paths.
   - See [Initial Setup](docs/manual.md#initial-setup) and [Settings Dialog](docs/manual.md#settings-dialog).
   - If a traditional BeMusicSeeker installation already exists, its settings are copied automatically. The copied settings are stored under `.\config\user.config` in this fork's directory, so the original BeMusicSeeker installation is not modified.
   - When using LR2 linked mode, back up `song.db`, `config.xml`, score DB, and related files before the first scan.
4. **Usage and logs**
   - See the [User Manual](docs/manual.md) for basic operations.
   - See [Install / Pending Packages](docs/manual.md#install--pending-packages) for chart installation and pending-package workflows.
   - See the [Keyword Search Syntax Guide](docs/keyword-search-syntax-guide.md) for advanced search syntax.
   - Logs are written by default under `log/` as `application.log` and `install-performance.log`. See the [INFO log guide](docs/log-level-info-guide.md) for how to read them.

## Change Summary

This section highlights representative improvements. See the [User Manual](docs/manual.md) for details and cautions.

**This fork includes features that can modify or delete BMS-related databases and files. Use it at your own risk.**

### Main improvements

- **Faster startup, reload, and chart installation**
  - Uses Everything 1.5 (x64) for fast file enumeration and reworks initialization, file-diff, and DB update processing.
  - Focuses on workflows that become heavy in large libraries, including install-destination estimation, pending-package processing, duplicate-file checking, and playlist display.
  - The main list view has been reorganized around a custom table view with column settings, sorting, tooltips, and playlist summaries that remain usable in large environments.
- **bmson support**
  - bmson files can be handled as chart files alongside BMS / PMS in the library, installation, duplicate checking, and playlist display.
  - The internal player can show the chart and its BGA during playback of bmson 1.0.0 and legacy 0.21. Both versions also support audio file conversion. See [Playback / Recording](docs/manual.md#playback--recording).

### Other notable improvements

- **Standalone mode**
  - The library can be managed with `data/song.db` under the app directory without using LR2's `song.db`.
- **Portable app packaging**
  - Settings are saved under `config/user.config` in the extracted directory. Existing BeMusicSeeker settings are copied on first launch.
- **Install / pending-package improvements**
  - Adds and improves differential destination estimation, manual destination input, merge-destination estimation, smart overwrite, cleanup of already-owned packages, and zero-note chart invalid-extension rename.
- **Playlist improvements**
  - Adds playlist summary, external sync `STATUS`, single/range reload, and URL1/URL2 completion improvements.
  - Can export all playlists as aggregated `.bmt` table cache files under beatoraja's `table` directory. This is intended for environments where beatoraja's own level aggregation is slow.
- **Maintenance improvements**
  - Adds and expands status-check screens such as LR2 compatibility warnings, zero-note search, parse errors, resource shortage check, and duplicate-file checking.
  - Find installed BMS charts missing from the chart viewer, filter the list, and [register the displayed charts](docs/manual.md#unregistered-in-chart-viewer).
- **UI, logs, and multilingual support**
  - Improves theme support, settings dialog organization, status-bar progress, log output, and multilingual resource handling.
- **Play history**
  - In LR2 linked mode, BeMusicSeeker can install the play-history support objects into the LR2 score DB and show LR2 plays recorded after that setup. The view includes date navigation, update types, judge count, play count, play time, clear breakdowns, and playlist-based FOLDER projection.
  - In beatoraja linked mode, BeMusicSeeker shows score update history from beatoraja's `scorelog.db` and uses the `score.db` player aggregate for daily play count, judge count, and play time. This is treated as beatoraja's update history, not as full play-by-play history at LR2's granularity.
  - LR2 history before the play-history setup cannot be recovered. See [LR2 Play Log](docs/manual.md#lr2-play-log) and [Play Log](docs/manual.md#play-log) in the manual for setup details and cautions.

## TODO

These are rough notes. Priority is mixed, and completed items are removed over time.

1. Download LR2IR rival data, import it into `song.db`, and create WIN/LOSE folders per difficulty table
2. Course content display and ordering editor

<div class="repository-only" markdown="1">

## Contributing

For bug reports, proposals, and pull requests, see the [contributing guidelines (Japanese)](CONTRIBUTING.md). To prepare a Windows 11 development environment, see the [development setup guide (Japanese)](devdocs/setup.md). Normal pull requests target `dev`.

</div>

## License Scope

The project's first-party source code is distributed under the **MIT License**, following the original binary. External components and third-party chart data included in tests remain subject to their respective rights holders' terms.

- **Project source code**: MIT License. See [`LICENSE`](LICENSE).
- **Third-party binaries, fonts, SDKs, and similar components**: These bundled external components are governed by the licenses and terms of their respective providers.
- If terms conflict, the provider's license and notices take precedence for that component.

**Audit trail and third-party notices**

- [`ThirdPartyNotices.txt`](ThirdPartyNotices.txt): notices and legal-risk notes for bundled dependencies.
- [`third_party/licenses/`](third_party/licenses/): original license texts for bundled proprietary components, fonts, and similar assets.

### FFmpeg

This software uses FFmpeg libraries under the GNU Lesser General Public License version 2.1 or later. To get the corresponding source, license texts, and rebuild instructions, download `ffmpeg-9.1-source.zip` from **Assets** in the GitHub release with the same tag as your copy of BeMusicSeeker. [FFmpeg](https://ffmpeg.org/) · [GNU LGPL 2.1](https://www.gnu.org/licenses/old-licenses/lgpl-2.1.html) · [GitHub Releases](https://github.com/Neeted/bemusicseeker-unofficial-fork/releases)

### Important Notice About BASS

The release package includes `BASS`-related audio components that are outside the scope of the MIT License.
These native binaries are not open source. The current release is non-commercial, non-revenue end-user software and is classified GREEN for the BASS core and official add-ons, BASSASIO, and BASS_FX under their upstream terms. BASS_FX is a third-party add-on attributed to JOBnik / Arthur Aminov. If a future release becomes commercial or monetized, review the applicable upstream terms before distribution; that future trigger is not a current YELLOW condition. The ManagedBass bindings are MIT licensed; see the third-party notices for the separate terms.
