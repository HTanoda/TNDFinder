# 同梱しているライブラリ (Third-party notices)

TND Finder のインストーラーには、次のライブラリが入っています。ライセンスの全文は `licenses` フォルダーに在ります。

| ライブラリ | 版 | ライセンス | 全文 |
| --- | --- | --- | --- |
| [.NET Runtime](https://github.com/dotnet/runtime) | 10.0.2 | MIT | `dotnet-runtime-LICENSE.txt`、`dotnet-runtime-THIRD-PARTY-NOTICES.txt` |
| [.NET Windows Desktop Runtime](https://github.com/dotnet/windowsdesktop) (WPF を含む) | 10.0.2 | MIT | `dotnet-windowsdesktop-LICENSE.txt` |
| [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) | 8.4.2 | MIT | `CommunityToolkit.Mvvm-LICENSE.txt`、`CommunityToolkit.Mvvm-THIRD-PARTY-NOTICES.txt` |
| [Microsoft.Data.Sqlite](https://github.com/dotnet/efcore) | 10.0.14 | MIT | `Microsoft.Data.Sqlite-LICENSE.txt` |
| [SQLitePCLRaw](https://github.com/ericsink/SQLitePCL.raw) | 2.1.13 | Apache-2.0 | `SQLitePCLRaw-LICENSE.txt` |
| [SQLite](https://www.sqlite.org/copyright.html) (`e_sqlite3.dll`) | - | パブリックドメイン | - |
| [Vanara](https://github.com/dahall/Vanara) | 5.0.8 | MIT | `Vanara-LICENSE.txt` |

.NET の Windows 向けの配布物のうち、次のファイルは MIT ではありません ([.NET の説明](https://github.com/dotnet/core/blob/main/license-information-windows.md))。

| ファイル | ライセンス |
| --- | --- |
| `coreclr.dll`、`Microsoft.DiaSymReader.Native.amd64.dll`、`PresentationNative_cor3.dll`、`vcruntime140_cor3.dll`、`wpfgfx_cor3.dll` | [.NET Library License](https://dotnet.microsoft.com/dotnet_library_license.htm) |
| `D3DCompiler_47_cor3.dll` | [Windows SDK のライセンス](https://learn.microsoft.com/legal/windows-sdk/license) |
