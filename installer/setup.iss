; -- setup.iss --
; TND Finder インストーラー (Inno Setup 7)
;
; AppId は 2026-11-09 (Task 21) に 1 回だけ生成した GUID で固定。以後変更しない (2026-11-10)。
; 変更すると旧版が孤立して二重インストールになる。値は src\TndFinder.App\Services\AppIdentity.cs の
; AppIdentity.AppId と同じで、installer\build.ps1 がビルドのたびに一致を確かめる。
;
; 確定方針 (再提案しないこと。詳細は inno-setup-packaging スキル参照):
;   - インストーラー本体 (EXE) は既定の 32-bit のまま (SetupArchitecture は設定しない)。
;     ArchitecturesAllowed / ArchitecturesInstallIn64BitMode で x64 互換機のみインストール対象にする。
;   - Inno Setup の商用ライセンスは購入しない (license.txt 上で商用利用も許諾されている)。
;   - [Code] セクションは書かない。
;
; ビルド (サポートされているのはこちらのみ): powershell -File installer\build.ps1
;   Directory.Build.props の <Version> を唯一の正として読み取り、
;   ISCC に /DMyAppVersion=<version> を渡して呼び出す (publish → 同梱確認 → ISCC → 生成物確認まで一括)。
;
; ISCC 単独実行 (バージョン未指定) は開発時の構文確認用。MyAppVersion が
; コマンドラインで渡されなかった場合は "0.0.0-dev" にフォールバックし、
; 見た目にも開発ビルドだと分かるようにする。

#define MyAppName       "TND Finder"
#define MyAppSlug       "TNDFinder"
#ifndef MyAppVersion
  #define MyAppVersion  "0.0.0-dev"
#endif
#define MyAppPublisher  "HIROKI TANODA (TND)"
#define MyAppCopyright  "Copyright (c) 2026 HIROKI TANODA (TND)"
#define MyAppExeName    "TndFinder.exe"
#define MyAppIcoFile    "..\src\TndFinder.App\Assets\app.ico"

[Setup]
; 以後変更しない (2026-11-10)。{{ は Inno Setup で波括弧 1 個を表す (実値は {093AE46C-...})。
AppId={{093AE46C-EF7C-4F7E-ADFC-A71A64690ECB}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppCopyright={#MyAppCopyright}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
OutputDir=..\dist
OutputBaseFilename={#MyAppSlug}-Setup-{#MyAppVersion}
SetupIconFile={#MyAppIcoFile}
UninstallDisplayIcon={app}\{#MyAppExeName}
; アプリが起動中ならインストール / アンインストールの前に閉じるよう求める。
; 値は src\TndFinder.App\Services\SingleInstance.cs の MutexName
; (Local\TndFinder.SingleInstance. + AppIdentity.AppId、波括弧つき) と完全に一致させること。
AppMutex=Local\TndFinder.SingleInstance.{{093AE46C-EF7C-4F7E-ADFC-A71A64690ECB}
CloseApplications=yes
ChangesAssociations=no
Compression=lzma2
SolidCompression=yes
; x64 (および x64 互換の Arm64) Windows のみインストール対象。x64 は非推奨表記のため x64compatible を使う。
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=lowest
WizardStyle=modern

[Languages]
Name: "japanese"; MessagesFile: "compiler:Languages\Japanese.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
; dotnet publish (Release, win-x64, self-contained) の出力一式をそのまま同梱する。
; 同梱漏れは build.ps1 が ISCC の前に確かめる。
Source: "..\dist\publish\*"; DestDir: "{app}"; Flags: recursesubdirs createallsubdirs ignoreversion
; ライセンス (このアプリの物と、同梱しているライブラリの物)。
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion
Source: "..\THIRD-PARTY-NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\licenses\*"; DestDir: "{app}\licenses"; Flags: ignoreversion

[InstallDelete]
; 0.6.0 までの版が入れた、今は使わないファイル (上書きの更新では残るため、名指しで消す)。
Type: files; Name: "{app}\Microsoft.Windows.SDK.NET.dll"
Type: files; Name: "{app}\WinRT.Runtime.dll"
Type: files; Name: "{app}\licenses\CsWinRT-LICENSE.txt"

[Icons]
; アイコンは exe に埋め込んだもの (ApplicationIcon) を使う。
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\{cm:UninstallProgram,{#MyAppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#MyAppName}}"; Flags: nowait postinstall skipifsilent

; アンインストール時に %LOCALAPPDATA%\TND Finder (workspace.db・snapshots.db・settings.json・
; keymap.json・ログ) は消さない。既定の Inno Setup の挙動どおり {app} 配下の [Files] だけを
; 削除するため、[UninstallDelete] セクションは意図的に置かない。
