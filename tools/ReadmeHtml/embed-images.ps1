#Requires -Version 5.1
<#
    embed-images.ps1

    README.html の絵を、HTML の中に埋め込む (README.html だけを別の場所へ移しても、絵が出るように)。

    絵の元のファイルは、<img> の data-file に書く (リポジトリの直下からのパス)。このスクリプトが、src を data: の形に書き直す。
    絵を撮り直したとき・差し替えたときに走らせる。何度走らせても同じ結果になる。
    新しい絵を足すときは、<img data-file="docs/readme/x.png" src="" alt="..."> と書いてから走らせる。

    実行:   powershell -File tools\ReadmeHtml\embed-images.ps1
#>

$ErrorActionPreference = "Stop"

$root = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$page = Join-Path $root "README.html"
$utf8 = New-Object System.Text.UTF8Encoding $false
$html = [System.IO.File]::ReadAllText($page, $utf8)

$embed = {
    param($m)
    $file = $m.Groups[1].Value
    # 無いファイルは ReadAllBytes が投げる (README.html は書き換えない)
    $bytes = [System.IO.File]::ReadAllBytes((Join-Path $root $file))
    '<img data-file="' + $file + '" src="data:image/png;base64,' + [Convert]::ToBase64String($bytes) + '"'
}
$html = [regex]::Replace($html, '<img data-file="([^"]+)" src="[^"]*"', $embed)

# 埋め込めていない絵が 1 つでも在れば、書かずに失敗にする
$all = [regex]::Matches($html, '<img\b').Count
$done = [regex]::Matches($html, '<img data-file="[^"]+" src="data:image/png;base64,[^"]+"').Count
if ($all -eq 0 -or $all -ne $done) {
    throw "埋め込めない <img> が在ります (全部 $all 個、埋め込めた物 $done 個)。data-file と src の順に書いてください。"
}

[System.IO.File]::WriteAllText($page, $html, $utf8)
Write-Host ("README.html に絵を {0} 個埋め込みました ({1:N1} MB)" -f $done, ((Get-Item -LiteralPath $page).Length / 1MB))
