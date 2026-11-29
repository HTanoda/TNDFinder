using System.Runtime.CompilerServices;
using System.Windows;

[assembly: ThemeInfo(
    ResourceDictionaryLocation.None,
    ResourceDictionaryLocation.SourceAssembly
)]

// 確認用ハーネス (tools/UiShots) が MainWindow.KeepOffScreenForHarness などの内部の口を使う
[assembly: InternalsVisibleTo("UiShots")]
