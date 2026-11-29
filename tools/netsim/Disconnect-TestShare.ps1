#Requires -RunAsAdministrator
<#
.SYNOPSIS
    テスト用の共有 tndtest を消して、T: の切断を再現する (TND Finder Task 22)。
.DESCRIPTION
    Remove-SmbShare -Name tndtest -Force。T: の割り当ては残るので、以後 T:\ へのアクセスは
    Win32 67 (ERROR_BAD_NET_NAME) か 53 (ERROR_BAD_NETPATH) になる。フォルダーの中身は消さない。
    戻すときは Reconnect-TestShare.ps1。管理者の PowerShell で実行する。
#>
[CmdletBinding()]
param(
    [string]$Name = 'tndtest'
)

$ErrorActionPreference = 'Stop'
try {
    $share = Get-SmbShare -Name $Name -ErrorAction SilentlyContinue
    if (-not $share) {
        Write-Host "共有 $Name はありません (既に切断済み)。何もしません"
        exit 0
    }
    Remove-SmbShare -Name $Name -Force
    Write-Host "共有を削除しました: \\localhost\$Name ($($share.Path) の中身はそのまま)"
    Write-Host "以後、割り当てたドライブへのアクセスは Win32 67 または 53 になります。戻すときは Reconnect-TestShare.ps1"
    exit 0
}
catch {
    Write-Host "テスト用の共有を削除できませんでした: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
