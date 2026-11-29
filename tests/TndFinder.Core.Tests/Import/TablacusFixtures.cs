namespace TndFinder.Core.Tests.Import;

/// <summary>tests/fixtures/tablacus (出力フォルダーへコピー済み) の場所。</summary>
internal static class TablacusFixtures
{
    /// <summary>Tablacus のルート (config\ を含むフォルダー)。</summary>
    public static string Root => Path.Combine(AppContext.BaseDirectory, "fixtures", "tablacus");

    public static string ConfigFile(string name) => Path.Combine(Root, "config", name);

    public static FileStream Open(string name) => File.OpenRead(ConfigFile(name));
}
