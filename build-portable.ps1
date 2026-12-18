#requires -Version 7.0
[CmdletBinding()]
param(
    [switch]$NoRestore,
    [switch]$BuildOnly
)

$ErrorActionPreference = 'Stop'
$dotnet = Join-Path $PSScriptRoot '.tools/dotnet/dotnet.exe'
if (-not (Test-Path -LiteralPath $dotnet -PathType Leaf)) {
    $dotnet = (Get-Command dotnet -CommandType Application -TotalCount 1 -ErrorAction Stop).Source
}
$project = Join-Path $PSScriptRoot 'src/FanTemp/FanTemp.csproj'
$guide = Join-Path $PSScriptRoot 'PORTABLE.md'
$guideName = '使用说明(必读) - README.txt'
if (-not (Test-Path -LiteralPath $guide -PathType Leaf)) { throw "缺少 $guide" }

$props = [xml](Get-Content -LiteralPath (Join-Path $PSScriptRoot 'src/Directory.Build.props') -Raw)
$version = $props.Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw '版本号应为主版本号.次版本号.修订号。' }
$name = "FanTemp-V$version"
$languageFiles = @('de', 'en', 'es', 'fr', 'ja', 'ko', 'ru', 'zh-tw', 'zh') | ForEach-Object { "resources/lang/$_.json" }

# 同一份中英文说明供源码和便携版使用。TXT 可以直接用记事本打开。
$instructions = (Get-Content -LiteralPath $guide -Raw -Encoding utf8) -replace '(?m)^#{1,3} ', ''
$instructions = $instructions.Replace('**', '').Replace('`', '')

# 根目录只允许启动程序和使用说明，其余文件按用途放在 resources 下。
$fpsFiles = @('resources/PresentMon/PresentMon.exe', 'resources/PresentMon/LICENSE.txt', 'resources/PresentMon/THIRD_PARTY.txt')
$required = @(
    'FanTemp.exe', $guideName,
    'resources/licenses/LICENSE', 'resources/licenses/THIRD-PARTY-NOTICES.md'
) + $languageFiles + $fpsFiles
foreach ($group in 'themes', 'plugins') {
    $folder = Join-Path $PSScriptRoot "src/FanTemp/resources/$group"
    $templates = @(Get-ChildItem -LiteralPath $folder -File -Filter '*.json')
    if (!$templates.Count) { throw "缺少资源 $folder" }
    $required += $templates | ForEach-Object { "resources/$group/$($_.Name)" }
}
if ('resources/themes/DarkFlat_Classic.json' -notin $required) { throw '缺少默认主题' }

# 便携包复用系统安装的桌面运行时。BuildOnly 只生成解压目录。
$oldHome = $env:DOTNET_CLI_HOME
$oldPackages = $env:NUGET_PACKAGES
Push-Location -LiteralPath $PSScriptRoot
try {
    $env:DOTNET_CLI_HOME = Join-Path $PSScriptRoot '.tools/home'
    $env:NUGET_PACKAGES = Join-Path $PSScriptRoot '.tools/packages'
    $sdk = & $dotnet --version | Select-Object -Last 1
    if ($LASTEXITCODE -ne 0 -or $sdk -notmatch '^10\.') { throw '需要 .NET 10 SDK。' }
    # 便携目录可能含用户配置，重复构建时只给该目录加后缀。
    $outputBase = Join-Path $PSScriptRoot "dist/$name-Portable-win-x64"
    $output = $outputBase
    while (Test-Path -LiteralPath $output) {
        $output = $outputBase + '-' + (Get-Date -Format 'yyyyMMdd-HHmmssfff')
    }
    New-Item -ItemType Directory -Path $output | Out-Null
    $options = @('publish', $project, '-c', 'Release', '-r', 'win-x64', '--self-contained', 'false',
        '-p:PublishTrimmed=false', '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true',
        '-o', $output)
    if ($NoRestore) { $options += '--no-restore' }
    & $dotnet @options
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish 失败，退出码 $LASTEXITCODE" }

    $edition = '轻量便携版需要 .NET Desktop Runtime 10 x64。 / This portable build requires .NET Desktop Runtime 10 x64.'
    [IO.File]::WriteAllText((Join-Path $output $guideName), "$edition`n`n$instructions", [Text.UTF8Encoding]::new($false))

    if ((Get-FileHash -LiteralPath (Join-Path $output $fpsFiles[0])).Hash -ne '809C339627136CB618B1C702A330045614D90BED42A9A4C74F0D817D8142845A') {
        throw 'PresentMon 2.6.1 x64 SHA-256 校验失败'
    }
    foreach ($relative in $required) {
        $path = Join-Path $output $relative
        if (-not (Test-Path -LiteralPath $path -PathType Leaf) -or (Get-Item -LiteralPath $path).Length -eq 0) {
            throw "发布文件缺失或为空 $relative"
        }
    }
    $files = Get-ChildItem -LiteralPath $output -Recurse -File -Force | Sort-Object FullName
    foreach ($file in $files) {
        $relative = [IO.Path]::GetRelativePath($output, $file.FullName).Replace('\', '/')
        if ($file.Name -like 'settings.json*' -or $file.Name -like '*History.json' -or
            $file.Name -like 'LiteMonitor.Updater.*' -or $file.Name -like 'PawnIO_setup.*') {
            throw "发现用户数据或外部安装程序，停止打包 $relative"
        }
        if ($relative -cnotin $required) {
            throw "发现意外文件，停止打包 $relative"
        }
    }

    $info = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $output 'FanTemp.exe'))
    if ($info.ProductName -ne 'FanTemp' -or $info.ProductVersion -ne "V$version" -or $info.FileVersion -ne "$version.0") {
        throw '程序版本与发布包不一致 FanTemp.exe'
    }
    Write-Output (Join-Path $output 'FanTemp.exe')
}
finally {
    Pop-Location
    $env:DOTNET_CLI_HOME = $oldHome
    $env:NUGET_PACKAGES = $oldPackages
}

if ($BuildOnly) { return }

$release = Join-Path $PSScriptRoot '发布'
[void][IO.Directory]::CreateDirectory($release)
$portableZip = Join-Path $release "$name-Portable-win-x64.zip"
$sourceZip = Join-Path $release "$name-Source.zip"

# 源码包只收录构建与测试输入，避免夹带参考仓库、个人配置、SDK 或编译结果。
$sourceEntries = @(
    'FanTemp.slnx', 'src/Directory.Build.props', 'build-portable.ps1', '.gitignore',
    'README.md', 'README.en.md', 'DEVELOPMENT.md', 'PORTABLE.md', 'LICENSE', 'THIRD-PARTY-NOTICES.md',
    'docs/images/panel-zh.png', 'docs/images/fans-zh.png', 'docs/images/curve-zh.png',
    'docs/images/panel-en.png', 'docs/images/fans-en.png', 'docs/images/curve-en.png'
)
$sourceEntries += ($languageFiles + $fpsFiles) | ForEach-Object { "src/FanTemp/$_" }
$sourceEntries += foreach ($file in (Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'src'), (Join-Path $PSScriptRoot 'tests') -Recurse -File | Sort-Object FullName)) {
    $relative = [IO.Path]::GetRelativePath($PSScriptRoot, $file.FullName).Replace('\', '/')
    if ($relative -match '/(bin|obj|\.vs|\.git)/') { continue }
    if ($relative -match '\.(cs|csproj|resx|manifest)$' -or
        $relative -match '^src/FanTemp/resources/(assets/[^/]+\.(ico|png)|(plugins|themes)/[^/]+\.json)$') {
        $relative
    }
}

function New-FanTempArchive([string]$zipPath, [string]$base, [string]$prefix, [string[]]$paths) {
    $zip = [IO.Compression.ZipFile]::Open($zipPath, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($path in $paths) {
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                $zip, (Join-Path $base $path), "$prefix/$path",
                [IO.Compression.CompressionLevel]::Optimal) | Out-Null
        }
    }
    finally { $zip.Dispose() }

    $check = [IO.Compression.ZipFile]::OpenRead($zipPath)
    try {
        if ($check.Entries.Count -ne $paths.Count) { throw "压缩包文件数量不符 $zipPath" }
        foreach ($path in $paths) {
            $entry = $check.GetEntry("$prefix/$path")
            if ($null -eq $entry -or $entry.Length -ne [IO.FileInfo]::new((Join-Path $base $path)).Length) {
                throw "压缩包文件缺失或大小不符 $path"
            }
        }
    }
    finally { $check.Dispose() }
}

# 迁移旧的三包发布时，同版轻量包也要先验证，再随整套旧包归档。
function Get-FanTempReleaseFiles {
    foreach ($app in Get-ChildItem -LiteralPath $release -File) {
        if ($app.Name -notmatch '^(FanTemp-V\d+\.\d+(?:\.\d+)?)-Portable-win-x64(-\d{8}-\d{9})?\.zip$') { continue }
        $product = $Matches[1]
        $suffix = $Matches[2]
        $source = Join-Path $release "$product-Source$suffix.zip"
        if (-not (Test-Path -LiteralPath $source -PathType Leaf)) { continue }
        $light = Join-Path $release "$product-FrameworkDependent-win-x64$suffix.zip"
        $files = @($app, (Get-Item -LiteralPath $source))
        if (Test-Path -LiteralPath $light -PathType Leaf) { $files += Get-Item -LiteralPath $light }
        foreach ($file in $files) {
            if ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "发布包是链接，停止替换 $file" }
            $entry = if ($file.FullName -eq $source) { "$product-Source/FanTemp.slnx" } else { 'FanTemp/FanTemp.exe' }
            $zip = [IO.Compression.ZipFile]::OpenRead($file.FullName)
            try { if (!$zip.GetEntry($entry)) { throw "无法识别发布包，停止替换 $file" } }
            finally { $zip.Dispose() }
        }
        $files
    }
}

$staging = Join-Path $PSScriptRoot 'dist'
$pending = [ordered]@{}
foreach ($target in $portableZip, $sourceZip) {
    $pending[$target] = Join-Path $staging ([IO.Path]::GetRandomFileName())
}
try {
    New-FanTempArchive $pending[$portableZip] $output 'FanTemp' $required
    New-FanTempArchive $pending[$sourceZip] $PSScriptRoot "$name-Source" $sourceEntries
    if ((Get-Item -LiteralPath $release).Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw '发布目录是链接，停止替换。'
    }
    $previous = @(Get-FanTempReleaseFiles)
    foreach ($target in $pending.Keys) {
        if ((Test-Path -LiteralPath $target) -and $target -notin $previous.FullName) {
            throw "目标不是本项目的完整发布包，已保留原文件 $target"
        }
    }

    # 跨版本归档旧包，同版本重打包只暂存到新包就位。
    $migrate = @($previous | Where-Object { !$pending.Contains($_.FullName) }).Count -gt 0
    $backup = if ($migrate) {
        Join-Path $PSScriptRoot ('.tools/release-history-' + (Get-Date -Format 'yyyyMMdd-HHmmssfff'))
    } else { "$($pending[$portableZip]).bak" }
    if ($previous.Count) { New-Item -ItemType Directory -Path $backup | Out-Null }
    $saved = @()
    $installed = @()
    try {
        foreach ($file in $previous) {
            [IO.File]::Move($file.FullName, (Join-Path $backup $file.Name))
            $saved += $file
        }
        foreach ($target in $pending.Keys) {
            [IO.File]::Move($pending[$target], $target)
            $installed += $target
        }
    }
    catch {
        foreach ($target in $installed) { [IO.File]::Move($target, $pending[$target]) }
        foreach ($file in $saved) { [IO.File]::Move((Join-Path $backup $file.Name), $file.FullName) }
        if ($previous.Count) { [IO.Directory]::Delete($backup) }
        throw
    }
    if ($migrate) { Write-Output "历史发布包已归档到 $backup" }
    elseif ($saved.Count) {
        foreach ($file in $saved) { [IO.File]::Delete((Join-Path $backup $file.Name)) }
        [IO.Directory]::Delete($backup)
    }
}
finally {
    foreach ($temp in $pending.Values) { [IO.File]::Delete($temp) }
}

Write-Output $pending.Keys
