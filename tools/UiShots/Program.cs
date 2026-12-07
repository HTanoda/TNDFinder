using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Threading;
using TndFinder.App;
using TndFinder.App.Services;
using TndFinder.Core.Logging;
using TndFinder.Core.Time;
using UiShots.Measure;
using UiShots.Scenes;

namespace UiShots;

/// <summary>
/// 確認用ハーネス: 本物の MainWindow を画面外に出して、場面ごとに PNG を書く (開発機だけで使う。配布物には入らない)。
/// <code>
/// dotnet run --project tools/UiShots -c Release -- --out &lt;フォルダー&gt; [--theme light|dark|both] [--scene &lt;名前&gt;] [--kept-groups n]
/// dotnet run --project tools/UiShots -c Release -- --out &lt;フォルダー&gt; --measure group-switch [--tabs n] [--files n] [--panes 1|2|4] [--repeat n] [--side favorites|tree|hidden]
///     [--groups n] [--shape equal|user] [--order pingpong|cycle|recent] [--kept-groups n] [--tree-depth n --tree-width n] [--diag on|off]
/// </code>
/// <c>--kept-groups</c> (1〜12、既定 3 = 製品の既定): 窓を作る前に入れる <c>tabs.keptGroups</c> (表示を残す親タブの数、feedback-2 H02)。
/// 計測の走り (<see cref="GroupSwitchMeasure"/>) は場面を撮らず、同じ隔離の主張のあとで切り替えの時間を測って表と CSV を書く。
/// 終了コード: 0 = 書けた / 1 = 隔離の主張が落ちた・場面が失敗した (落ちたら何もしない) / 2 = 引数の誤り。
/// 隔離 (<see cref="Isolation"/>): データの置き場所は <see cref="AppPaths.UseDataDir"/> で毎回新しい一時フォルダーへ差し替える。
/// <see cref="App"/> は new しない。窓は全モニターの外に置き、アクティブにしない。確認のダイアログは差し替える。
/// 合成入力 (SendInput、カーソルの移動) とクリップボードは使わない。利用者のデータフォルダーは読み取り (更新時刻の一覧) だけ。
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        if (!Options.TryParse(args, out var options, out var error))
        {
            Console.Error.WriteLine(error);
            Console.Error.WriteLine("使い方: UiShots --out <フォルダー> [--theme light|dark|both] [--scene <名前>] [--high-contrast] [--kept-groups 3]");
            Console.Error.WriteLine("計測:   UiShots --out <フォルダー> --measure group-switch [--tabs 20] [--files 300] [--panes 1|2|4] [--repeat 21] [--side favorites|tree|hidden] [--theme light|dark]");
            Console.Error.WriteLine("        [--groups 2] [--shape equal|user] [--order pingpong|cycle|recent] [--kept-groups 3] [--tree-depth 0] [--tree-width 40] [--diag on|off]");
            Console.Error.WriteLine("場面: " + string.Join(", ", SceneCatalog.All.Select(s => s.Name)));
            return 2;
        }

        // ---- 何かをする前に: 利用者のデータフォルダーの一覧を控える ----
        Console.WriteLine("[隔離]");
        var before = Isolation.Snapshot(out var beforeState);
        if (!Isolation.Check(before is not null, $"(b) 利用者のデータフォルダーを開始時に見に行けた ({beforeState})"))
        {
            return 1;
        }
        var clipboardBefore = Isolation.ClipboardSequence();

        // ---- (a) データの置き場所を毎回新しい一時フォルダーへ ----
        var work = Path.Combine(Path.GetTempPath(), "TndFinder-UiShots-" + Guid.NewGuid().ToString("N")[..12]);
        var dataDir = Path.Combine(work, "data");
        AppPaths.UseDataDir(dataDir);
        if (!Isolation.CheckDataDir(dataDir))
        {
            return 1;
        }

        var exit = 1;
        try
        {
            exit = Run(options, work);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  FAIL 例外 {ex.GetType().Name}: {ex.Message.Split('\n')[0]}");
            exit = 1;
        }

        // ---- 終わりに: (a)(b) をもう一度 ----
        Console.WriteLine("[隔離 (終了時)]");
        Isolation.CheckDataDir(dataDir);
        Isolation.CheckUserDataUnchanged(before!, beforeState);
        var clipboardAfter = Isolation.ClipboardSequence();
        Console.WriteLine($"  info クリップボードの更新番号 {(clipboardBefore == clipboardAfter ? "変わっていない" : "変わった (ハーネスは触っていない。利用者のコピーでも変わる)")}");
        Console.WriteLine($"WARN {Isolation.Warnings} 件");
        if (Isolation.Aborted)
        {
            // 打ち切った: 進んでいるかもしれない削除の差し替えを外していないので、作業フォルダーを消さない (中身を確かめられるように残す)
            Console.WriteLine("  info 走りを打ち切ったので一時フォルダーを残しました (%TEMP% の TndFinder-UiShots-*)");
        }
        else
        {
            Cleanup(work);
        }
        if (Isolation.Failures > 0)
        {
            Console.WriteLine($"隔離の主張が {Isolation.Failures} 件落ちました");
            return 1;
        }
        return exit;
    }

    private static int Run(Options options, string work)
    {
        // 窓を作業領域へ戻す処理を外す (画面外の窓を中央へ動かす)
        MainWindow.KeepOffScreenForHarness = true;
        // 切り取りの印 (N01): 値を読む口の既定を「読めない」にする (場面が差し替えを忘れても、本物のクリップボードの値を読まない。設計書 2026-11-21 の 5 章の 5)
        CutMarkService.IsolateForHarness = true;
        // 窓の中の重ね層 (feedback-3 H10) のフォーカスの確かめに、利用者の本物のマウスの状態を使わない (いつも「離れている」。押したままの場合は場面が差し替える)
        TndFinder.App.Controls.OverlayHost.MouseButtonsPressedOverride = () => false;
        // ハーネスの窓は一度もアクティブにならない。重ね層の「窓がアクティブか」は、ふだん使っている状態 (アクティブ) と答える (非アクティブを見る場面だけが差し替える)
        TndFinder.App.Controls.OverlayHost.WindowActiveOverride = () => true;
        // 一覧のフォーカスの頼み (行・一覧・名前の変更の欄) は、場面が自分の差し込み口を入れていなくても本物の Focus() に落とさない:
        // すべての一覧に共通の受け口で数えるだけにする (場面が入れた差し込み口が先に使われる)。数は終わりに info で出す
        TndFinder.App.Controls.FileListView.HarnessFocusFallback = (_, kind, _) => HarnessFocus.Record(kind);
        TndFinder.App.Controls.FileListView.HarnessRenameFocusFallback = (_, _) => HarnessFocus.Record("rename-box");
        // 一覧の外 (アドレスの編集の欄、「+」の名前の欄、お気に入り・親タブの名前の変更) と一覧のキー・押下・右ボタンの本物のフォーカスも、同じように数えるだけ
        TndFinder.App.Controls.FocusSeam.Fallback = (kind, _) => HarnessFocus.Record(kind);
        // マウスの取り込み (タブのドラッグ、0.2.3 Task 11) も記録するだけ: 本物の CaptureMouse は画面外の窓からでも利用者のマウスを奪う。
        // 窓を作る前に入れ、Session.Open が窓を作る前にこれが入っていることを主張する
        HarnessCapture.Install();
        // 確認と知らせの口を、窓を作る前に差し替える (本物の WindowDialogs は App.OnStartup が入れる。ここでは App を new しないので入らない)
        TndFinder.App.Services.Dialogs.Current = HarnessDialogs.Instance;

        // 本物の起動と同じ順序: static App() (TextBox の AllowDrop を外すクラスハンドラー) → Application → ThemeMode=System (App.xaml) → テーマ。
        // App は new しない (OnStartup が利用者の環境で本物の起動をする)。順序が違うと文字の既定の大きさが 14 になる (本物は 12)
        RuntimeHelpers.RunClassConstructor(typeof(App).TypeHandle);
        // 窓のアイコン (pack://application:,,,/Assets/app.ico) は入口のアセンブリ (UiShots) から読まれる。UiShots.csproj が同じファイルを同梱している
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.ThemeMode = ThemeMode.System;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var unhandled = 0;
        Dispatcher.CurrentDispatcher.UnhandledException += (_, e) =>
        {
            unhandled++;
            Console.WriteLine($"  FAIL 処理されなかった例外 {e.Exception.GetType().Name}: {e.Exception.Message.Split('\n')[0]}");
            e.Handled = true;
        };

        // 起動の順序の確認: 葉の TextBlock の既定の文字の大きさ (入れ物の FontSize ではない)。.NET 10 の Fluent では、
        // コントロールの型に触れる前にテーマを当てると 14、本物と同じ順序なら SystemFonts.MessageFontSize (ふつう 12)
        var textDefault = new System.Windows.Controls.TextBlock().FontSize;
        if (!Isolation.Check(textDefault == SystemFonts.MessageFontSize,
                $"起動の順序が本物と同じ: TextBlock の既定の文字の大きさ {textDefault} (本物 {SystemFonts.MessageFontSize})"))
        {
            return 1;
        }

        var fixture = Fixture.Create(Path.Combine(work, "fixture"));
        AppPaths.EnsureDirectories();
        var log = new AppLog(AppPaths.LogDir, SystemClock.Instance);
        using var theme = new ThemeService(log);
        Directory.CreateDirectory(options.OutDir);
        var shots = 0;

        if (options.MeasureRun is { } measure)
        {
            // 計測の走り (場面は撮らない)。テーマは 1 つだけ
            var themeName = options.Themes[0];
            theme.IsHighContrast = () => options.HighContrast;
            theme.Apply(themeName);
            var measured = GroupSwitchMeasure.Run(measure, work, fixture, log, themeName);
            Dispatcher.CurrentDispatcher.InvokeShutdown();
            return unhandled > 0 ? 1 : measured;
        }

        // 場面では、ツリーの行の列を直すたびに根から作り直した列と同じかを確かめる (製品の Release では走らない検査。ツリーの場面が食い違いの数を主張する)。
        // 計測の走り (上) では製品と同じく走らせない
        TndFinder.App.ViewModels.TreeViewModel.VerifyRows = true;

        foreach (var themeName in options.Themes)
        {
            Console.WriteLine($"[{themeName}]");
            // ハイコントラスト: システムの設定は変えない。ThemeService の判定だけを差し替える (Fluent の辞書は選んだ明暗のまま)
            theme.IsHighContrast = () => options.HighContrast;
            theme.Apply(themeName);
            using var session = Session.Open(fixture, log, themeName, configure: s => s.Tabs.KeptGroups = options.KeptGroups);
            if (session is null)
            {
                return 1;
            }
            Console.WriteLine($"  info 表示を残す親タブの数 (tabs.keptGroups) {options.KeptGroups}");
            foreach (var scene in options.Scenes)
            {
                var failuresBefore = Isolation.Failures;
                scene.Run(new SceneContext(session, fixture, themeName.ToLowerInvariant(), options.OutDir, scene.Name, options.HighContrast, theme));
                if (Isolation.Failures > failuresBefore)
                {
                    return 1;
                }
                shots++;
            }
            if (session.ConfirmCalls > 0)
            {
                Console.WriteLine($"  info 確認の問い合わせが {session.ConfirmCalls} 回あった (「いいえ」。confirm-delete-path の 4 回、delete-recheck の 9 回、file-op-failure の 3 回だけ「はい」: 本物の削除は confirm-delete-path の 1 回だけ、残りはシェルの削除を差し替えて引数だけを控えた)");
            }
        }

        Dispatcher.CurrentDispatcher.InvokeShutdown();
        // 0 でなければ WARN: 差し込み口を入れ忘れた場面が、黙って通らないように (本物のフォーカスは動かしていないが、場面の主張から漏れている)
        if (HarnessFocus.Total == 0)
        {
            Console.WriteLine("  info 差し込み口の無いフォーカスの頼み (共通の受け口): なし");
        }
        else
        {
            Isolation.Warn($"差し込み口の無いフォーカスの頼みが共通の受け口に落ちた (数えただけ。本物のフォーカスは動かしていない): {HarnessFocus.Describe()}");
        }
        // マウスの取り込み: 本物の呼び出しに落ちた・差し込み口が本物に戻されていた・取り込んだまま終わった、のどれかがあれば WARN
        if (TndFinder.App.Services.MouseCaptureSeam.RealCalls > 0 || TndFinder.App.Services.MouseCaptureSeam.IsReal || HarnessCapture.Held != 0)
        {
            Isolation.Warn($"マウスの取り込みが本物に落ちた、または放していない (本物の呼び出し {TndFinder.App.Services.MouseCaptureSeam.RealCalls} 回、" +
                $"差し込み口 {(TndFinder.App.Services.MouseCaptureSeam.IsReal ? "本物" : "記録だけ")}、{HarnessCapture.Describe()})");
        }
        else
        {
            Console.WriteLine($"  info マウスの取り込み (差し込み口): 本物の呼び出し 0 回、{HarnessCapture.Describe()}");
        }
        if (unhandled > 0)
        {
            return 1;
        }
        Console.WriteLine($"場面 {shots} 件を書きました");
        return 0;
    }

    /// <summary>今回の一時フォルダーを消す (できなければ残して知らせる。利用者のフォルダーには触らない)。</summary>
    private static void Cleanup(string work)
    {
        // SQLite の接続の使い回し (プール) がファイルを開いたままにするので、先に放す
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(work, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
            // まだ作っていなかった
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"  info 一時フォルダーを消せませんでした ({ex.GetType().Name})。%TEMP% の TndFinder-UiShots-* に残っています");
        }
    }
}

/// <summary>
/// 場面が差し込み口を入れていない一覧のフォーカスの頼みを数える (<see cref="TndFinder.App.Controls.FileListView.HarnessFocusFallback"/> /
/// <see cref="TndFinder.App.Controls.FileListView.HarnessRenameFocusFallback"/> の受け口)。本物のフォーカスは動かさない。
/// </summary>
internal static class HarnessFocus
{
    private static readonly Dictionary<string, int> Counts = new(StringComparer.Ordinal);

    public static void Record(string kind) => Counts[kind] = Counts.GetValueOrDefault(kind) + 1;

    public static int Total => Counts.Values.Sum();

    public static string Describe() =>
        Counts.Count == 0 ? "なし" : string.Join("、", Counts.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key} {p.Value} 回"));
}

/// <summary>
/// マウスの取り込みの差し込み口 (<see cref="TndFinder.App.Services.MouseCaptureSeam"/>) の「記録するだけ」の口 (0.2.3 Task 11)。
/// 本物のマウスは取り込まない。取り込みは「取り込めた」と答える (製品のドラッグはそのまま進む)。場面は回数の差で主張する。
/// </summary>
internal static class HarnessCapture
{
    /// <summary>取り込みの頼みの回数 (今までの合計)。</summary>
    public static int Captures { get; private set; }

    /// <summary>放しの頼みの回数 (今までの合計)。</summary>
    public static int Releases { get; private set; }

    /// <summary>取り込んだまま放していない数 (取り込み − 放し)。</summary>
    public static int Held => Captures - Releases;

    /// <summary>最後に取り込みを頼んだ要素。</summary>
    public static System.Windows.UIElement? LastTarget { get; private set; }

    /// <summary>次の 1 回の取り込みの頼みに「取り込めなかった」と答える (本物の CaptureMouse が失敗する場合の確認用。答えたら自分で戻る)。</summary>
    public static bool FailNext { get; set; }

    /// <summary>「取り込めなかった」と答えた回数 (取り込みの回数には数えない)。</summary>
    public static int Failed { get; private set; }

    public static void Install()
    {
        TndFinder.App.Services.MouseCaptureSeam.Capture = element =>
        {
            LastTarget = element;
            if (FailNext)
            {
                FailNext = false;
                Failed++;
                return false;
            }
            Captures++;
            return true;
        };
        TndFinder.App.Services.MouseCaptureSeam.Release = _ => Releases++;
    }

    public static string Describe() => $"記録した取り込み {Captures} 回・放し {Releases} 回";
}

internal sealed class Options
{
    public string OutDir { get; private init; } = "";

    public IReadOnlyList<string> Themes { get; private init; } = Array.Empty<string>();

    /// <summary>--high-contrast: ThemeService にハイコントラストの分岐を通させる (画像の名前は <c>…-light-hc.png</c>)。</summary>
    public bool HighContrast { get; private init; }

    public IReadOnlyList<IScene> Scenes { get; private init; } = Array.Empty<IScene>();

    /// <summary>
    /// --kept-groups n: 窓を作る前に入れる <c>tabs.keptGroups</c> (表示を残す親タブの数。既定は製品の既定 3)。場面の窓と計測の窓の両方に入れる
    /// (group-views-* の場面は自分の窓を開き、そこでは場面が決めた数を使う)。
    /// </summary>
    public int KeptGroups { get; private init; } = 3;

    /// <summary>--measure group-switch: 場面の代わりに計測の走りをする (<see cref="GroupSwitchMeasure"/>)。無ければ null。</summary>
    public MeasureOptions? MeasureRun { get; private init; }

    public static bool TryParse(string[] args, out Options options, out string error)
    {
        options = new Options();
        error = "";
        string? outDir = null;
        string? theme = null;
        string? sceneName = null;
        var highContrast = false;
        string? measure = null;
        int tabs = 20, files = 300, panes = 4, repeat = 21, groups = 2, treeDepth = 0, treeWidth = 40;
        var diag = true;
        var keptGroups = new TndFinder.Core.Settings.AppSettings().Tabs.KeptGroups;
        var side = "favorites";
        var shape = "equal";
        var order = "pingpong";
        for (var i = 0; i < args.Length; i++)
        {
            string? Value() => i + 1 < args.Length ? args[++i] : null;
            bool Int(out int value, int min, int max) =>
                int.TryParse(Value(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out value) && value >= min && value <= max;
            switch (args[i])
            {
                case "--measure":
                    measure = Value();
                    break;
                case "--tabs":
                    if (!Int(out tabs, 1, 200))
                    {
                        error = "--tabs は 1〜200 です";
                        return false;
                    }
                    break;
                case "--files":
                    if (!Int(out files, 0, 20_000))
                    {
                        error = "--files は 0〜20000 です";
                        return false;
                    }
                    break;
                case "--panes":
                    if (!Int(out panes, 1, 4) || panes == 3)
                    {
                        error = "--panes は 1 / 2 / 4 のどれかです";
                        return false;
                    }
                    break;
                case "--repeat":
                    if (!Int(out repeat, 2, 500))
                    {
                        error = "--repeat は 2〜500 です";
                        return false;
                    }
                    break;
                case "--side":
                    side = Value()?.ToLowerInvariant() ?? "";
                    if (side is not ("favorites" or "tree" or "hidden" or "per-group"))
                    {
                        error = "--side は favorites / tree / hidden / per-group のどれかです";
                        return false;
                    }
                    break;
                case "--groups":
                    if (!Int(out groups, 2, 12))
                    {
                        error = "--groups は 2〜12 です";
                        return false;
                    }
                    break;
                case "--shape":
                    shape = Value()?.ToLowerInvariant() ?? "";
                    if (shape is not ("equal" or "user"))
                    {
                        error = "--shape は equal / user のどれかです";
                        return false;
                    }
                    break;
                case "--order":
                    order = Value()?.ToLowerInvariant() ?? "";
                    if (order is not ("pingpong" or "cycle" or "recent"))
                    {
                        error = "--order は pingpong / cycle / recent のどれかです";
                        return false;
                    }
                    break;
                case "--kept-groups":
                    if (!Int(out keptGroups, 1, TndFinder.Core.Settings.TabSettings.KeptGroupsLimit))
                    {
                        error = $"--kept-groups は 1〜{TndFinder.Core.Settings.TabSettings.KeptGroupsLimit} です";
                        return false;
                    }
                    break;
                case "--tree-depth":
                    if (!Int(out treeDepth, 0, 20))
                    {
                        error = "--tree-depth は 0〜20 です";
                        return false;
                    }
                    break;
                case "--tree-width":
                    if (!Int(out treeWidth, 1, 500))
                    {
                        error = "--tree-width は 1〜500 です";
                        return false;
                    }
                    break;
                case "--diag":
                    var d = Value()?.ToLowerInvariant();
                    if (d is not ("on" or "off"))
                    {
                        error = "--diag は on / off のどちらかです";
                        return false;
                    }
                    diag = d == "on";
                    break;
                case "--high-contrast":
                    highContrast = true;
                    break;
                case "--out":
                    outDir = Value();
                    break;
                case "--theme":
                    theme = Value()?.ToLowerInvariant() ?? "";
                    break;
                case "--scene":
                    sceneName = Value();
                    break;
                default:
                    error = $"知らない引数です: {args[i]}";
                    return false;
            }
        }
        if (string.IsNullOrWhiteSpace(outDir))
        {
            error = "--out <フォルダー> は必須です";
            return false;
        }
        if (measure is not null && measure != GroupSwitchMeasure.Name)
        {
            error = $"知らない計測です: {measure} (使えるのは {GroupSwitchMeasure.Name})";
            return false;
        }
        if (treeDepth > 0 && side != "tree")
        {
            error = "--tree-depth は --side tree と一緒に使います (深い枝はツリーの追従を測るため)";
            return false;
        }
        // 計測は既定でライトだけ (場面は既定で両方)
        theme ??= measure is null ? "both" : "light";
        if (measure is not null && theme == "both")
        {
            error = "--measure はテーマを 1 つだけ選びます (--theme light|dark)";
            return false;
        }
        string[]? themes = theme switch
        {
            "light" => new[] { "Light" },
            "dark" => new[] { "Dark" },
            "both" => new[] { "Light", "Dark" },
            _ => null,
        };
        if (themes is null)
        {
            error = "--theme は light / dark / both のどれかです";
            return false;
        }
        // 名前を指したときは、全場面の走りに入らない計測の場面 (SceneCatalog.OnDemand) からも探す
        var scenes = sceneName is null
            ? SceneCatalog.All.ToList()
            : SceneCatalog.All.Concat(SceneCatalog.OnDemand).Where(s => string.Equals(s.Name, sceneName, StringComparison.OrdinalIgnoreCase)).ToList();
        if (scenes.Count == 0)
        {
            error = $"知らない場面です: {sceneName}";
            return false;
        }
        var full = Path.GetFullPath(outDir);
        options = new Options
        {
            OutDir = full, Themes = themes, Scenes = scenes, HighContrast = highContrast, KeptGroups = keptGroups,
            MeasureRun = measure is null ? null : new MeasureOptions
            {
                OutDir = full, Tabs = tabs, Files = files, Panes = panes, Repeat = repeat, Side = side, Groups = groups, Shape = shape, Order = order,
                KeptGroups = keptGroups, TreeDepth = treeDepth, TreeWidth = treeWidth, Diagnostics = diag,
            },
        };
        return true;
    }
}
