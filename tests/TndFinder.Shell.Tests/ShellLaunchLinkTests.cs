using System.Runtime.InteropServices;
using Vanara.PInvoke;
using static Vanara.PInvoke.Shell32;

namespace TndFinder.Shell.Tests;

/// <summary>
/// <see cref="ShellLaunch.LinkedFolderOf"/> (W02: フォルダーへのショートカットをアプリの中で開く)。テストの一時フォルダーに、
/// 架空のフォルダー・ファイルと、それを指すリンクを作って確かめる。
/// </summary>
public sealed class ShellLaunchLinkTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "TndFinder-Link-" + Guid.NewGuid().ToString("N")[..8]);

    public ShellLaunchLinkTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void A_link_to_a_folder_gives_the_folder()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_dir, "02_文書")).FullName;
        var link = MakeLink("02_文書 - ショートカット.lnk", folder);

        Assert.Equal(folder, ShellLaunch.LinkedFolderOf(link), ignoreCase: true);
    }

    [Fact]
    public void A_link_whose_folder_is_gone_still_gives_the_folder_without_touching_it()
    {
        // 行き先へは問い合わせない (届かない共有で待たない): 移った先で「見つからない」の帯が出る
        var folder = Directory.CreateDirectory(Path.Combine(_dir, "消えるフォルダー")).FullName;
        var link = MakeLink("消える.lnk", folder);
        Directory.Delete(folder);

        Assert.Equal(folder, ShellLaunch.LinkedFolderOf(link), ignoreCase: true);
    }

    [Fact]
    public void A_link_to_a_file_gives_null()
    {
        var file = Path.Combine(_dir, "見積書.txt");
        File.WriteAllText(file, "x");
        var link = MakeLink("見積書.lnk", file);

        Assert.Null(ShellLaunch.LinkedFolderOf(link));
    }

    [Fact]
    public void Not_a_link_or_a_broken_link_gives_null()
    {
        var notLink = Path.Combine(_dir, "メモ.txt");
        File.WriteAllText(notLink, "x");
        var broken = Path.Combine(_dir, "壊れた.lnk");
        File.WriteAllText(broken, "not a link");

        Assert.Null(ShellLaunch.LinkedFolderOf(notLink));
        Assert.Null(ShellLaunch.LinkedFolderOf(broken));
    }

    private string MakeLink(string name, string target) => CreateLink(_dir, name, target);

    internal static string CreateLink(string dir, string name, string target)
    {
        var path = Path.Combine(dir, name);
        var link = (IShellLinkW)new CShellLinkW();
        try
        {
            link.SetPath(target);
            ((System.Runtime.InteropServices.ComTypes.IPersistFile)link).Save(path, true);
        }
        finally
        {
            Marshal.ReleaseComObject(link);
        }
        return path;
    }
}
