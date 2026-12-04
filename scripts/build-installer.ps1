param(
    [string]$Version = ""
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

$RepoRoot = Split-Path -Parent $PSScriptRoot
$VersionFile = Join-Path $RepoRoot "version.txt"
$MetadataFile = Join-Path $RepoRoot "Shared\AppMetadata.cs"
$AppProject = Join-Path $RepoRoot "LanControlWpf\LanControlWpf.csproj"
$SetupProject = Join-Path $RepoRoot "LanControlSetup\LanControlSetup.csproj"
$ExtraDllDir = Join-Path $RepoRoot "补充DLL"
$ReleaseDir = Join-Path $RepoRoot "release"

# 1. 解析并同步版本号
if ([string]::IsNullOrWhiteSpace($Version)) {
    if (-not (Test-Path $VersionFile)) {
        throw "未找到版本文件: $VersionFile"
    }
    $Version = (Get-Content $VersionFile -Raw).Trim()
} else {
    $Version = $Version.Trim().TrimStart('v', 'V')
    Set-Content -Path $VersionFile -Value ($Version + "`r`n") -Encoding UTF8
}

if ($Version -notmatch '^\d+\.\d+\.\d+(\.\d+)?$') {
    throw "版本号格式无效: '$Version'，请使用如 1.0.0 或 1.0.0.0 的格式。"
}

$parts = $Version.Split('.')
if ($parts.Count -eq 3) {
    $DisplayVersion = $Version
    $FileVersion = "$Version.0"
} else {
    $FileVersion = $Version
    if ($parts[3] -eq "0") {
        $DisplayVersion = "$($parts[0]).$($parts[1]).$($parts[2])"
    } else {
        $DisplayVersion = $Version
    }
}

$metaContent = Get-Content -Path $MetadataFile -Raw -Encoding UTF8
$metaUpdated = $metaContent -replace 'public const string Version = "[^"]+";', "public const string Version = `"$DisplayVersion`";"
$metaUpdated = $metaUpdated -replace 'public const string FileVersion = "[^"]+";', "public const string FileVersion = `"$FileVersion`";"
if ($metaUpdated -ne $metaContent) {
    $utf8NoBom = New-Object System.Text.UTF8Encoding($false)
    [System.IO.File]::WriteAllText($MetadataFile, $metaUpdated, $utf8NoBom)
}

Write-Host "==> 目标软件版本: v$DisplayVersion ($FileVersion)" -ForegroundColor Cyan

# 2. 查找 MSBuild.exe
$msbuildCandidates = @(
    "C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe",
    "C:\Program Files\Microsoft Visual Studio\2022\Professional\MSBuild\Current\Bin\MSBuild.exe",
    "C:\Program Files\Microsoft Visual Studio\2022\Enterprise\MSBuild\Current\Bin\MSBuild.exe",
    "C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe"
)
$MSBuild = $msbuildCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $MSBuild) {
    $vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
    if (Test-Path $vswhere) {
        $MSBuild = (& $vswhere -latest -requires Microsoft.Component.MSBuild -find "MSBuild\**\Bin\MSBuild.exe" | Select-Object -First 1)
    }
}
if (-not $MSBuild -or -not (Test-Path $MSBuild)) {
    throw "未找到 Visual Studio MSBuild.exe，请确认已安装 Visual Studio 2022。"
}

# 3. 编译主程序 LanControlWpf
Write-Host "==> 正在编译主程序 LanControlWpf..." -ForegroundColor Cyan
$assetsFile = Join-Path $RepoRoot "LanControlWpf\obj\project.assets.json"
$msbuildArgs = @($AppProject, "/t:Rebuild", "/p:Configuration=Release", "/v:minimal")
if (-not (Test-Path $assetsFile)) {
    $msbuildArgs = @($AppProject, "/restore", "/t:Rebuild", "/p:Configuration=Release", "/v:minimal")
}
& $MSBuild @msbuildArgs
if ($LASTEXITCODE -ne 0) {
    throw "主程序 LanControlWpf 编译失败 (退出码 $LASTEXITCODE)。"
}

$AppBinDir = Join-Path $RepoRoot "LanControlWpf\bin\Release"
$MainExe = Join-Path $AppBinDir "LanControlTool.exe"
if (-not (Test-Path $MainExe)) {
    throw "未找到主程序编译产物: $MainExe"
}

# 4. 组装安装包载荷 payload.zip
Write-Host "==> 正在打包运行库与配置文件载荷..." -ForegroundColor Cyan
$PayloadRoot = Join-Path $RepoRoot "LanControlSetup\obj\installer-payload"
$StagingDir = Join-Path $PayloadRoot "staging"
$PayloadZip = Join-Path $PayloadRoot "payload.zip"

if (Test-Path $StagingDir) { Remove-Item $StagingDir -Recurse -Force }
if (Test-Path $PayloadZip) { Remove-Item $PayloadZip -Force }
New-Item -ItemType Directory -Path $StagingDir -Force | Out-Null

Get-ChildItem -Path $AppBinDir -File | Where-Object {
    $_.Extension -notin @(".pdb", ".xml") -and -not $_.Name.EndsWith(".vshost.exe")
} | ForEach-Object {
    Copy-Item $_.FullName -Destination (Join-Path $StagingDir $_.Name) -Force
}

if (Test-Path $ExtraDllDir) {
    Get-ChildItem -Path $ExtraDllDir -Filter "*.dll" -File | ForEach-Object {
        $targetDll = Join-Path $StagingDir $_.Name
        if (-not (Test-Path $targetDll)) {
            Copy-Item $_.FullName -Destination $targetDll -Force
        }
    }
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory(
    $StagingDir,
    $PayloadZip,
    [System.IO.Compression.CompressionLevel]::Optimal,
    $false
)

# 5. 编译单文件安装包 LanControlSetup
Write-Host "==> 正在编译单文件安装向导程序 LanControlToolSetup.exe..." -ForegroundColor Cyan
& $MSBuild $SetupProject /t:Rebuild /p:Configuration=Release "/p:PayloadZipPath=$PayloadZip" /v:minimal
if ($LASTEXITCODE -ne 0) {
    throw "安装程序 LanControlSetup 编译失败 (退出码 $LASTEXITCODE)。"
}

$BuiltSetupExe = Join-Path $RepoRoot "LanControlSetup\bin\Release\LanControlToolSetup.exe"
if (-not (Test-Path $BuiltSetupExe)) {
    throw "未找到安装程序编译产物: $BuiltSetupExe"
}

# 6. 输出到 release 目录并清理旧版免安装散落文件
if (-not (Test-Path $ReleaseDir)) {
    New-Item -ItemType Directory -Path $ReleaseDir -Force | Out-Null
}

Get-ChildItem -Path $ReleaseDir -File | Where-Object {
    $_.Extension -in @(".dll", ".pdb") -or $_.Name -in @("LanControlTool.exe", "LanControlTool.exe.config", "install.json")
} | Remove-Item -Force

$FinalInstaller = Join-Path $ReleaseDir "LanControlToolSetup.exe"
Copy-Item $BuiltSetupExe -Destination $FinalInstaller -Force

$sizeMb = [Math]::Round((Get-Item $FinalInstaller).Length / 1MB, 2)
Write-Host ""
Write-Host "==========================================================" -ForegroundColor Green
Write-Host " 安装包构建完成: release\LanControlToolSetup.exe" -ForegroundColor Green
Write-Host " 软件版本: v$DisplayVersion   大小: $sizeMb MB" -ForegroundColor Green
Write-Host " 提示: 下次发版可执行 build-wpf.cmd 1.0.1 自动更新版本号并打包" -ForegroundColor DarkGray
Write-Host "==========================================================" -ForegroundColor Green
