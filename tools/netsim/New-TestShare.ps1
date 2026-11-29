#Requires -RunAsAdministrator
<#
.SYNOPSIS
    切断の再現用に、ローカルの SMB 共有 tndtest を作って T: に割り当てる (TND Finder Task 22)。
.DESCRIPTION
    D:\tndtest-share (と中の sub フォルダー) を作り、New-SmbShare で \\localhost\tndtest として共有し
    (フルアクセスは今の利用者)、net use で T: に割り当てる。管理者の PowerShell で実行する。
    手順と記録欄は同じフォルダーの README.md。
#>
[CmdletBinding()]
param(
    [string]$Path = 'D:\tndtest-share',
    [string]$Name = 'tndtest',
    [string]$Drive = 'T:'
)

$ErrorActionPreference = 'Stop'
try {
    # -Force: 既にあればそのまま (中身には触れない)
    New-Item -ItemType Directory -Path $Path -Force | Out-Null
    $sub = Join-Path $Path 'sub'
    New-Item -ItemType Directory -Path $sub -Force | Out-Null
    $sample = Join-Path $sub 'sample.txt'
    if (-not (Get-Item -LiteralPath $sample -ErrorAction SilentlyContinue)) {
        [System.IO.File]::WriteAllText($sample, "tndtest`r`n", (New-Object System.Text.UTF8Encoding $false))
    }
    Write-Host "フォルダーを用意しました: $Path (中に sub\sample.txt)"

    $share = Get-SmbShare -Name $Name -ErrorAction SilentlyContinue
    if ($share) {
        Write-Host "共有 $Name は既にあります ($($share.Path))。作り直しません"
    }
    else {
        New-SmbShare -Name $Name -Path $Path -FullAccess $env:USERNAME | Out-Null
        Write-Host "共有を作成しました: \\localhost\$Name -> $Path (フルアクセス: $env:USERNAME)"
    }

    & net.exe use $Drive "\\localhost\$Name" /persistent:no
    if ($LASTEXITCODE -ne 0) {
        throw "net use $Drive \\localhost\$Name が失敗しました (終了コード $LASTEXITCODE)。$Drive が既に使われていないか確認してください"
    }
    Write-Host "$Drive を \\localhost\$Name に割り当てました"
    Write-Host "注意: 管理者の PowerShell で割り当てたドライブは、通常の権限で動く TND Finder からは見えないことがあります。"
    Write-Host "      TND Finder から $Drive が見えないときは、通常の PowerShell でも次を実行してください: net use $Drive \\localhost\$Name /persistent:no"
    exit 0
}
catch {
    Write-Host "テスト用の共有を作成できませんでした: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
