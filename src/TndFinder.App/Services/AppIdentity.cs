namespace TndFinder.App.Services;

/// <summary>
/// アプリの恒久的な識別子。2026-11-09 (Task 21) に 1 回だけ生成した。以後変更しない。
/// 単一起動のミューテックス名・パイプ名 (<see cref="SingleInstance"/>) と、インストーラー (Task 25) の
/// setup.iss の AppId / AppMutex が同じ値を使う。変えると二重インストール・二重起動になる。
/// </summary>
public static class AppIdentity
{
    public const string AppId = "{093AE46C-EF7C-4F7E-ADFC-A71A64690ECB}";
}
