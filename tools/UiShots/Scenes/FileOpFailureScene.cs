using System.Runtime.InteropServices;
using TndFinder.App.ViewModels;
using TndFinder.Core.Model;
using TndFinder.Shell;

namespace UiShots.Scenes;

/// <summary>
/// file-op-failure (Task 5 F5): コピー / 切り取りの失敗と、削除・名前の変更がシェルの操作を始める前に失敗したとき (項目を開けない) に、画面で知らせる。
/// クリップボードには触れない: Ctrl+C / Ctrl+X のシェルの verb は差し替え (<see cref="FileListViewModel.ItemsVerbOverride"/>) で、失敗 (false / COM の例外) と成功を答えるだけ。
/// 削除・改名も差し替え (<see cref="ShellFileOps.DeleteOverrideForHarness"/> / <see cref="ShellFileOps.RenameOverrideForHarness"/>) で、「項目を開けない」(COM の例外) を投げるだけ。
/// 主張: 返った結果と、知らせの文 (<see cref="HarnessDialogs.Notices"/>)。シェルの中の失敗 (シェルが自分で説明する) では知らせない。
/// </summary>
internal sealed class FileOpFailureScene : IScene
{
    public string Name => "file-op-failure";

    /// <summary>ERROR_BAD_NETPATH (ネットワークのパスが見つからない) の HRESULT。項目を開けないときの代表。</summary>
    private const int BadNetPath = unchecked((int)0x80070035);

    public void Run(SceneContext context)
    {
        var main = context.Main;
        var services = main.Services;
        if (!Isolation.Check(services is not null && services.FileOps is null, "失敗の知らせ: 窓につないだ FileOps は無い (ハーネスの差し替えだけを使う)"))
        {
            return;
        }
        var list = ConfirmChecks.ListWith(context, "見積書.xlsx");
        var work = Path.GetDirectoryName(context.Fixture.Root)!;
        var dir = Path.Combine(work, "op-failure-" + context.Theme + (context.HighContrast ? "-hc" : ""));
        Directory.CreateDirectory(dir);
        var target = Path.Combine(dir, "見積書_控え.txt");
        File.WriteAllBytes(target, new byte[16]);
        if (!Isolation.Check(ConfirmChecks.IsInHarnessWorkFolder(context, target, out var where) && list.CanModify,
                $"失敗の知らせ: 対象はハーネスの今回の作業フォルダーの中 ({where})、一覧は変更できる"))
        {
            return;
        }

        using var worker = new ShellStaWorker();
        var ops = new ShellFileOps(IntPtr.Zero, context.Log, worker);
        services!.UseFileOpsForHarness(ops);
        var stub = HarnessDialogs.Instance;
        var previousSelection = list.SelectedItems;
        var aborted = false;
        try
        {
            string[] NoticesOf(Action act)
            {
                var before = stub.Notices.Count;
                act();
                return stub.Notices.Skip(before).ToArray();
            }

            bool Wait(Task task, string label)
            {
                if (Ui.WaitUntil(() => task.IsCompleted, 10_000))
                {
                    return true;
                }
                Isolation.Abort($"失敗の知らせ ({label}): 10 秒で終わらなかった (状態 {task.Status})");
                aborted = true;
                return false;
            }

            void Expect(string label, string[] notices, string? expected) =>
                Isolation.Check(expected is null ? notices.Length == 0 : notices.Length == 1 && notices[0] == expected,
                    $"失敗の知らせ ({label}): {(notices.Length == 0 ? "知らせなし" : "「" + string.Join("」「", notices) + "」")} (期待 {(expected is null ? "なし" : "「" + expected + "」")})");

            // ---- コピー / 切り取り ----
            list.SetSelection(new[] { list.Items.First(i => i.Name == "見積書.xlsx") });
            // クリップボードの更新番号は差し替え (いつも同じ番号 = 前のまま。利用者のコピーで場面の結果が変わらないように。修正 T6)
            list.ClipboardSequenceOverride = () => 7u;
            foreach (var (label, cut, verb, expected) in new (string, bool, Func<string[], string, Task<bool>>, string?)[]
                     {
                         ("コピーが false", false, (_, _) => Task.FromResult(false), "コピーできませんでした。クリップボードの中身は前のままです"),
                         ("切り取りが COM の例外", true, (_, _) => Task.FromException<bool>(new COMException("項目を開けない (確認用)", BadNetPath)),
                             "切り取りできませんでした。クリップボードの中身は前のままです"),
                         ("コピーが成功", false, (_, _) => Task.FromResult(true), null),
                     })
            {
                string? verbSeen = null;
                list.ItemsVerbOverride = (names, v) =>
                {
                    verbSeen = v;
                    return verb(names, v);
                };
                Task<bool>? task = null;
                var notices = NoticesOf(() =>
                {
                    task = list.CopyToClipboardAsync(cut);
                    Wait(task, label);
                });
                if (aborted)
                {
                    return;
                }
                var ok = task!.IsCompletedSuccessfully && task.Result;
                Isolation.Check(verbSeen == (cut ? "cut" : "copy") && ok == (expected is null),
                    $"失敗の知らせ ({label}): verb「{verbSeen}」、戻り値 {ok}");
                Expect(label, notices, expected);
            }
            list.ItemsVerbOverride = null;

            // ---- 削除: シェルの前で失敗 / シェルに渡った (シェルの中の失敗はシェルが説明する) ----
            var item = ItemOf(target);
            foreach (var (label, thrower, expected) in new (string, Func<Exception>?, string?)[]
                     {
                         ("削除がシェルの前で失敗", () => new COMException("項目を開けない (確認用)", BadNetPath),
                             "削除できませんでした (項目を開けませんでした)。何も削除していません。詳細はログ (logs/app-YYYYMMDD.log) を確認してください"),
                         // 修正 T6: 想定外の型の例外 (ShellFileOps の「想定内」に入らない) でも 1 回知らせる
                         ("削除が想定外の例外", () => new InvalidCastException("想定外 (確認用)"),
                             "削除できませんでした。詳細はログ (logs/app-YYYYMMDD.log) を確認してください"),
                         ("削除がシェルに渡った", null, null),
                     })
            {
                var calls = 0;
                ops.DeleteOverrideForHarness = (_, _) =>
                {
                    calls++;
                    if (thrower is not null)
                    {
                        throw thrower();
                    }
                };
                stub.AnswerYesOnce = true;
                var notices = NoticesOf(() => Wait(list.DeleteItemsAsync(new[] { item }, permanent: true), label));
                if (aborted)
                {
                    return;
                }
                Isolation.Check(calls == 1, $"失敗の知らせ ({label}): シェルの削除の差し替えが 1 回呼ばれた ({calls} 回)");
                Expect(label, notices, expected);
            }

            // ---- 名前の変更: シェルの前で失敗 / シェルに渡った (変更後のパスが返る) ----
            foreach (var (label, thrower, expected) in new (string, Func<Exception>?, string?)[]
                     {
                         ("名前の変更がシェルの前で失敗", () => new COMException("項目を開けない (確認用)", BadNetPath),
                             "名前を変更できませんでした (項目を開けませんでした)。名前は変わっていません。詳細はログ (logs/app-YYYYMMDD.log) を確認してください"),
                         ("名前の変更が想定外の例外", () => new InvalidCastException("想定外 (確認用)"),
                             "名前を変更できませんでした。詳細はログ (logs/app-YYYYMMDD.log) を確認してください"),
                         ("名前の変更がシェルに渡った", null, null),
                     })
            {
                var calls = 0;
                ops.RenameOverrideForHarness = (path, newName) =>
                {
                    calls++;
                    return thrower is not null ? throw thrower() : Path.Combine(Path.GetDirectoryName(path)!, newName);
                };
                var editing = ItemOf(target);
                editing.EditName = "見積書_控え_改.txt";
                editing.IsEditing = true;
                var notices = NoticesOf(() => Wait(list.CommitRenameAsync(editing), label));
                if (aborted)
                {
                    return;
                }
                Isolation.Check(calls == 1, $"失敗の知らせ ({label}): シェルの名前の変更の差し替えが 1 回呼ばれた ({calls} 回)");
                Expect(label, notices, expected);
            }
        }
        finally
        {
            if (!aborted)
            {
                ops.DeleteOverrideForHarness = null;
                ops.RenameOverrideForHarness = null;
                list.ItemsVerbOverride = null;
                services.UseFileOpsForHarness(null);
            }
            stub.AnswerYesOnce = false;
            list.ClipboardSequenceOverride = null;
            list.SetSelection(previousSelection);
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
