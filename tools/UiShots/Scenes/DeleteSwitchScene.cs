using TndFinder.App.Services;
using TndFinder.App.ViewModels;
using TndFinder.Core.Model;
using TndFinder.Shell;

namespace UiShots.Scenes;

/// <summary>
/// delete-switch (Task 5 F2): Delete を押してから、ごみ箱の見分けを待つ間 (差し替えで 800 ms) にタブやフォルダーを切り替えると、確認を出さずに取りやめる
/// (元のフォルダーの項目の確認を、切り替えた先の画面の上に出さない)。切り替えなければ確認が出て、確認に対象の入っているフォルダーが載る。
/// 確認はハーネスの口 (いつも「いいえ」)、シェルの削除は差し替え (<see cref="ShellFileOps.DeleteOverrideForHarness"/>)。対象はハーネスの今回の作業フォルダーのファイル。
/// </summary>
internal sealed class DeleteSwitchScene : IScene
{
    public string Name => "delete-switch";

    public void Run(SceneContext context)
    {
        var main = context.Main;
        var services = main.Services;
        if (!Isolation.Check(services is not null && services.FileOps is null, "切り替え: 窓につないだ FileOps は無い (ハーネスの差し替えだけを使う)"))
        {
            return;
        }
        var pane = main.ActiveGroup!.Panes[0];
        var tab = pane.ActiveTab!;
        var list = tab.List!;
        var home = tab.Model.IntendedPath!;
        var work = Path.GetDirectoryName(context.Fixture.Root)!;
        var dir = Path.Combine(work, "delete-switch-" + context.Theme + (context.HighContrast ? "-hc" : ""));
        Directory.CreateDirectory(dir);
        var target = Path.Combine(dir, "見積書_控え.txt");
        File.WriteAllBytes(target, new byte[16]);
        if (!Isolation.Check(ConfirmChecks.IsInHarnessWorkFolder(context, target, out var where) && list.CanModify && pane.Tabs.Count >= 2,
                $"切り替え: 対象はハーネスの今回の作業フォルダーの中 ({where})、一覧は変更できる、ペインにタブが 2 つ以上"))
        {
            return;
        }

        using var worker = new ShellStaWorker();
        var ops = new ShellFileOps(IntPtr.Zero, context.Log, worker);
        IReadOnlyList<string>? passed = null;
        ops.DeleteOverrideForHarness = (paths, _) => passed = paths.ToArray();
        list.RecycleProbeOverride = _ =>
        {
            Thread.Sleep(800);
            return true;
        };
        services!.UseFileOpsForHarness(ops);
        var aborted = false;
        try
        {
            bool Case(string label, Action? duringProbe, bool expectConfirm)
            {
                var stub = HarnessDialogs.Instance;
                var callsBefore = stub.ConfirmCalls;
                passed = null;
                var task = list.DeleteItemsAsync(new[] { ItemOf(target) }, permanent: false);
                if (duringProbe is not null)
                {
                    Ui.WaitFor(250);
                    duringProbe();
                }
                if (!Ui.WaitUntil(() => task.IsCompleted, 10_000))
                {
                    Isolation.Abort($"切り替え ({label}): 10 秒で終わらなかった (状態 {task.Status})");
                    aborted = true;
                    return false;
                }
                var calls = stub.ConfirmCalls - callsBefore;
                Isolation.Check(expectConfirm ? calls == 1 : calls == 0,
                    $"切り替え ({label}): 確認は {(expectConfirm ? "出る" : "出ない")} ({calls} 回)");
                Isolation.Check(passed is null, $"切り替え ({label}): シェルの削除は出ていない");
                if (expectConfirm)
                {
                    var folder = stub.LastRequest?.Folder;
                    Isolation.Check(folder == dir, $"切り替え ({label}): 確認に対象の入っているフォルダーが載る (「{folder}」)");
                }
                else
                {
                    // 修正 T8: 取りやめたことをステータスバーに 1 行出す (Delete を押したのに何も起きない、にしない)
                    var transient = main.StatusBar.TransientText;
                    Isolation.Check(transient == "表示が切り替わったため、削除の確認を取りやめました",
                        $"切り替え ({label}): ステータスバーの知らせ「{transient}」");
                    main.StatusBar.ShowTransient("", 0);
                }
                return true;
            }

            void Back()
            {
                main.Service.ActivateTab(tab.Model);
                if (!string.Equals(tab.Model.IntendedPath, home, StringComparison.Ordinal))
                {
                    main.Service.Navigate(tab.Model, home);
                }
                Ui.WaitUntil(() => Session.VisibleTabsSettled(main) && list.IsActive && list.CanModify, 10_000);
                Ui.WaitFor(200);
            }

            var ok = Case("切り替えない", null, expectConfirm: true);
            ok = ok && Case("別のタブへ", () => main.Service.ActivateTab(pane.Tabs[1].Model), expectConfirm: false);
            Back();
            ok = ok && Case("別のフォルダーへ", () => main.Service.Navigate(tab.Model, context.Fixture.Documents), expectConfirm: false);
            Back();
            ok = ok && Case("別のペインへ", () => main.Service.ActivatePane(main.ActiveGroup!.Panes[1].Model), expectConfirm: false);
            main.Service.ActivatePane(pane.Model);
            Back();
            _ = ok;
        }
        finally
        {
            if (!aborted)
            {
                ops.DeleteOverrideForHarness = null;
                list.RecycleProbeOverride = null;
                services.UseFileOpsForHarness(null);
            }
        }
    }

    private static FileItemViewModel ItemOf(string path)
    {
        var info = new FileInfo(path);
        return new FileItemViewModel(
            new ListingEntry
            {
                Name = Path.GetFileName(path), Size = info.Length, Modified = DateTimeOffset.FromFileTime(info.LastWriteTime.ToFileTime()),
                Attributes = 0x20, TypeText = "テキスト ドキュメント",
            },
            path,
            defaultIcon: null);
    }
}
