namespace TndFinder.App.Services;

/// <summary>
/// アプリのデータの置き場所。既定は %LOCALAPPDATA%\TND Finder。起動引数 <c>--data-dir</c> と確認用ハーネス (tools/UiShots) は、
/// <see cref="DataDir"/> を最初に読む前に <see cref="UseDataDir"/> で 1 回だけ差し替えられる。
/// <see cref="DbPath"/> / <see cref="SnapshotsDbPath"/> / <see cref="LogDir"/> / <see cref="SettingsDir"/> はどれも <see cref="DataDir"/> から導く。
/// </summary>
public static class AppPaths
{
    private static readonly object Gate = new();
    private static string? _dataDir;
    private static bool _read;

    /// <summary><see cref="UseDataDir"/> で置き場所を差し替えたか。</summary>
    public static bool IsOverridden { get; private set; }

    /// <summary>データのフォルダー (絶対パス)。最初に読んだ時点で決まり、以後は変わらない。</summary>
    public static string DataDir
    {
        get
        {
            lock (Gate)
            {
                _read = true;
                return _dataDir ??= DefaultDataDir;
            }
        }
    }

    /// <summary>既定のデータのフォルダー (%LOCALAPPDATA%\TND Finder)。<see cref="DataDir"/> を読んだことにはしない (差し替えの前でも読める)。</summary>
    public static string DefaultDataDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TND Finder");

    public static string DbPath => Path.Combine(DataDir, "workspace.db");

    public static string SnapshotsDbPath => Path.Combine(DataDir, "snapshots.db");

    public static string LogDir => Path.Combine(DataDir, "logs");

    public static string SettingsDir => DataDir;

    /// <summary>
    /// データの置き場所を <paramref name="path"/> (絶対パスにする) に差し替える。<see cref="DataDir"/> を読む前に 1 回だけ呼べる。
    /// 読んだあと・2 回目は <see cref="InvalidOperationException"/>。パスが空なら <see cref="ArgumentException"/>
    /// (パスとして不正な文字は <see cref="Path.GetFullPath(string)"/> の例外)。フォルダーは作らない (<see cref="EnsureDirectories"/>)。
    /// </summary>
    public static void UseDataDir(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var full = Path.GetFullPath(TndFinder.Core.Paths.PathNormalizer.TrimPath(path));
        lock (Gate)
        {
            if (_read)
            {
                throw new InvalidOperationException("AppPaths.DataDir has already been read.");
            }
            if (IsOverridden)
            {
                throw new InvalidOperationException("AppPaths.UseDataDir can be called only once.");
            }
            _dataDir = full;
            IsOverridden = true;
        }
    }

    /// <summary>データとログのフォルダーを作る (既にあれば何もしない)。</summary>
    public static void EnsureDirectories()
    {
        Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(LogDir);
    }
}
