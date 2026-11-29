#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Disconnect-TestShare.ps1 で消した共有 tndtest を作り直して、T: の接続を戻す (TND Finder Task 22)。
.DESCRIPTION
    New-SmbShare -Name tndtest -Path D:\tndtest-share -FullAccess 今の利用者 をやり直す。
    T: の割り当ては New-TestShare.ps1 のときのまま使う。管理者の PowerShell で実行する。
#>
[CmdletBinding()]
param(
    [string]$Path = 'D:\tndtest-share',
    [string]$Name = 'tndtest'
)

$ErrorActionPreference = 'Stop'
try {
    $share = Get-SmbShare -Name $Name -ErrorAction SilentlyContinue
    if ($share) {
        Write-Host "共有 $Name は既にあります ($($share.Path))。何もしません"
        exit 0
    }
    # 共有するフォルダーが無いと New-SmbShare が失敗する (New-TestShare.ps1 を先に実行する)
    Get-Item -LiteralPath $Path | Out-Null
    New-SmbShare -Name $Name -Path $Path -FullAccess $env:USERNAME | Out-Null
    Write-Host "共有を作り直しました: \\localhost\$Name -> $Path (フルアクセス: $env:USERNAME)"
    exit 0
}
catch {
    Write-Host "テスト用の共有を作り直せませんでした: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
