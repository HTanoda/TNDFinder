using TndFinder.Core.Layout;
using TndFinder.Core.Model;

namespace UiShots;

/// <summary>
/// 確認用のフォルダー (一時フォルダーの下に毎回作る)。名前はすべて架空。フォルダー 8 個、ファイル 12 個
/// (<c>~$見積書.xlsx</c> と、隠し属性のファイル 1 つを含む)。更新時刻は固定にして、画像が毎回同じになるようにする。
/// </summary>
internal sealed class Fixture
{
    public const int FolderCount = 8;
    public const int FileCount = 12;

    private Fixture(string root) => Root = root;

    public string Root { get; }

    public string Documents => Path.Combine(Root, "02_文書");

    public string Estimate => Path.Combine(Root, "20261106_【ABC】見積");

    public string Photos => Path.Combine(Root, "04_写真");

    private static readonly string[] RootFolders =
        { "01_総務", "02_文書", "03_会議資料", "04_写真", "20261106_【ABC】見積", "アーカイブ" };

    private static readonly string[] DocumentFolders = { "共有_サンプル課", "作業中" };

    private static readonly (string Name, int Bytes)[] RootFiles =
    {
        ("見積書.xlsx", 18_432),
        ("~$見積書.xlsx", 165),
        ("手順書.pdf", 245_760),
        ("メモ.txt", 1_024),
        ("予定表.csv", 3_310),
        ("readme.md", 512),
        ("隠し設定.ini", 96),
    };

    private const string HiddenFile = "隠し設定.ini";

    private static readonly (string Name, int Bytes)[] DocumentFiles =
    {
        ("議事録_20261105.docx", 22_016),
        ("報告書_第2版.docx", 64_512),
        ("発注一覧.xlsx", 12_800),
        ("打合せ.pptx", 1_048_576),
        ("図面A.png", 88_064),
    };

    public static Fixture Create(string root)
    {
        Directory.CreateDirectory(root);
        var f = new Fixture(root);
        var stamp = new DateTime(2026, 11, 1, 9, 0, 0, DateTimeKind.Local);
        var n = 0;
        DateTime Next() => stamp.AddHours(7 * n++);

        foreach (var (name, bytes) in RootFiles)
        {
            Write(Path.Combine(root, name), bytes, Next());
        }
        foreach (var (name, bytes) in DocumentFiles)
        {
            Write(Path.Combine(f.Documents, name), bytes, Next(), createDir: true);
        }
        File.SetAttributes(Path.Combine(root, HiddenFile), FileAttributes.Hidden);

        foreach (var name in DocumentFolders)
        {
            var d = Directory.CreateDirectory(Path.Combine(f.Documents, name));
            d.LastWriteTime = Next();
        }
        foreach (var name in RootFolders)
        {
            var d = Directory.CreateDirectory(Path.Combine(root, name));
            d.LastWriteTime = Next();
        }

        var folders = Directory.GetDirectories(root, "*", SearchOption.AllDirectories).Length;
        var files = Directory.GetFiles(root, "*", SearchOption.AllDirectories).Length;
        if (folders != FolderCount || files != FileCount)
        {
            throw new InvalidOperationException($"fixture: folders {folders} (expected {FolderCount}), files {files} (expected {FileCount})");
        }
        return f;
    }

    private static void Write(string path, int bytes, DateTime time, bool createDir = false)
    {
        if (createDir)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        }
        File.WriteAllBytes(path, new byte[bytes]);
        File.SetLastWriteTime(path, time);
    }

    /// <summary>グループ 1 つ (2×2)。各ペインに確認用のフォルダーを 1 つずつ (1 つ目のペインはタブ 2 つ)。お気に入りも架空のフォルダー。</summary>
    public Workspace Workspace(DateTimeOffset now)
    {
        TabModel Tab(string path) => new()
        {
            Id = Guid.NewGuid(),
            IntendedPath = path,
            History = new List<string> { path },
            HistoryIndex = 0,
            LastActivated = now,
        };
        PaneModel Pane(params string[] paths) => new()
        {
            Id = Guid.NewGuid(),
            Tabs = paths.Select(Tab).ToList(),
        };
        return new Workspace
        {
            Groups = new List<GroupModel>
            {
                new()
                {
                    Id = Guid.NewGuid(),
                    Name = "親タブ 1",
                    Layout = PaneLayout.Default(SplitKind.Grid2x2),
                    Panes = new List<PaneModel>
                    {
                        Pane(Root, Documents),
                        Pane(Documents),
                        Pane(Estimate),
                        Pane(Photos),
                    },
                },
                new()
                {
                    Id = Guid.NewGuid(),
                    Name = "親タブ 2",
                    Layout = PaneLayout.Default(SplitKind.Single),
                    Panes = new List<PaneModel> { Pane(Root) },
                },
            },
            Favorites = new List<Favorite>
            {
                new() { Name = "02_文書", Path = Documents },
                new() { Name = "見積", Path = Estimate },
            },
        };
    }
}
