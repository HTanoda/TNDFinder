#Requires -Version 5.1
<#
    build.ps1

    TND Finder の配布物 (インストーラー) をビルドする:
      0. Directory.Build.props の <Version> を読み取る。setup.iss の AppId / AppMutex の GUID が
         src\TndFinder.App\Services\AppIdentity.cs の AppId と一致することを確かめる。
      1. dotnet publish (Release, win-x64, self-contained, ReadyToRun) を dist\publish に出力
      2. 同梱確認: 本番機 (オフライン・.NET 未インストール) で動くのに要るファイルが
         dist\publish にそろっていることを確かめる
      3. ISCC (Inno Setup 7) に /DMyAppVersion を渡してインストーラーを dist に出力
      4. 生成された dist\TNDFinder-Setup-<version>.exe の存在とサイズを確認

    バージョンは Directory.Build.props を唯一の正とする (setup.iss には埋め込まない)。
    本番機では実行しない。開発機でのみ使う (NuGet の復元はローカルのキャッシュから)。

    実行:   powershell -File installer\build.ps1
    ISCC だけやり直す (dist\publish を作り直さない): powershell -File installer\build.ps1 -SkipPublish

    構成 (Release) とランタイム (win-x64) は定数で、引数では変えられない。
    setup.iss は publish 出力を本番の名前 (TNDFinder-Setup-<version>.exe) で包むので、
    Debug をここから作れると、検証用の実行ファイルが本番の名前で配布されうる。
#>

[CmdletBinding()]
param(
    [switch]$SkipPublish
)

$ErrorActionPreference = "Stop"

# 配布物は必ずこの組み合わせで作る (引数では変えられない)。
$Configuration = "Release"
$RuntimeIdentifier = "win-x64"

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$AppProject = Join-Path $RepoRoot "src\TndFinder.App\TndFinder.App.csproj"
$AppIdentityCs = Join-Path $RepoRoot "src\TndFinder.App\Services\AppIdentity.cs"
$PublishDir = Join-Path $RepoRoot "dist\publish"
$DistDir = Join-Path $RepoRoot "dist"
$SetupIss = Join-Path $PSScriptRoot "setup.iss"
$BuildPropsPath = Join-Path $RepoRoot "Directory.Build.props"
$IsccPath = "C:\Program Files\Inno Setup 7\ISCC.exe"
$IsccFallbackPath = "C:\Program Files (x86)\Inno Setup 6\ISCC.exe"

# 本番機で動くのに要るファイル (dist\publish 直下)。Vanara*.dll は publish 時の実物を別に列挙する。
$RequiredFiles = @(
    "TndFinder.exe",
    "TndFinder.dll",
    "e_sqlite3.dll",
    "Microsoft.Data.Sqlite.dll",
    "SQLitePCLRaw.core.dll",
    "SQLitePCLRaw.provider.e_sqlite3.dll",
    "SQLitePCLRaw.batteries_v2.dll",
    "CommunityToolkit.Mvvm.dll",
    "Vanara.PInvoke.Shell32.dll",
    "Vanara.Windows.Shell.dll",
    "TndFinder.Core.dll",
    "TndFinder.Storage.dll",
    "TndFinder.Shell.dll",
    "coreclr.dll",
    "hostfxr.dll",
    "hostpolicy.dll",
    "PresentationFramework.dll",
    "PresentationFramework.Fluent.dll",
    "wpfgfx_cor3.dll"
)

# UTF-8 のテキストを読む (Get-Content の既定の cp932 を通さない。読むだけで書き戻さない)。
function Read-Utf8Text([string]$Path) {
    return [System.IO.File]::ReadAllText($Path, [System.Text.Encoding]::UTF8)
}

Write-Host "=== 0/4: バージョンと AppId の確認 ===" -ForegroundColor Cyan
if (-not (Test-Path -LiteralPath $BuildPropsPath)) {
    throw "Directory.Build.props が見つかりません: $BuildPropsPath (バージョンの取得元が無いため中止します)。"
}

[xml]$buildProps = Read-Utf8Text $BuildPropsPath
$versionNode = $buildProps.Project.PropertyGroup.Version
$AppVersion = if ($versionNode -is [System.Array]) { $versionNode | Where-Object { $_ } | Select-Object -First 1 } else { $versionNode }
if ([string]::IsNullOrWhiteSpace($AppVersion)) {
    throw "Directory.Build.props に <Version> が見つかりません ($BuildPropsPath)。インストーラーのバージョンを決められないため中止します。"
}
Write-Host "バージョン: $AppVersion (Directory.Build.props より)" -ForegroundColor Green

$guidPattern = '[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}'
$identityMatch = [regex]::Match((Read-Utf8Text $AppIdentityCs), 'AppId\s*=\s*"\{(' + $guidPattern + ')\}"')
if (-not $identityMatch.Success) {
    throw "AppIdentity.cs から AppId を読み取れません: $AppIdentityCs"
}
$appGuid = $identityMatch.Groups[1].Value.ToUpperInvariant()

$issText = Read-Utf8Text $SetupIss
$issAppId = [regex]::Match($issText, '(?m)^AppId=\{\{(' + $guidPattern + ')\}\s*$')
$issMutex = [regex]::Match($issText, '(?m)^AppMutex=Local\\TndFinder\.SingleInstance\.\{\{(' + $guidPattern + ')\}\s*$')
if (-not $issAppId.Success) {
    throw "setup.iss の AppId 行を読み取れません (AppId={{GUID} の形であること): $SetupIss"
}
if (-not $issMutex.Success) {
    throw "setup.iss の AppMutex 行を読み取れません (AppMutex=Local\TndFinder.SingleInstance.{{GUID} の形であること): $SetupIss"
}
foreach ($pair in @(@("AppId", $issAppId), @("AppMutex", $issMutex))) {
    $value = $pair[1].Groups[1].Value.ToUpperInvariant()
    if ($value -ne $appGuid) {
        throw "setup.iss の $($pair[0]) の GUID ($value) が AppIdentity.cs の AppId ($appGuid) と一致しません。AppId は以後変更しない値です。"
    }
}
Write-Host "AppId: {$appGuid} (AppIdentity.cs と setup.iss の AppId / AppMutex が一致)" -ForegroundColor Green

if ($SkipPublish) {
    Write-Host "=== 1/4: dotnet publish (省略: -SkipPublish) ===" -ForegroundColor Yellow
    if (-not (Test-Path -LiteralPath $PublishDir)) {
        throw "-SkipPublish が指定されましたが dist\publish がありません: $PublishDir (一度 -SkipPublish なしで実行してください)。"
    }
}
else {
    Write-Host "=== 1/4: dotnet publish ($Configuration, $RuntimeIdentifier, self-contained, ReadyToRun) ===" -ForegroundColor Cyan
    if (Test-Path -LiteralPath $PublishDir) {
        Remove-Item -LiteralPath $PublishDir -Recurse -Force
    }

    dotnet publish $AppProject `
        -c $Configuration `
        -r $RuntimeIdentifier `
        --self-contained `
        -p:PublishReadyToRun=true `
        -o $PublishDir

    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish が失敗しました (終了コード $LASTEXITCODE)。"
    }
    Write-Host "publish 完了: $PublishDir" -ForegroundColor Green
}

Write-Host "=== 2/4: 同梱確認 ===" -ForegroundColor Cyan
$missing = @()
foreach ($name in $RequiredFiles) {
    if (Test-Path -LiteralPath (Join-Path $PublishDir $name) -PathType Leaf) {
        Write-Host "  OK  $name"
    }
    else {
        Write-Host "  NG  $name" -ForegroundColor Red
        $missing += $name
    }
}
$vanara = @(Get-ChildItem -LiteralPath $PublishDir -Filter "Vanara*.dll" -File | Sort-Object Name)
foreach ($f in $vanara) {
    Write-Host "  OK  $($f.Name) (Vanara)"
}
if ($vanara.Count -eq 0) {
    $missing += "Vanara*.dll"
}
if ($missing.Count -gt 0) {
    throw "dist\publish に必要なファイルがありません: $($missing -join ', ')。本番機 (オフライン) では動かないため中止します。"
}
$publishFiles = @(Get-ChildItem -LiteralPath $PublishDir -Recurse -File)
$publishBytes = ($publishFiles | Measure-Object -Property Length -Sum).Sum
Write-Host ("同梱確認 OK: {0} ファイル、{1:N1} MB (Vanara*.dll {2} 個)" -f $publishFiles.Count, ($publishBytes / 1MB), $vanara.Count) -ForegroundColor Green

Write-Host "=== 3/4: ISCC でインストーラーをビルド ===" -ForegroundColor Cyan
$iscc = $IsccPath
if (-not (Test-Path -LiteralPath $iscc)) {
    if (Test-Path -LiteralPath $IsccFallbackPath) {
        Write-Warning "Inno Setup 7 の ISCC.exe が見つかりません ($IsccPath)。Inno Setup 6 で代用します: $IsccFallbackPath"
        $iscc = $IsccFallbackPath
    }
    else {
        throw "ISCC.exe が見つかりません: $IsccPath (Inno Setup 7 が未インストールの可能性)。"
    }
}

& $iscc "/DMyAppVersion=$AppVersion" $SetupIss
if ($LASTEXITCODE -ne 0) {
    throw "ISCC のビルドが失敗しました (終了コード $LASTEXITCODE)。"
}

Write-Host "=== 4/4: 生成物の確認 ===" -ForegroundColor Cyan
$ExpectedExe = Join-Path $DistDir "TNDFinder-Setup-$AppVersion.exe"
if (-not (Test-Path -LiteralPath $ExpectedExe -PathType Leaf)) {
    throw "期待するインストーラーが見つかりません: $ExpectedExe (バージョン不一致、または setup.iss の OutputBaseFilename を確認してください)。"
}

$exeSizeBytes = (Get-Item -LiteralPath $ExpectedExe).Length
$exeSizeMb = [Math]::Round($exeSizeBytes / 1MB, 1)
Write-Host "インストーラーのビルドが完了しました: $ExpectedExe ($exeSizeBytes bytes, ${exeSizeMb} MB)" -ForegroundColor Green
