<#
.SYNOPSIS
    同じリポジトリの配布物からリリース下書きを作成・公開するスクリプト

.DESCRIPTION
    全モードで -DistributionCatalog に prepare-candidate が生成した目録の絶対パスを指定し、
    その目録が記録するアプリZIPを使います。目録の版・標準のZIP名・サイズ・SHA-256・配置は、
    ZIP実体と正本の版に照らして確認します。FFmpeg 対応ソースは目録の生成元コミットから
    別の ZIP にまとめ、すべての Release に添付します。

    全モードで、目録に記録された生成元のコミットと現在の HEAD のツリーが、リリース生成物と
    tests/ 配下を除いて一致することも、生成物・タグ・Release の操作より前に確認します。
    確認の対象外は、tests/ 配下、ルートの update.json、docs/ 直下の *.html と docs/.nojekyll です。

    -CreateDraft は main 上の配布物から update.json と GitHub Pages 用の HTML を
    生成し、生成物だけをコミットしてタグと draft Release を作成します。

    -PublishDraft はタグ、HEAD、配布 ZIP、追跡中の update.json、Release 資産を照合し、
    Release の公開後に main へ通常の push を行います。

    -CreatePrereleaseDraft は dev の HEAD に明示した preview tag を付け、main と追跡中の
    配布情報を変更せずに prerelease draft を作成します。

    -MetadataBundleOnly は、アプリ資産のうちメタデータ同梱版だけを Release と
    update.json へ載せます。通常版は検証用に候補へ残し、公開しません。同じ版の全モードで
    同じ指定を使います。
#>
param(
    [switch]$CreateDraft,
    [switch]$CreatePrereleaseDraft,
    [switch]$PublishDraft,
    [switch]$MetadataBundleOnly,
    [string]$PreviewSuffix = "preview.1",
    [string]$DistributionCatalog
)

$ErrorActionPreference = "Stop"

$root = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot ".."))
$publicRepoOwner = "Neeted"
$publicRepoName = "bemusicseeker-unofficial-fork"
$publicBranch = "main"
$developmentBranch = "dev"
$publicSiteUrl = "https://neeted.github.io/bemusicseeker-unofficial-fork"
$ffmpegSourceZipName = "ffmpeg-9.1-source.zip"
$releaseTemp = $null

Push-Location $root

try {

. (Join-Path $PSScriptRoot "portable-package-layout.ps1")
. (Join-Path $PSScriptRoot "application-version.ps1")

function Invoke-GhOutput {
    param(
        [Parameter(Mandatory)]
        [string[]]$Arguments
    )

    $output = @(& gh @Arguments 2>&1)
    $exitCode = $LASTEXITCODE
    if ($exitCode -ne 0) {
        throw "gh command failed with exit code $exitCode`: gh $($Arguments -join ' ')`n$($output -join [Environment]::NewLine)"
    }
    return [string]::Join([Environment]::NewLine, [string[]]$output)
}

function Invoke-GhChecked {
    param(
        [Parameter(Mandatory)]
        [string[]]$Arguments
    )

    & gh @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "gh command failed with exit code $LASTEXITCODE`: gh $($Arguments -join ' ')"
    }
}

function Invoke-GitChecked {
    param(
        [Parameter(Mandatory)]
        [string[]]$Arguments
    )

    & git @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "git command failed with exit code $LASTEXITCODE`: git $($Arguments -join ' ')"
    }
}

function Get-GitOutput {
    param(
        [Parameter(Mandatory)]
        [string[]]$Arguments
    )

    $output = @(& git @Arguments 2>&1)
    $exitCode = $LASTEXITCODE
    if ($exitCode -ne 0) {
        throw "git command failed with exit code $exitCode`: git $($Arguments -join ' ')`n$($output -join [Environment]::NewLine)"
    }
    return [string]::Join([Environment]::NewLine, [string[]]$output)
}

function Get-GitHead {
    return (Get-GitOutput @("rev-parse", "HEAD")).Trim()
}

function Assert-ExactlyOneMode {
    $modeCount = @($CreateDraft, $CreatePrereleaseDraft, $PublishDraft).Where({ $_ }).Count
    if ($modeCount -ne 1) {
        throw "実行モードを 1 つ指定してください: -CreateDraft, -CreatePrereleaseDraft, -PublishDraft"
    }
}

function Assert-GhAuthenticated {
    Write-Host "  gh コマンドの認証状態を確認中..."
    & gh auth status 2>&1 | Out-Null
    if ($LASTEXITCODE -ne 0) {
        throw "gh コマンドがインストールされていないか、認証されていません。事前に 'gh auth login' を実行してください。"
    }
    Write-Host "  gh 認証 OK" -ForegroundColor Green
}

function Assert-OnBranch {
    param([Parameter(Mandatory)][string]$ExpectedBranch)

    $currentBranch = (Get-GitOutput @("branch", "--show-current")).Trim()
    if ($currentBranch -ne $ExpectedBranch) {
        throw "$ExpectedBranch ブランチで実行してください。現在のブランチ: $currentBranch"
    }
}

function Assert-WorkingTreeClean {
    $status = @(git status --porcelain)
    if ($LASTEXITCODE -ne 0) {
        throw "git status の取得に失敗しました。"
    }
    if ($status.Count -gt 0) {
        throw "作業ツリーに未コミットの差分があります。無関係な差分を含めずに実行してください。`n$($status -join [Environment]::NewLine)"
    }
}

function Get-LocalReleaseAsset {
    param([Parameter(Mandatory)][string]$Path)

    $file = Get-Item -LiteralPath $Path
    return [PSCustomObject]@{
        Name = $file.Name
        FullName = $file.FullName
        Length = $file.Length
        Sha256 = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    }
}

function Get-ReleaseContext {
    $version = Get-ApplicationVersion -RepositoryRoot $root
    $tag = "v$version"
    $notesPath = Join-Path $root "release notes\$tag リリースノート.md"
    if (-not (Test-Path -LiteralPath $notesPath -PathType Leaf)) {
        throw "リリースノートが見つかりません: $notesPath"
    }

    if ([string]::IsNullOrWhiteSpace($DistributionCatalog) -or
        -not [IO.Path]::IsPathFullyQualified($DistributionCatalog) -or
        -not (Test-Path -LiteralPath $DistributionCatalog -PathType Leaf)) {
        throw "-DistributionCatalog には存在する絶対ファイルパスが必要です。"
    }
    $catalog = Get-Content -LiteralPath $DistributionCatalog -Raw | ConvertFrom-Json
    if ($null -eq $catalog.Current) { throw "catalog に Current がありません。" }
    $candidates = @($catalog.Current)
    $metadataProperty = $catalog.PSObject.Properties["CurrentWithMetadata"]
    if ($null -ne $metadataProperty -and $null -ne $metadataProperty.Value) { $candidates += $metadataProperty.Value }
    $sourceCommitProperty = $catalog.PSObject.Properties["SourceCommit"]
    $sourceCommit = if ($null -ne $sourceCommitProperty -and $sourceCommitProperty.Value -is [string]) { $sourceCommitProperty.Value.Trim() } else { "" }
    $verifiedAssets = @()
    for ($index = 0; $index -lt $candidates.Count; $index++) {
        $candidate = $candidates[$index]
        $packagePath = [string]$candidate.packagePath
        $expectedName = if ($index -eq 0) { "bemusicseeker-unofficial-fork-$tag.zip" } else { "bemusicseeker-unofficial-fork-$tag-with-metadata.zip" }
        if ([string]$candidate.version -cne $version -or
            [string]::IsNullOrWhiteSpace($packagePath) -or -not [IO.Path]::IsPathFullyQualified($packagePath) -or
            [IO.Path]::GetFileName($packagePath) -cne $expectedName -or
            -not (Test-Path -LiteralPath $packagePath -PathType Leaf)) {
            throw "公開候補の版・パス・ZIP 名が正本と一致しないか、ZIP がありません: $packagePath"
        }
        $asset = Get-LocalReleaseAsset $packagePath
        if ([int64]$candidate.sizeBytes -ne $asset.Length -or [string]$candidate.sha256 -ine $asset.Sha256) {
            throw "公開候補の ZIP 実体が catalog と一致しません: $packagePath"
        }
        Assert-PortableReleasePackageLayout $asset.FullName
        $verifiedAssets += $asset
    }

    # 候補全体を検査し、公開する資産はその部分集合から選びます。
    # 同梱版だけを公開しても、通常版は同梱版の内容一致を確かめる検証の基準として候補に残ります。
    if ($MetadataBundleOnly) {
        if ($verifiedAssets.Count -lt 2) { throw "-MetadataBundleOnly には catalog の CurrentWithMetadata が必要です。" }
        $appAssets = @($verifiedAssets[1])
    }
    else {
        $appAssets = @($verifiedAssets)
    }

    return [PSCustomObject]@{
        Version = $version
        Tag = $tag
        NotesPath = $notesPath
        AppAssets = $appAssets
        ReleaseAssets = @()
        SourceCommit = $sourceCommit
    }
}

# 生成物（update.json と GitHub Pages 用の HTML）と tests/ 配下は、候補の生成元からの差として許します。
# -CreateDraft が作るコミットは生成物だけで、tests/ 配下は ZIP の内容に入りません。
function Test-ExcludedFromSourceComparison {
    param([Parameter(Mandatory)][string]$Path)

    return $Path.StartsWith("tests/", [StringComparison]::Ordinal) -or
        $Path -ceq "update.json" -or
        $Path -ceq "docs/.nojekyll" -or
        $Path -cmatch '^docs/[^/]+\.(?i:html)$'
}

function Assert-SourceMatchesCatalog {
    param([string]$SourceCommit)

    if ([string]::IsNullOrWhiteSpace($SourceCommit)) {
        throw "catalog に SourceCommit がありません。クリーンな作業ツリーで prepare-candidate を実行した候補が必要です。"
    }
    if ($SourceCommit -notmatch '^[0-9a-fA-F]{40}([0-9a-fA-F]{24})?$') {
        throw "catalog の SourceCommit がコミット ID の形式ではありません: $SourceCommit"
    }
    Assert-CommitObjectAvailable $SourceCommit "catalog の SourceCommit"
    # リネーム検出を使わず、元パスの削除と先パスの追加を別々の差として見ます。
    $changed = @((Get-GitOutput @("-c", "core.quotepath=false", "diff", "--name-only", "--no-renames", $SourceCommit, "HEAD", "--")) -split "\r?\n" |
        Where-Object { -not [string]::IsNullOrWhiteSpace($_) } |
        ForEach-Object { $_.Replace('\', '/') })
    $unexpected = @($changed | Where-Object { -not (Test-ExcludedFromSourceComparison $_) })
    if ($unexpected.Count -gt 0) {
        throw "候補の生成元 $SourceCommit と HEAD のツリーが一致しません。次のパスに差があります。`n$($unexpected -join [Environment]::NewLine)"
    }
}

function New-FFmpegSourceArchive {
    param(
        [Parameter(Mandatory)][string]$SourceCommit,
        [Parameter(Mandatory)][string]$OutputPath
    )

    $original = "third_party/ffmpeg/ffmpeg-9.1.tar.xz"
    $paths = @(
        $original
        "third_party/ffmpeg/build-sdk.sh"
        "third_party/ffmpeg/README.md"
        "third_party/licenses/03-LGPL-2.1.txt"
        "third_party/licenses/26-MinGW-w64-runtime.txt"
        "native/VideoBridge/bms_video.c"
        "native/VideoBridge/bms_video.h"
        "native/VideoBridge/build-x64.cmd"
        "native/VideoBridge/README.md"
        "LICENSE"
    )
    # ZIP の時刻を SourceCommit の UTC に揃え、圧縮済み原本を再圧縮しません。
    $previousTimeZone = $env:TZ
    try {
        $env:TZ = "UTC"
        Invoke-GitChecked (@("archive", "--format=zip", "-0", "--output=$OutputPath", $SourceCommit, "--") + $paths)
    }
    finally {
        $env:TZ = $previousTimeZone
    }

    $archive = [IO.Compression.ZipFile]::OpenRead($OutputPath)
    try {
        $fileNames = @($archive.Entries | Where-Object { $_.Name -ne "" } | ForEach-Object { $_.FullName })
        if ($fileNames.Count -ne $paths.Count -or @(Compare-Object $paths $fileNames -CaseSensitive).Count -ne 0) {
            throw "FFmpeg 対応ソース ZIP に必要なファイルが揃っていません: $OutputPath"
        }

        # FFmpeg のリリース署名で照合した原本を、公開する ZIP の中の実体に照らして確認します。
        $originalStream = $archive.GetEntry($original).Open()
        try {
            $originalHash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($originalStream))
            if ($originalHash -cne "1A4D394AE63D190A526CD052EB4415C156B5C5E2DF37EFAB41A7DE0B8FDE2433") {
                throw "FFmpeg 対応ソースの SHA-256 が一致しません: $original"
            }
        }
        finally {
            $originalStream.Dispose()
        }
    }
    finally {
        $archive.Dispose()
    }
}

function Get-PrereleaseTag {
    param([Parameter(Mandatory)][string]$BaseTag)

    $suffix = $PreviewSuffix.Trim()
    if ($suffix.StartsWith("-")) {
        $suffix = $suffix.Substring(1)
    }
    if ([string]::IsNullOrWhiteSpace($suffix) -or $suffix -match "\s") {
        throw "-PreviewSuffix には空白を含まない値を指定してください。"
    }
    return "$BaseTag-$suffix"
}

function Get-ReleaseAssetMetadata {
    param(
        [Parameter(Mandatory)]$Asset,
        [Parameter(Mandatory)]$Context,
        [Parameter(Mandatory)][string]$Tag,
        [Parameter(Mandatory)][int]$Index
    )

    $normalName = "bemusicseeker-unofficial-fork-$($Context.Tag).zip"
    $metadataName = "bemusicseeker-unofficial-fork-$($Context.Tag)-with-metadata.zip"
    if ($Asset.Name -eq $normalName) {
        $label = "App only"
        $includesMetadata = $false
    }
    elseif ($Asset.Name -eq $metadataName) {
        $label = "App with metadata bundle"
        $includesMetadata = $true
    }
    else {
        throw "自動アップデート manifest に含められない asset 名です: $($Asset.Name)"
    }
    # kind は v3.1.0.0 以前のアプリとの互換だけに使う並び順の目印です。旧版は app の資産を必須として
    # 先頭・初期選択に表示し、kind を表示名にだけ使います。更新ツールは ZIP の中身でメタデータを扱います。
    # 中身の種類は includesChartInfoMetadata が表し、v3.2.0.0 以降のアプリは kind を読みません。
    if ($Index -gt 1) { throw "update.json に載せられる資産は2件までです。" }
    $kind = if ($Index -eq 0) { "app" } else { "app-with-metadata" }

    return [PSCustomObject]@{
        kind = $kind
        label = $label
        fileName = $Asset.Name
        url = "https://github.com/$publicRepoOwner/$publicRepoName/releases/download/$Tag/$($Asset.Name)"
        sha256 = $Asset.Sha256
        sizeBytes = [int64]$Asset.Length
        includesChartInfoMetadata = $includesMetadata
    }
}

function Get-ExistingManifestPublishedAt {
    param(
        [Parameter(Mandatory)][string]$ManifestPath,
        [Parameter(Mandatory)][string]$Version,
        [Parameter(Mandatory)][string]$ReleaseTag
    )

    if (-not (Test-Path -LiteralPath $ManifestPath -PathType Leaf)) {
        return $null
    }
    $document = [System.Text.Json.JsonDocument]::Parse((Get-Content -LiteralPath $ManifestPath -Raw))
    try {
        $rootElement = $document.RootElement
        $versionElement = [System.Text.Json.JsonElement]::new()
        $releaseTagElement = [System.Text.Json.JsonElement]::new()
        if (-not $rootElement.TryGetProperty("version", [ref]$versionElement) -or
            -not $rootElement.TryGetProperty("releaseTag", [ref]$releaseTagElement) -or
            $versionElement.ValueKind -ne [System.Text.Json.JsonValueKind]::String -or
            $releaseTagElement.ValueKind -ne [System.Text.Json.JsonValueKind]::String -or
            $versionElement.GetString() -cne $Version -or
            $releaseTagElement.GetString() -cne $ReleaseTag) {
            return $null
        }

        $publishedAtElement = [System.Text.Json.JsonElement]::new()
        if ($rootElement.TryGetProperty("publishedAt", [ref]$publishedAtElement) -and
            $publishedAtElement.ValueKind -eq [System.Text.Json.JsonValueKind]::String) {
            $publishedAt = $publishedAtElement.GetString()
            if (-not [string]::IsNullOrWhiteSpace($publishedAt)) {
                return $publishedAt
            }
        }
    }
    finally {
        $document.Dispose()
    }
    return $null
}

function New-UpdateManifest {
    param(
        [Parameter(Mandatory)]$Context,
        [Parameter(Mandatory)][string]$Tag
    )

    $appAssets = $Context.AppAssets
    $metadata = @(for ($index = 0; $index -lt $appAssets.Count; $index++) {
        Get-ReleaseAssetMetadata $appAssets[$index] $Context $Tag $index
    })

    $manifestPath = Join-Path $root "update.json"
    $publishedAt = Get-ExistingManifestPublishedAt $manifestPath $Context.Version $Tag
    if ([string]::IsNullOrWhiteSpace($publishedAt)) {
        $publishedAt = (Get-Date).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ")
    }

    return [PSCustomObject]@{
        schemaVersion = 1
        version = $Context.Version
        releaseTag = $Tag
        releasePageUrl = "https://github.com/$publicRepoOwner/$publicRepoName/releases/tag/$Tag"
        packageFormatVersion = 1
        publishedAt = $publishedAt
        minimumUpdaterVersion = "1"
        assets = $metadata
    }
}

function Write-UpdateManifest {
    param([Parameter(Mandatory)]$Manifest)

    $manifestPath = Join-Path $root "update.json"
    $utf8NoBom = [System.Text.UTF8Encoding]::new($false)
    [System.IO.File]::WriteAllText($manifestPath, ($Manifest | ConvertTo-Json -Depth 8), $utf8NoBom)
    Write-Host "  update.json を生成: $manifestPath" -ForegroundColor Green
}

function Build-PublicDocSite {
    Write-Host "  Pages HTML docs を生成中..."
    Push-Location $root
    try {
        $generatedDocs = @(uv run scripts\build-doc-html.py --source-root $root --output-root (Join-Path $root "docs") --site --site-url $publicSiteUrl)
        $exitCode = $LASTEXITCODE
        foreach ($doc in $generatedDocs) {
            Write-Host "    docs\$doc"
        }
        if ($exitCode -ne 0) {
            throw "Pages HTML docs の生成に失敗しました"
        }
    }
    finally {
        Pop-Location
    }
    $noJekyllPath = Join-Path $root "docs\.nojekyll"
    if (-not (Test-Path -LiteralPath $noJekyllPath -PathType Leaf)) {
        New-Item -ItemType File -Path $noJekyllPath -Force | Out-Null
    }
    Write-Host "  Pages HTML docs 生成完了" -ForegroundColor Green
}

function Get-GeneratedArtifactPaths {
    $paths = @("update.json")
    $docsRoot = Join-Path $root "docs"
    if (Test-Path -LiteralPath $docsRoot -PathType Container) {
        $paths += @(Get-ChildItem -LiteralPath $docsRoot -File |
            Where-Object { $_.Extension -ieq ".html" -or $_.Name -eq ".nojekyll" } |
            Sort-Object Name |
            ForEach-Object { "docs/$($_.Name)" })
    }
    return @($paths)
}

function Stage-GeneratedArtifacts {
    $paths = @(Get-GeneratedArtifactPaths)
    Invoke-GitChecked (@("add", "--") + $paths)
    $staged = @(git diff --cached --name-only)
    if ($LASTEXITCODE -ne 0) {
        throw "生成物の staged 差分を取得できません。"
    }
    $allowed = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($path in $paths) { [void]$allowed.Add($path.Replace('\', '/')) }
    foreach ($path in $staged) {
        if (-not $allowed.Contains(([string]$path).Replace('\', '/'))) {
            throw "生成物以外のファイルをリリースコミットへ含めようとしています: $path"
        }
    }
    return $staged
}

function Get-LocalTagCommit {
    param([Parameter(Mandatory)][string]$Tag)

    $output = @(& git rev-parse --verify "$Tag^{commit}" 2>$null)
    if ($LASTEXITCODE -ne 0 -or $output.Count -eq 0) {
        return $null
    }
    return ([string]$output[0]).Trim()
}

function Get-RemoteTagCommit {
    param([Parameter(Mandatory)][string]$Tag)

    $output = @(& git ls-remote --tags origin "refs/tags/$Tag^{}" "refs/tags/$Tag" 2>$null)
    if ($LASTEXITCODE -ne 0) {
        throw "remote tag の確認に失敗しました: $Tag"
    }
    $lines = @($output | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) })
    if ($lines.Count -eq 0) {
        return $null
    }
    $peeled = @($lines | Where-Object { [string]$_ -match "refs/tags/$([regex]::Escape($Tag))\^\{\}" })
    $line = if ($peeled.Count -gt 0) { [string]$peeled[0] } else { [string]$lines[0] }
    return (($line -split "\s+")[0]).Trim()
}

function Get-RemoteBranchCommit {
    param([Parameter(Mandatory)][string]$Branch)

    $line = (& git ls-remote --heads origin "refs/heads/$Branch" 2>$null)
    if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace([string]$line)) {
        throw "remote branch が見つかりません: $Branch"
    }
    return (([string]$line -split "\s+")[0]).Trim()
}

function Assert-CommitObjectAvailable {
    param(
        [Parameter(Mandatory)][string]$Commit,
        [Parameter(Mandatory)][string]$Label
    )

    & git cat-file -e "$Commit^{commit}" 2>$null
    if ($LASTEXITCODE -ne 0) {
        throw "$Label の commit object が local repo にありません: $Commit"
    }
}

function Assert-RemoteBranchIsAncestorOfHead {
    param([Parameter(Mandatory)][string]$Branch)

    $remoteCommit = Get-RemoteBranchCommit $Branch
    $headCommit = Get-GitHead
    Assert-CommitObjectAvailable $remoteCommit "remote $Branch"
    & git merge-base --is-ancestor $remoteCommit $headCommit 2>$null
    if ($LASTEXITCODE -eq 0) { return }
    if ($LASTEXITCODE -eq 1) {
        throw "remote $Branch は現在の HEAD の祖先ではありません: remote=$remoteCommit head=$headCommit"
    }
    throw "remote $Branch の祖先判定に失敗しました。"
}

function Assert-RemoteTagMatchesLocal {
    param([Parameter(Mandatory)][string]$Tag)

    $localCommit = Get-LocalTagCommit $Tag
    if ($null -eq $localCommit) {
        throw "local tag が見つかりません: $Tag"
    }
    $remoteCommit = Get-RemoteTagCommit $Tag
    if ($null -eq $remoteCommit) {
        throw "remote tag が見つかりません: $Tag"
    }
    if ($remoteCommit -ne $localCommit) {
        throw "remote tag と local tag の commit が一致しません: local=$localCommit remote=$remoteCommit"
    }
}

function Assert-TagDoesNotPointElsewhere {
    param(
        [Parameter(Mandatory)][string]$Tag,
        [Parameter(Mandatory)][string]$ExpectedCommit
    )

    $localCommit = Get-LocalTagCommit $Tag
    if ($null -ne $localCommit -and $localCommit -ne $ExpectedCommit) {
        throw "既存 tag $Tag は別の commit を指しています。tag=$localCommit expected=$ExpectedCommit"
    }
    $remoteCommit = Get-RemoteTagCommit $Tag
    if ($null -ne $remoteCommit -and $remoteCommit -ne $ExpectedCommit) {
        throw "remote tag $Tag は別の commit を指しています。tag=$remoteCommit expected=$ExpectedCommit"
    }
}

function Assert-HeadMatchesTag {
    param([Parameter(Mandatory)][string]$Tag)

    $headCommit = Get-GitHead
    $tagCommit = Get-LocalTagCommit $Tag
    if ($null -eq $tagCommit -or $headCommit -ne $tagCommit) {
        throw "現在の HEAD は release tag と一致しません: tag=$Tag head=$headCommit tagCommit=$tagCommit"
    }
}

function Assert-RemoteBranchMatchesLocalHead {
    param([Parameter(Mandatory)][string]$Branch)

    $localCommit = Get-GitHead
    $remoteCommit = Get-RemoteBranchCommit $Branch
    if ($remoteCommit -ne $localCommit) {
        throw "remote $Branch は現在の release commit を指していません: local=$localCommit remote=$remoteCommit"
    }
}

function Get-ReleaseInfo {
    param([Parameter(Mandatory)][string]$Tag)

    $json = Invoke-GhOutput @("release", "view", $Tag, "--json", "isDraft,isPrerelease,assets,body")
    # 日時だけの手書き本文も、GitHubが返したJSON文字列のまま再同期に渡します。
    $release = [System.Text.Json.JsonSerializer]::Deserialize($json, [System.Text.Json.JsonElement])
    return @{
        isDraft = $release.GetProperty("isDraft").GetBoolean()
        isPrerelease = $release.GetProperty("isPrerelease").GetBoolean()
        assets = @($release.GetProperty("assets").GetRawText() | ConvertFrom-Json)
        body = $release.GetProperty("body").GetString()
    }
}

function Test-ReleaseExists {
    param([Parameter(Mandatory)][string]$Tag)

    $null = @(& gh release view $Tag 2>&1)
    $exitCode = $LASTEXITCODE
    return $exitCode -eq 0
}

function Test-ReleaseAssetMatchesLocal {
    param(
        [Parameter(Mandatory)]$RemoteAsset,
        [Parameter(Mandatory)]$LocalAsset
    )

    $digest = $RemoteAsset.PSObject.Properties["digest"]
    return [string]$RemoteAsset.name -ceq $LocalAsset.Name -and
        [int64]$RemoteAsset.size -eq $LocalAsset.Length -and
        $null -ne $digest -and $digest.Value -ceq "sha256:$($LocalAsset.Sha256)"
}

function Assert-ReleaseAssetsMatchLocal {
    param(
        [Parameter(Mandatory)]$Context,
        [Parameter(Mandatory)]$Release
    )

    $remoteAssets = @($Release.assets | Sort-Object name)
    $expectedAssets = @($Context.ReleaseAssets | Sort-Object Name)
    if ($remoteAssets.Count -ne $expectedAssets.Count) {
        throw "GitHub Release asset 数が local zip と一致しません: remote=$($remoteAssets.Count) expected=$($expectedAssets.Count)"
    }
    for ($index = 0; $index -lt $expectedAssets.Count; $index++) {
        $expected = $expectedAssets[$index]
        $remote = $remoteAssets[$index]
        if (-not (Test-ReleaseAssetMatchesLocal $remote $expected)) {
            throw "GitHub Release asset の名前・サイズ・SHA-256 が local zip と一致しません: remote=$($remote.name) expected=$($expected.Name)"
        }
    }
}

function Get-ReleaseSourceParagraph {
    param([Parameter(Mandatory)][string]$Tag)

    $url = "https://github.com/$publicRepoOwner/$publicRepoName/releases/download/$([Uri]::EscapeDataString($Tag))/$ffmpegSourceZipName"
    return "[FFmpeg 9.1 対応ソース (LGPL-2.1-or-later)]($url)"
}

function Test-ReleaseSourceParagraph {
    param(
        [AllowEmptyString()][string]$Body,
        [Parameter(Mandatory)][string]$Paragraph
    )

    # 案内だけで終わる本文と、空行で手書き本文を区切った場合を受け入れます。
    return $Body -cmatch "\A$([regex]::Escape($Paragraph))(?:\r?\n(?:\r?\n|\z)|\z)"
}

function Get-ReleaseBodyWithSourceParagraph {
    param(
        [AllowEmptyString()][string]$Body,
        [Parameter(Mandatory)][string]$Paragraph
    )

    if (Test-ReleaseSourceParagraph $Body $Paragraph) { return $Body }
    if ($Body.Length -eq 0) { return $Paragraph }
    return "$Paragraph`n`n$Body"
}

function Assert-ReleaseSourceParagraph {
    param(
        [Parameter(Mandatory)][string]$Tag,
        [Parameter(Mandatory)]$Release
    )

    $paragraph = Get-ReleaseSourceParagraph $Tag
    if (-not (Test-ReleaseSourceParagraph ([string]$Release.body) $paragraph)) {
        throw "GitHub Release $Tag の本文先頭に対応ソースの案内段落が必要です: $paragraph"
    }
}

function Assert-ReleaseKind {
    param(
        [Parameter(Mandatory)][string]$Tag,
        [Parameter(Mandatory)]$Release,
        [bool]$Prerelease
    )

    if ($Release.isPrerelease -ne $Prerelease) {
        throw "GitHub Release $Tag の正式版・プレビュー版の設定が一致しません。"
    }
}

function Assert-UpdateManifestMatchesLocal {
    param([Parameter(Mandatory)]$Context)

    $manifestPath = Join-Path $root "update.json"
    $tracked = @(& git ls-files --error-unmatch -- update.json 2>$null)
    if ($LASTEXITCODE -ne 0 -or $tracked.Count -eq 0) {
        throw "追跡中の update.json が見つかりません。"
    }
    if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) {
        throw "update.json が見つかりません: $manifestPath"
    }

    try {
        $actual = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    }
    catch {
        throw "update.json を読み取れません: $manifestPath"
    }
    $expected = New-UpdateManifest $Context $Context.Tag
    foreach ($property in @("schemaVersion", "version", "releaseTag", "releasePageUrl", "packageFormatVersion", "minimumUpdaterVersion")) {
        if ([string]$actual.$property -cne [string]$expected.$property) {
            throw "update.json の $property が local zip と一致しません。"
        }
    }
    if ([string]::IsNullOrWhiteSpace([string]$actual.publishedAt)) {
        throw "update.json の publishedAt が空です。"
    }

    # 先頭の資産をアプリが初期選択するため、並び順も照合します。
    $actualAssets = @($actual.assets)
    $expectedAssets = @($expected.assets)
    if ($actualAssets.Count -ne $expectedAssets.Count) {
        throw "update.json の asset 数が local zip と一致しません。"
    }
    for ($index = 0; $index -lt $expectedAssets.Count; $index++) {
        $actualAsset = $actualAssets[$index]
        $expectedAsset = $expectedAssets[$index]
        foreach ($property in @("kind", "label", "fileName", "url", "sha256", "sizeBytes", "includesChartInfoMetadata")) {
            if ([string]$actualAsset.$property -cne [string]$expectedAsset.$property) {
                throw "update.json の asset $property が local zip と一致しません: $($expectedAsset.fileName)"
            }
        }
    }
}

function New-LocalTag {
    param(
        [Parameter(Mandatory)][string]$Tag,
        [Parameter(Mandatory)][string]$ExpectedCommit
    )

    $existing = Get-LocalTagCommit $Tag
    if ($null -ne $existing) {
        if ($existing -ne $ExpectedCommit) {
            throw "既存 tag $Tag が現在の HEAD を指していません: tag=$existing head=$ExpectedCommit"
        }
        Write-Host "  タグ $Tag は現在の HEAD を指しています" -ForegroundColor Yellow
        return
    }
    Invoke-GitChecked @("tag", $Tag)
    Write-Host "  タグ $Tag を作成しました" -ForegroundColor Green
}

function Push-Tag {
    param([Parameter(Mandatory)][string]$Tag)

    Invoke-GitChecked @("push", "origin", "refs/tags/${Tag}:refs/tags/${Tag}")
    Assert-RemoteTagMatchesLocal $Tag
}

function Sync-DraftRelease {
    param(
        [Parameter(Mandatory)]$Context,
        [Parameter(Mandatory)][string]$Tag,
        [switch]$Prerelease
    )

    $paragraph = Get-ReleaseSourceParagraph $Tag
    $notesPath = Join-Path $releaseTemp.FullName "release-notes.md"

    if (Test-ReleaseExists $Tag) {
        $existing = Get-ReleaseInfo $Tag
        if (-not $existing.isDraft) {
            throw "GitHub Release $Tag は既に公開済みです。"
        }
        Assert-ReleaseKind $Tag $existing $Prerelease.IsPresent
        $body = [string]$existing.body
        $updatedBody = Get-ReleaseBodyWithSourceParagraph $body $paragraph

        $expectedNames = @($Context.ReleaseAssets | ForEach-Object { $_.Name })
        foreach ($remoteAsset in $existing.assets) {
            if ($expectedNames -cnotcontains [string]$remoteAsset.name) {
                Write-Host "  余剰 release asset を削除: $($remoteAsset.name)"
                Invoke-GhChecked @("release", "delete-asset", $Tag, [string]$remoteAsset.name, "--yes")
            }
        }
        $missingPaths = @(foreach ($asset in $Context.ReleaseAssets) {
            $match = $existing.assets | Where-Object { Test-ReleaseAssetMatchesLocal $_ $asset }
            if (-not $match) { $asset.FullName }
        })
        if ($missingPaths.Count -gt 0) {
            Invoke-GhChecked (@("release", "upload", $Tag) + $missingPaths + @("--clobber"))
        }

        # GitHub 上で編集した下書きの本文と題名を保持し、先頭の案内が必要な場合だけ本文を更新します。
        if ($updatedBody -cne $body) {
            [IO.File]::WriteAllText($notesPath, $updatedBody)
            Invoke-GhChecked @("release", "edit", $Tag, "--notes-file", $notesPath)
        }
    }
    else {
        $body = [string](Get-Content -LiteralPath $Context.NotesPath -Raw -Encoding UTF8)
        [IO.File]::WriteAllText($notesPath, (Get-ReleaseBodyWithSourceParagraph $body $paragraph))
        $assetPaths = @($Context.ReleaseAssets | ForEach-Object { $_.FullName })
        $options = @("--title", $Tag, "--notes-file", $notesPath, "--verify-tag", "--draft")
        if ($Prerelease) {
            $options += @("--target", $developmentBranch, "--prerelease")
        }
        Invoke-GhChecked (@("release", "create", $Tag) + $assetPaths + $options)
    }

    $release = Get-ReleaseInfo $Tag
    Assert-ReleaseKind $Tag $release $Prerelease.IsPresent
    if (-not $release.isDraft) {
        throw "GitHub Release $Tag は下書きではありません。"
    }
    Assert-ReleaseAssetsMatchLocal $Context $release
    Assert-ReleaseSourceParagraph $Tag $release
}

function Invoke-CreateDraft {
    param([Parameter(Mandatory)]$Context)

    Write-Host "`n=== ドラフトリリースの作成 ===" -ForegroundColor Cyan
    Assert-OnBranch $publicBranch
    Assert-WorkingTreeClean
    $sourceHead = Get-GitHead
    Assert-RemoteBranchIsAncestorOfHead $publicBranch
    Assert-TagDoesNotPointElsewhere $Context.Tag $sourceHead

    $manifest = New-UpdateManifest $Context $Context.Tag
    Write-UpdateManifest $manifest
    Build-PublicDocSite

    $staged = @(Stage-GeneratedArtifacts)
    $existingLocalTag = Get-LocalTagCommit $Context.Tag
    if ($null -ne $existingLocalTag -and $staged.Count -gt 0) {
        throw "既存 tag $($Context.Tag) は現在の HEAD を指していますが、生成物に差分があります。tag を付け替えずに停止します。"
    }
    if ($staged.Count -gt 0) {
        Invoke-GitChecked @("commit", "-m", "Release $($Context.Tag)")
    }

    $releaseHead = Get-GitHead
    New-LocalTag $Context.Tag $releaseHead
    Push-Tag $Context.Tag

    Sync-DraftRelease $Context $Context.Tag
    Assert-WorkingTreeClean
    Write-Host "  draft Release 作成完了。main は push していません。" -ForegroundColor Green
}

function Invoke-CreatePrereleaseDraft {
    param([Parameter(Mandatory)]$Context)

    Write-Host "`n=== プレリリース検証用ドラフトの作成 ===" -ForegroundColor Cyan
    Assert-OnBranch $developmentBranch
    Assert-WorkingTreeClean
    $sourceHead = Get-GitHead
    $previewTag = Get-PrereleaseTag $Context.Tag
    Assert-TagDoesNotPointElsewhere $previewTag $sourceHead

    New-LocalTag $previewTag $sourceHead
    Push-Tag $previewTag

    Sync-DraftRelease $Context $previewTag -Prerelease
    Assert-WorkingTreeClean
    if ((Get-GitHead) -ne $sourceHead) {
        throw "preview 作成中に source HEAD が変わりました。"
    }
    Write-Host "  preview draft Release 作成完了。dev のソースと正式版の追跡ファイルは変更していません。" -ForegroundColor Green
}

function Invoke-PublishDraft {
    param([Parameter(Mandatory)]$Context)

    Write-Host "`n=== ドラフトリリースの公開 ===" -ForegroundColor Cyan
    Assert-OnBranch $publicBranch
    Assert-WorkingTreeClean
    Assert-HeadMatchesTag $Context.Tag
    Assert-RemoteTagMatchesLocal $Context.Tag
    Assert-UpdateManifestMatchesLocal $Context
    Assert-RemoteBranchIsAncestorOfHead $publicBranch

    if (-not (Test-ReleaseExists $Context.Tag)) {
        throw "GitHub Release draft が見つかりません: $($Context.Tag)"
    }
    $info = Get-ReleaseInfo $Context.Tag
    Assert-ReleaseKind $Context.Tag $info $false
    Assert-ReleaseAssetsMatchLocal $Context $info
    Assert-ReleaseSourceParagraph $Context.Tag $info

    if ($info.isDraft) {
        Write-Host "  draft Release を publish します..."
        Invoke-GhChecked @("release", "edit", $Context.Tag, "--draft=false")
    }
    else {
        Write-Host "  GitHub Release は既に公開済みです。" -ForegroundColor Yellow
    }
    $published = Get-ReleaseInfo $Context.Tag
    Assert-ReleaseKind $Context.Tag $published $false
    if ($published.isDraft) {
        throw "GitHub Release $($Context.Tag) の公開を確認できませんでした。"
    }
    Assert-ReleaseAssetsMatchLocal $Context $published
    Assert-ReleaseSourceParagraph $Context.Tag $published

    Write-Host "  release commit を main へ通常 push します..."
    Invoke-GitChecked @("push", "origin", "HEAD:refs/heads/$publicBranch")
    Assert-RemoteBranchMatchesLocalHead $publicBranch
    Write-Host "  Release と main への反映が完了しました。" -ForegroundColor Green
}

Write-Host "=== 前提条件の確認 ===" -ForegroundColor Cyan
Assert-ExactlyOneMode
$context = Get-ReleaseContext
Assert-SourceMatchesCatalog $context.SourceCommit
$releaseTemp = [IO.Directory]::CreateTempSubdirectory("bms-release-")
$ffmpegSourcePath = Join-Path $releaseTemp.FullName $ffmpegSourceZipName
New-FFmpegSourceArchive $context.SourceCommit $ffmpegSourcePath
$context.ReleaseAssets = $context.AppAssets + (Get-LocalReleaseAsset $ffmpegSourcePath)
Assert-GhAuthenticated
Write-Host "  対象バージョン: $($context.Tag)"
Write-Host "  リリースノート: $($context.NotesPath)"
foreach ($asset in $context.ReleaseAssets) {
    Write-Host "  asset: $($asset.FullName)"
}

if ($CreateDraft) {
    Invoke-CreateDraft $context
}
elseif ($CreatePrereleaseDraft) {
    Invoke-CreatePrereleaseDraft $context
}
else {
    Invoke-PublishDraft $context
}
}
finally {
    Pop-Location
    if ($null -ne $releaseTemp) {
        $releaseTemp.Delete($true)
    }
}
