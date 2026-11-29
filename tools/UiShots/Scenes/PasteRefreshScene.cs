using TndFinder.App.ViewModels;
using TndFinder.Shell;

namespace UiShots.Scenes;

/// <summary>
/// paste-refresh (Task 5 F6): 貼り付けのあと、そのフォルダーに生きた見張りが無いときだけ、読み直しを間を広げながら足す (5 秒・15 秒・60 秒)。
/// クリップボードには触れない: 貼り付けのシェルの verb は差し替え (<see cref="FileListViewModel.FolderVerbOverride"/>。何も貼り付けない)。
/// 見張りの有無は差し替え (<see cref="FileListViewModel.IsWatchingOverride"/>)、追加の読み直しの予約も差し替え (<see cref="FileListViewModel.DelayOverride"/>:
/// 本物の時間を待たず、控えた予約を場面が順に実行する)。主張: 見張りが無い → 5 / 10 / 45 秒の予約が 1 つずつ続き、そのたびに読み直す。
/// 見張りがある → 予約しない。途中で別のフォルダーへ移った → 読み直さず、次を予約しない。
/// </summary>
internal sealed class PasteRefreshScene : IScene
{
    public string Name => "paste-refresh";

    public void Run(SceneContext context)
    {
        var main = context.Main;
        var pane = main.ActiveGroup!.Panes[0];
        var tab = pane.ActiveTab!;
        var list = tab.List!;
        var home = tab.Model.IntendedPath!;
        if (!Isolation.Check(list.CanModify && main.Services is not null, "貼り付けの読み直し: 一覧は変更できる"))
        {
            return;
        }
        // 本物の見張りの答え: 確認用のフォルダー (ローカル) は見張られている、見張りを頼んでいないフォルダーは見張られていない
        var watcher = main.Services!.Watcher;
        Isolation.Check(watcher.IsWatching(list.FolderParsingName!) && !watcher.IsWatching(Path.Combine(context.Fixture.Root, "アーカイブ")),
            "貼り付けの読み直し: 本物の見張りは、表示中の確認用のフォルダーを見張っている / 表示していないフォルダーは見張っていない");
        var verbs = new List<(string Folder, string Verb)>();
        var scheduled = new List<(TimeSpan Delay, Action Then)>();
        var watched = false;
        list.FolderVerbOverride = (folder, verb, _) =>
        {
            verbs.Add((folder, verb));
            return Task.FromResult(new ShellPasteResult(true, Array.Empty<string>()));
        };
        list.DelayOverride = (delay, then) => scheduled.Add((delay, then));
        list.IsWatchingOverride = _ => watched;
        try
        {
            bool Paste(string label)
            {
                verbs.Clear();
                scheduled.Clear();
                var task = list.PasteAsync(link: false);
                if (!Ui.WaitUntil(() => task.IsCompleted, 10_000))
                {
                    Isolation.Check(false, $"貼り付けの読み直し ({label}): 10 秒で終わらなかった");
                    return false;
                }
                return Isolation.Check(verbs.Count == 1 && verbs[0].Verb == "paste", $"貼り付けの読み直し ({label}): 貼り付けの verb が 1 回 ({verbs.Count} 回)");
            }

            // (1) 見張りが無い: 5 秒 → 10 秒 → 45 秒、そのたびに読み直す
            watched = false;
            if (Paste("見張りなし"))
            {
                var delays = new List<TimeSpan>();
                var rereads = new List<int>();
                for (var step = 0; step < 5 && scheduled.Count > 0; step++)
                {
                    var (delay, then) = scheduled[0];
                    scheduled.RemoveAt(0);
                    delays.Add(delay);
                    var before = list.RefreshRequests;
                    then();
                    rereads.Add(list.RefreshRequests - before);
                }
                Isolation.Check(delays.SequenceEqual(new[] { TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(45) }) && scheduled.Count == 0,
                    $"貼り付けの読み直し (見張りなし): 追加の予約 {string.Join(" → ", delays.Select(d => d.TotalSeconds + " 秒"))} (期待 5 → 10 → 45 秒、そのあと無し)");
                Isolation.Check(rereads.Count == 3 && rereads.All(r => r == 1), $"貼り付けの読み直し (見張りなし): 予約のたびに 1 回読み直す ({string.Join(" / ", rereads)})");
            }

            // (2) 見張りがある: 予約しない
            watched = true;
            if (Paste("見張りあり"))
            {
                Isolation.Check(scheduled.Count == 0, $"貼り付けの読み直し (見張りあり): 追加の予約なし ({scheduled.Count} 件)");
            }

            // (3) 見張りが無いが、最初の予約の前に別のフォルダーへ移った: 読み直さず、次を予約しない
            watched = false;
            if (Paste("途中で移った") && Isolation.Check(scheduled.Count == 1, $"貼り付けの読み直し (途中で移った): 最初の予約がある ({scheduled.Count} 件)"))
            {
                main.Service.Navigate(tab.Model, context.Fixture.Documents);
                Ui.WaitUntil(() => list.IsActive && list.Status is TndFinder.Core.Listing.ListingStatus.Live
                                   && FileListViewModel.KeyOf(list.Path) == FileListViewModel.KeyOf(context.Fixture.Documents), 10_000);
                var (_, then) = scheduled[0];
                scheduled.Clear();
                var before = list.RefreshRequests;
                then();
                Isolation.Check(list.RefreshRequests == before && scheduled.Count == 0,
                    $"貼り付けの読み直し (途中で移った): 読み直さない ({list.RefreshRequests - before} 回)、次の予約なし ({scheduled.Count} 件)");
            }

            // (4) 修正 T5: 最初の予約の前に別のフォルダーへ行って、同じフォルダーへ戻った: 続けない (戻ってきたときの一覧は読み直されている)
            void Go(string path)
            {
                main.Service.Navigate(tab.Model, path);
                Ui.WaitUntil(() => list.IsActive && list.Status is TndFinder.Core.Listing.ListingStatus.Live
                                   && FileListViewModel.KeyOf(list.Path) == FileListViewModel.KeyOf(path), 10_000);
                Ui.WaitFor(300);
            }
            Go(home);
            watched = false;
            if (Paste("行って戻った") && Isolation.Check(scheduled.Count == 1, $"貼り付けの読み直し (行って戻った): 最初の予約がある ({scheduled.Count} 件)"))
            {
                var (_, then) = scheduled[0];
                scheduled.Clear();
                Go(context.Fixture.Documents);
                Go(home);
                var before = list.RefreshRequests;
                then();
                Isolation.Check(list.RefreshRequests == before && scheduled.Count == 0,
                    $"貼り付けの読み直し (行って戻った): 読み直さない ({list.RefreshRequests - before} 回)、次の予約なし ({scheduled.Count} 件)");
            }

            // (5) 修正 T12: 貼り付けの verb が戻る前に、同じタブで別のフォルダーへ行って戻った: 続けない (世代は最初の待ちの前に控える)
            list.FolderVerbOverride = (folder, verb, _) =>
            {
                verbs.Add((folder, verb));
                Go(context.Fixture.Documents);
                Go(home);
                return Task.FromResult(new ShellPasteResult(true, Array.Empty<string>()));
            };
            if (Paste("verb の間に行って戻った"))
            {
                Isolation.Check(scheduled.Count == 0, $"貼り付けの読み直し (verb の間に行って戻った): 追加の予約なし ({scheduled.Count} 件)");
            }

            // (6) 最終レビュー B の FB6: 貼り付けの verb がシェルの前で失敗した (InvokeCommand が失敗を返した・投げた) → 画面に 1 行。取りやめ・成功は出さない
            Go(home);
            var stub = HarnessDialogs.Instance;
            void PasteNotice(string label, Func<Task<ShellPasteResult>> result, bool expectNotice)
            {
                list.FolderVerbOverride = (folder, verb, _) =>
                {
                    verbs.Add((folder, verb));
                    return result();
                };
                var before = stub.Notices.Count;
                if (Paste(label))
                {
                    var notices = stub.Notices.Skip(before).ToArray();
                    Isolation.Check(expectNotice ? notices.Length == 1 && notices[0] == FileListViewModel.PasteFailedNotice : notices.Length == 0,
                        $"貼り付けの失敗の知らせ ({label}): {(notices.Length == 0 ? "なし" : "「" + string.Join("」「", notices) + "」")} (期待 {(expectNotice ? "1 行" : "なし")})");
                }
            }
            PasteNotice("失敗を返した", () => Task.FromResult(new ShellPasteResult(false, Array.Empty<string>())), expectNotice: true);
            PasteNotice("投げた", () => Task.FromException<ShellPasteResult>(new InvalidOperationException("貼り付けの途中の例外 (確認用)")), expectNotice: true);
            PasteNotice("取りやめた", () => Task.FromResult(new ShellPasteResult(false, Array.Empty<string>()) { Cancelled = true }), expectNotice: false);
            PasteNotice("成功した", () => Task.FromResult(new ShellPasteResult(true, Array.Empty<string>())), expectNotice: false);
        }
        finally
        {
            list.FolderVerbOverride = null;
            list.DelayOverride = null;
            list.IsWatchingOverride = null;
            if (!string.Equals(tab.Model.IntendedPath, home, StringComparison.Ordinal))
            {
                main.Service.Navigate(tab.Model, home);
            }
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
            Ui.WaitFor(300);
        }
    }
}
