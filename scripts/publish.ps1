<#
.SYNOPSIS
    リリースパッケージを作成するスクリプト

.DESCRIPTION
    1. クリーンビルド後、dist\ にリリース用 zip パッケージを作成
    2. Markdown 資料を HTML に変換して同梱
    3. -IncludeMetadata 指定時は chart_info metadata 同梱 zip も追加作成

    このスクリプトは配布物と ZIP 内の資料だけを生成します。更新情報や GitHub
    Pages のファイルは release.ps1 が、リリース対象の ZIP から生成します。
#>
param(
    [switch]$SkipBuild,
    [switch]$SkipDocHtml,
    [switch]$IncludeMetadata,
    [string]$MetadataSource = "artifacts\chart-info-metadata\latest\chart-info-metadata.7z",
    [string]$MetadataPackageSuffix = "-with-metadata",
    [string]$ArtifactRoot,
    [string]$ApplicationVersion
)

$ErrorActionPreference = "Stop"

# パス定義
$devRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$configuration = "Release"
$platform = "x64"
$appProject = Join-Path $devRoot "BeMusicSeeker\BeMusicSeeker.csproj"
$updaterProject = Join-Path $devRoot "BeMusicSeeker.Updater\BeMusicSeeker.Updater.csproj"
. (Join-Path $PSScriptRoot "application-version.ps1")
$artifactRootWasProvided = -not [string]::IsNullOrWhiteSpace($ArtifactRoot)
$versionWasProvided = $PSBoundParameters.ContainsKey('ApplicationVersion')
if ($versionWasProvided -and (-not $artifactRootWasProvided -or $SkipBuild)) {
    throw "ApplicationVersionの指定には専有ArtifactRootと実buildが必要です。SkipBuildとは併用できません。"
}
$effectiveVersion = if ($versionWasProvided) { Assert-ApplicationVersion -Value $ApplicationVersion }
else { Get-ApplicationVersion -RepositoryRoot $devRoot }
if (-not $SkipBuild -and -not (Test-Path -LiteralPath (Join-Path $devRoot 'BeMusicSeeker/packages.publish.lock.json') -PathType Leaf)) {
    throw 'App publish lock is missing: BeMusicSeeker/packages.publish.lock.json'
}
$artifactRootPath = if ($artifactRootWasProvided) {
    [System.IO.Path]::GetFullPath($ArtifactRoot)
}
else {
    Join-Path $devRoot "artifacts\publish"
}
$appPublishOutput = Join-Path $artifactRootPath "app"
$updaterPublishOutput = Join-Path $artifactRootPath "updater"
$distDir = if ($artifactRootWasProvided) {
    Join-Path $artifactRootPath "dist"
}
else {
    Join-Path $devRoot "dist"
}
$stagingRoot = Join-Path $distDir "_staging"

. (Join-Path $PSScriptRoot "portable-package-layout.ps1")

function Invoke-CheckedCommand {
    param(
        [Parameter(Mandatory)]
        [string]$Command,

        [Parameter(ValueFromRemainingArguments)]
        [string[]]$Arguments
    )

    # package戻り値を破棄する呼出元でも、native診断を親stdoutへ残します。
    & $Command @Arguments | Out-Host
    if ($LASTEXITCODE -ne 0) {
        throw "Command failed with exit code $LASTEXITCODE`: $Command $($Arguments -join ' ')"
    }
}

# Native AOTのリンク準備（ILCompilerのvcvars探索）は vswhere.exe をPATHから探します。
# Visual Studio Installerの標準の導入先にあってPATHに無い場合だけ、このプロセスのPATHの先頭へ加えます。
# 解決できるなら何もせず、利用者の環境設定は変えません。呼出元が呼出し後に元のPATHへ戻します。
# Git Bashなどから起動すると環境変数 ProgramFiles(x86) が渡らないことがあるため、既定の位置はOSから取得します。
function Add-VswhereToPathIfMissing {
    if (Get-Command 'vswhere.exe' -CommandType Application -ErrorAction SilentlyContinue) { return }

    $programFilesX86 = [System.Environment]::GetEnvironmentVariable('ProgramFiles(x86)')
    if ([string]::IsNullOrWhiteSpace($programFilesX86)) {
        $programFilesX86 = [System.Environment]::GetFolderPath([System.Environment+SpecialFolder]::ProgramFilesX86)
    }
    if ([string]::IsNullOrWhiteSpace($programFilesX86)) { return }

    $installerDirectory = Join-Path $programFilesX86 'Microsoft Visual Studio\Installer'
    if (-not (Test-Path -LiteralPath (Join-Path $installerDirectory 'vswhere.exe') -PathType Leaf)) { return }

    $env:PATH = $installerDirectory + [System.IO.Path]::PathSeparator + $env:PATH
    Write-Host "  vswhere.exe がPATHに無いため、このpublishだけ次をPATHの先頭へ加えました: $installerDirectory"
}

function Invoke-SelfContainedPublish {
    if (Test-Path $appPublishOutput) { Remove-Item $appPublishOutput -Recurse -Force }
    if (Test-Path $updaterPublishOutput) { Remove-Item $updaterPublishOutput -Recurse -Force }
    New-Item -ItemType Directory -Path $appPublishOutput, $updaterPublishOutput -Force | Out-Null

    $projects = @(
        @{ Name = 'BeMusicSeeker'; Project = $appProject; Profile = 'WinX64SelfContained'; Output = $appPublishOutput },
        @{ Name = 'BeMusicSeeker.Updater'; Project = $updaterProject; Profile = 'WinX64SelfContainedSingleFile'; Output = $updaterPublishOutput }
    )
    foreach ($project in $projects) {
        # restoreとpublishで同じ具体値を渡します。WPF一時project名へ再展開させません。
        $properties = @("-p:Platform=$platform", "-p:Configuration=$configuration",
            "-p:PublishProfile=$($project.Profile)", '-p:UseSharedCompilation=false')
        if ($project.Name -eq 'BeMusicSeeker') { $properties += "-p:BeMusicSeekerAppVersion=$effectiveVersion" }
        if ($artifactRootWasProvided) {
            $intermediate = (Join-Path $artifactRootPath "obj/$($project.Name)") + [System.IO.Path]::DirectorySeparatorChar
            $binary = (Join-Path $artifactRootPath "bin/$($project.Name)") + [System.IO.Path]::DirectorySeparatorChar
            $properties += @("-p:BaseIntermediateOutputPath=$intermediate", "-p:MSBuildProjectExtensionsPath=$intermediate", "-p:BaseOutputPath=$binary")
        }
        Write-Host "  $($project.Name) の専有restore/publishを実行中..."
        Invoke-CheckedCommand dotnet restore $project.Project '--runtime' 'win-x64' '--locked-mode' '--disable-build-servers' @properties
        Invoke-CheckedCommand dotnet publish $project.Project '--runtime' 'win-x64' '--self-contained' 'true' '--no-restore' '--disable-build-servers' @properties "-p:PublishDir=$($project.Output)"
    }

    Assert-SelfContainedPublishLayout $appPublishOutput $updaterPublishOutput
}

function Assert-SelfContainedPublishLayout($appOutput, $updaterOutput) {
    foreach ($required in Get-PortableMainAppRequiredFiles) {
        if (-not (Test-Path (Join-Path $appOutput $required) -PathType Leaf)) {
            throw "Self-contained app publish output is missing: $required"
        }
    }

    foreach ($forbidden in @(
        "BeMusicSeeker.dll",
        "BeMusicSeeker.deps.json",
        "BeMusicSeeker.runtimeconfig.json")) {
        if (Test-Path (Join-Path $appOutput $forbidden)) {
            throw "Single-file app publish output contains a companion payload: $forbidden"
        }
    }

    $requiredSdkNativeRootFiles = [System.Collections.Generic.HashSet[string]]::new(
        [string[]](Get-PortableRequiredSdkNativeRootFiles),
        [System.StringComparer]::OrdinalIgnoreCase)
    $unexpectedRootDlls = @(
        Get-ChildItem $appOutput -File -Filter "*.dll" |
            Where-Object { -not $requiredSdkNativeRootFiles.Contains($_.Name) }
    )
    if ($unexpectedRootDlls.Count -gt 0) {
        throw "Self-contained app publish output contains an unknown root DLL: $($unexpectedRootDlls.Name -join ', ')"
    }

    $updaterExecutable = Join-Path $updaterOutput "BeMusicSeeker.Updater.exe"
    if (-not (Test-Path $updaterExecutable -PathType Leaf)) {
        throw "Self-contained updater publish output is missing: BeMusicSeeker.Updater.exe"
    }
    foreach ($legacyCompanion in @(
        "BeMusicSeeker.Updater.dll",
        "BeMusicSeeker.Updater.deps.json",
        "BeMusicSeeker.Updater.runtimeconfig.json")) {
        if (Test-Path (Join-Path $updaterOutput $legacyCompanion)) {
            throw "Single-file updater publish output contains a companion payload: $legacyCompanion"
        }
    }
}

function Resolve-MetadataSource {
    if ([string]::IsNullOrWhiteSpace($MetadataSource)) {
        throw "MetadataSource が空です。"
    }

    $sourcePath = $MetadataSource
    if (-not [System.IO.Path]::IsPathRooted($sourcePath)) {
        $sourcePath = Join-Path $devRoot $sourcePath
    }
    $sourcePath = [System.IO.Path]::GetFullPath($sourcePath)
    if (-not (Test-Path $sourcePath -PathType Leaf)) {
        throw "metadata source が見つかりません: $sourcePath"
    }

    $extension = [System.IO.Path]::GetExtension($sourcePath).ToLowerInvariant()
    if ($extension -ne ".7z") {
        throw "自動アップデート対象の metadata 同梱パッケージは .7z のみ対応します: $sourcePath"
    }
    $targetName = "chart-info-metadata.7z"

    return [PSCustomObject]@{
        SourcePath = $sourcePath
        TargetName = $targetName
    }
}

function Build-DocHtml($targetStagingDir) {
    if ($SkipDocHtml) {
        Write-Host "  HTML docs 生成をスキップしました" -ForegroundColor Yellow
        return
    }

    Write-Host "  HTML docs を生成中..."
    Push-Location $devRoot
    try {
        $generatedDocs = @(uv run scripts\build-doc-html.py --source-root $devRoot --output-root $targetStagingDir)
        $exitCode = $LASTEXITCODE
        foreach ($doc in $generatedDocs) {
            Write-Host "    $doc"
        }
        if ($exitCode -ne 0) { throw "HTML docs の生成に失敗しました" }
    }
    finally {
        Pop-Location
    }
    Write-Host "  HTML docs 生成完了" -ForegroundColor Green
}

function Copy-AppFilesToStaging($targetStagingDir) {
    if (Test-Path $targetStagingDir) { Remove-Item $targetStagingDir -Recurse -Force }
    New-Item -ItemType Directory -Path $targetStagingDir -Force | Out-Null

    function Copy-PublishedFile($sourceRoot, $relativePath) {
        $sourcePath = Join-Path $sourceRoot $relativePath
        if (-not (Test-Path $sourcePath -PathType Leaf)) {
            throw "Self-contained publish output の必須ファイルが見つかりません: $relativePath"
        }
        $destinationPath = Join-Path $targetStagingDir $relativePath
        $destinationDirectory = Split-Path $destinationPath -Parent
        New-Item -ItemType Directory -Path $destinationDirectory -Force | Out-Null
        Copy-Item $sourcePath $destinationPath -Force
    }

    # app managed-bundle SCD と隣接native runtimeをコピーし、mutable data、debug symbol、updater payload は除外する。
    $mutableTopLevelNames = @("config", "data", "log", "logs", "update_backup", "update_work", "imported_metadata")
    foreach ($sourceFile in Get-ChildItem $appPublishOutput -File -Recurse) {
        $relativePath = [System.IO.Path]::GetRelativePath($appPublishOutput, $sourceFile.FullName)
        $normalized = $relativePath.Replace('\', '/')
        $topLevel = $normalized.Split('/')[0]
        if ($mutableTopLevelNames -contains $topLevel -or
            $normalized -like "*.pdb" -or
            $normalized -like "BeMusicSeeker.Updater.*") {
            continue
        }
        $destinationPath = Join-Path $targetStagingDir $relativePath
        New-Item -ItemType Directory -Path (Split-Path $destinationPath -Parent) -Force | Out-Null
        Copy-Item $sourceFile.FullName $destinationPath -Force
    }

    Copy-PublishedFile $updaterPublishOutput "BeMusicSeeker.Updater.exe"

    # README, LICENSE, ThirdPartyNotices
    Copy-Item (Join-Path $devRoot "README.md")               $targetStagingDir
    Copy-Item (Join-Path $devRoot "README.ja.md")            $targetStagingDir
    Copy-Item (Join-Path $devRoot "LICENSE")                  $targetStagingDir
    Copy-Item (Join-Path $devRoot "ThirdPartyNotices.txt")    $targetStagingDir
    Copy-Item (Join-Path $devRoot "ThirdPartyNotices.ja.txt") $targetStagingDir

    # third_party
    Copy-Item (Join-Path $devRoot "third_party") (Join-Path $targetStagingDir "third_party") -Recurse

    # docs の元資料と画像だけをコピーする。配布用HTMLはBuild-DocHtmlで生成する。
    $sourceDocsDir = Join-Path $devRoot "docs"
    $targetDocsDir = Join-Path $targetStagingDir "docs"
    New-Item -ItemType Directory -Path $targetDocsDir -Force | Out-Null
    foreach ($sourceDoc in Get-ChildItem -LiteralPath $sourceDocsDir -File) {
        if ($sourceDoc.Extension -ieq ".html" -or $sourceDoc.Name -eq ".nojekyll") {
            continue
        }
        Copy-Item -LiteralPath $sourceDoc.FullName -Destination $targetDocsDir -Force
    }
    foreach ($sourceDirectory in Get-ChildItem -LiteralPath $sourceDocsDir -Directory) {
        Copy-Item -LiteralPath $sourceDirectory.FullName -Destination $targetDocsDir -Recurse -Force
    }

    # Markdown docs converted to HTML.
    Build-DocHtml $targetStagingDir
}

function New-ZipPackage($version, $packageSuffix, $metadataInfo) {
    $stagingName = "_staging"
    if (-not [string]::IsNullOrWhiteSpace($packageSuffix)) {
        $safeSuffix = $packageSuffix -replace '[^A-Za-z0-9_-]', '_'
        $stagingName = "_staging$safeSuffix"
    }
    $targetStagingDir = Join-Path $distDir $stagingName

    Write-Host "  アプリ本体をコピー中: $stagingName"
    Copy-AppFilesToStaging $targetStagingDir

    if ($metadataInfo -ne $null) {
        Write-Host "  metadata bundle をコピー中: $($metadataInfo.TargetName)"
        Copy-Item $metadataInfo.SourcePath (Join-Path $targetStagingDir $metadataInfo.TargetName) -Force
    }

    Assert-PortableStagingLayout $targetStagingDir ($metadataInfo -ne $null)
    $ffmpegSourcePath = Join-Path $targetStagingDir 'third_party/ffmpeg/ffmpeg-9.1.tar.xz'
    # FFmpegのリリース署名で照合した公式原本を、そのまま配布します。
    $ffmpegSourceHash = (Get-FileHash -LiteralPath $ffmpegSourcePath -Algorithm SHA256).Hash
    if ($ffmpegSourceHash -cne '1A4D394AE63D190A526CD052EB4415C156B5C5E2DF37EFAB41A7DE0B8FDE2433') {
        throw "FFmpeg 対応ソースのSHA-256が一致しません: $ffmpegSourcePath"
    }
    New-ManagedFilesManifest $targetStagingDir

    $zipName = "bemusicseeker-unofficial-fork-v$version$packageSuffix.zip"
    $zipPath = Join-Path $distDir $zipName

    if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
    Write-Host "  パッケージ作成中: $zipName"
    # Compress-Archive 1.2.6と同じ非hidden集合・階層を保ち、内容の転送と圧縮は.NETへ任せます。
    $archive = [System.IO.Compression.ZipFile]::Open($zipPath, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($topLevel in Get-ChildItem -LiteralPath $targetStagingDir) {
            if ($topLevel -is [System.IO.DirectoryInfo]) {
                # 旧方式は直下directory自身を登録せず、子孫のうち直下fileがないdirectoryだけを明示登録します。
                foreach ($item in Get-ChildItem -LiteralPath $topLevel.FullName -Recurse) {
                    $relative = [System.IO.Path]::GetRelativePath($targetStagingDir, $item.FullName).Trim().Replace('\', '/')
                    if ($item -is [System.IO.DirectoryInfo]) {
                        if ($item.GetFiles().Count -eq 0) {
                            [void]$archive.CreateEntry("$relative/", [System.IO.Compression.CompressionLevel]::Optimal)
                        }
                    }
                    else {
                        [void][System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                            $archive, $item.FullName, $relative, [System.IO.Compression.CompressionLevel]::Optimal)
                    }
                }
            }
            else {
                [void][System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                    $archive, $topLevel.FullName, $topLevel.Name, [System.IO.Compression.CompressionLevel]::Optimal)
            }
        }
    }
    finally {
        $archive.Dispose()
    }

    Remove-Item $targetStagingDir -Recurse -Force

    Write-Host "  パッケージ作成完了: $zipPath" -ForegroundColor Green
    return $zipPath
}

function New-ManagedFilesManifest($targetStagingDir) {
    $manifestPath = Join-Path $targetStagingDir "update-managed-files.txt"
    $root = [System.IO.Path]::GetFullPath($targetStagingDir).TrimEnd('\', '/')
    $paths = Get-ChildItem $targetStagingDir -Recurse -File |
        ForEach-Object {
            $fullName = [System.IO.Path]::GetFullPath($_.FullName)
            $relative = $fullName.Substring($root.Length).TrimStart('\', '/').Replace('\', '/')
            if ($relative -ne "update-managed-files.txt") {
                $relative
            }
        } |
        Sort-Object
    Set-Content -Path $manifestPath -Value $paths -Encoding UTF8
    Write-Host "  managed files manifest を作成: update-managed-files.txt"
}

# ========== ステップ 1: リリースパッケージの作成 ==========
function New-ReleasePackage {
    Write-Host "=== ステップ 1: リリースパッケージの作成 ===" -ForegroundColor Cyan

    $metadataInfo = $null
    if ($IncludeMetadata) {
        if ([string]::IsNullOrWhiteSpace($MetadataPackageSuffix)) {
            throw "MetadataPackageSuffix が空です。通常版 package を上書きしないため suffix を指定してください。"
        }
        $metadataInfo = Resolve-MetadataSource
        Write-Host "  metadata source: $($metadataInfo.SourcePath)"
    }

    # clean Self-contained publish
    if (-not $SkipBuild) {
        Write-Host "  配布用 Self-contained publish 中..."
        Push-Location $devRoot
        $originalPath = $env:PATH
        try {
            Add-VswhereToPathIfMissing
            Invoke-SelfContainedPublish
        }
        finally {
            # 補完したPATHは、この実行の子プロセスだけに使い、呼出元のプロセスへ残しません。
            $env:PATH = $originalPath
            Pop-Location
        }
        Write-Host "  Self-contained publish 完了" -ForegroundColor Green
    }
    else {
        Write-Host "  publish をスキップしました" -ForegroundColor Yellow
        Assert-SelfContainedPublishLayout $appPublishOutput $updaterPublishOutput
    }

    # バージョン取得
    $version = $effectiveVersion
    $binaryVersion = [System.Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $appPublishOutput 'BeMusicSeeker.exe')).ProductVersion
    if ($binaryVersion -cne $version) { throw "実appの版と配布版が一致しません: app=$binaryVersion package=$version" }
    Write-Host "  バージョン: $version"

    if (Test-Path $stagingRoot) { Remove-Item $stagingRoot -Recurse -Force }

    $packages = @()

    $appPackage = New-ZipPackage $version "" $null
    $packages += $appPackage

    if ($IncludeMetadata) {
        $metadataPackage = New-ZipPackage $version $MetadataPackageSuffix $metadataInfo
        $packages += $metadataPackage
    }
    else {
        # 通常版の完成後にだけ、同版の古い標準metadata同梱ZIPを退役します。
        $obsoleteMetadataPackage = Join-Path $distDir "bemusicseeker-unofficial-fork-v$version-with-metadata.zip"
        if (Test-Path -LiteralPath $obsoleteMetadataPackage -PathType Leaf) {
            Remove-Item -LiteralPath $obsoleteMetadataPackage
        }
    }

    return $packages
}

# ========== メイン ==========
[void](New-ReleasePackage)

Write-Host ""
Write-Host "配布物の生成が完了しました。" -ForegroundColor Green
