using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TndFinder.App.Controls;
using TndFinder.App.Help;
using TndFinder.App.Services;
using TndFinder.App.ViewModels;
using TndFinder.App.Views;
using TndFinder.Core.Help;
using TndFinder.Core.Settings;
using TndFinder.Core.Theme;
using static UiShots.Scenes.PaneChecks;
using static UiShots.Scenes.Probe;

namespace UiShots.Scenes;

/// <summary>
/// help-window (ヘルプ メニュー 0.3.4 Task 2、設計書 2026-11-22 の 5.3・5.4・7 章): 「使い方」の窓の中身。窓は出さず、根の Grid を描く
/// (<see cref="BackgroundChecks.RenderDetached"/>。設定画面と同じやり方)。
/// (1) 目次の題が 11 個、6 章の順 (0.4.0 で「タブ」の次に「検索の窓」。設計書 2026-11-23 の 6 章)。(2) どの項目にも部品が在り、文に <c>{key:</c> と <c>http</c> が無い。(3) 「元に戻す」の導入のキーが、
/// キーマップの割り当てに従う (既定 / Ctrl+Shift+Z だけ / 空)。「検索の窓」の文のキーも従う (既定 / tab.new に Ctrl+T)。
/// (4) 860 × 620 の窓の中身: 右の題 = 選んだ項目の題、目次は 11 行 (絵は 1 つ目と「元に戻す」)。
/// (5) 560 × 400 の窓の中身: 右の面の中のどの絵も面の幅を超えない、横のスクロール バーが出ない。(6) 根の地 = Tnd.Base、右の面 = Tnd.Surface。
/// (10) スポットライト (0.5.0): 「親タブと分割」の小見出し「スポットライト」の段に絵が 1 つ、キーがキーマップに従う。解説に「虫めがね」が無い。
/// (11) 0.6.0: 「一覧」の兄弟フォルダーのメニューの文と絵 1 つ、「ファイルの操作」の日付付きの新しいフォルダーのキーがキーマップに従う。
/// </summary>
internal sealed class HelpWindowScene : IScene
{
    private static readonly string[] Titles =
    {
        "画面の見かた", "親タブと分割", "タブ", "検索の窓", "左ペイン", "一覧", "ファイルの操作", "元に戻す", "ネットワーク ドライブ", "取り込みと復元", "困ったとき",
    };

    private const string UndoTitle = "元に戻す";

    private const string PaletteTitle = "検索の窓";

    /// <summary>窓の 860 × 620 / 最小の 560 × 400 から、OS の枠とタイトルバーの分 (設定画面の目安と同じ 16 × 39) を引いた中身の大きさ。</summary>
    private const double Width = 844, Height = 581, MinWidth = 544, MinHeight = 361;

    public string Name => "help-window";

    public void Run(SceneContext context)
    {
        CheckContent();
        CheckImages();
        CheckKeys();
        CheckDatedAndSiblings();

        var vm = new HelpViewModel(Keymap.Default);
        var w = new HelpWindow(vm);
        try
        {
            Isolation.Check(new System.Windows.Interop.WindowInteropHelper(w).Handle == IntPtr.Zero && !w.IsVisible,
                "「使い方」の窓は HWND を持たず、表示していない (中身だけを画像にする)");
            CheckWindow(context, w, vm);
        }
        finally
        {
            w.Close();
        }
    }

    private static IEnumerable<string> Texts(HelpTopic topic) => topic.Blocks.SelectMany(b => b switch
    {
        HelpText t => new[] { t.Text },
        HelpHeading h => new[] { h.Text },
        HelpBullets l => l.Lines,
        HelpImage i => new[] { i.Description },
        _ => Array.Empty<string>(),
    });

    /// <summary>(1) と (2)。</summary>
    private static void CheckContent()
    {
        var topics = HelpContent.Build(Keymap.Default);
        var titles = topics.Select(t => t.Title).ToList();
        Isolation.Check(titles.SequenceEqual(Titles), $"(1) 目次の題は {Titles.Length} 個で、6 章の順 (題が {titles.Count} 個: {string.Join(" / ", titles)})");
        var empty = topics.Where(t => t.Blocks.Count == 0).Select(t => t.Title).ToList();
        Isolation.Check(topics.Count > 0 && empty.Count == 0, $"(2) どの項目にも部品が 1 つ以上在る (項目 {topics.Count} 個、部品の無い項目: {string.Join(" / ", empty)})");
        var bad = topics.SelectMany(t => Texts(t).Where(s => s.Contains("{key:", StringComparison.Ordinal) || s.Contains("http", StringComparison.OrdinalIgnoreCase))
            .Select(s => $"{t.Title}: {s}")).ToList();
        Isolation.Check(topics.Count > 0 && bad.Count == 0, $"(2) 文・箇条書き・小見出しに「{{key:」と「http」が無い ({bad.Count} 件{(bad.Count == 0 ? "" : ": " + string.Join(" | ", bad))})");
    }

    /// <summary>
    /// (7) Task 4・5: 11 項目のどれにも絵が 1 枚以上在る (「検索の窓」を含む)。どの絵も、製品と同じ Source (アセンブリを名指しする形) から BitmapFrame に開けて、
    /// ピクセルの幅と高さが 0 より大きく、DPI が 192。読み上げの名前が空でない。同じファイルを 2 回使っていない。
    /// </summary>
    private static void CheckImages()
    {
        var topics = HelpContent.Build(Keymap.Default);
        foreach (var topic in topics)
        {
            var n = topic.Blocks.OfType<HelpImage>().Count();
            Isolation.Check(n >= 1, $"(7) 「{topic.Title}」に絵が 1 枚以上在る ({n} 枚)");
        }
        var paletteImages = topics.FirstOrDefault(t => t.Title == PaletteTitle)?.Blocks.OfType<HelpImage>().Count() ?? 0;
        Isolation.Check(paletteImages >= 1, $"(7) 「{PaletteTitle}」の項目が在り、絵が 1 枚以上在る ({paletteImages} 枚)");
        var images = topics.SelectMany(t => t.Blocks.OfType<HelpImage>()).ToList();
        foreach (var image in images)
        {
            BitmapFrame? frame = null;
            string error = "";
            try
            {
                var info = Application.GetResourceStream(new Uri(image.Source, UriKind.Relative));
                using var stream = info?.Stream;
                if (stream is not null)
                {
                    frame = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                }
            }
            catch (Exception ex)
            {
                error = ex.GetType().Name + ": " + ex.Message;
            }
            Isolation.Check(frame is { PixelWidth: > 0, PixelHeight: > 0 } && Math.Abs(frame.DpiX - 192) < 0.5 && Math.Abs(frame.DpiY - 192) < 0.5,
                $"(7) 絵 {image.File}: {image.Source} から開けて、大きさが 0 でなく、192 DPI ({(frame is null ? "開けない " + error : $"{frame.PixelWidth}x{frame.PixelHeight}、{frame.DpiX:0.#} DPI")})");
            Isolation.Check(!string.IsNullOrWhiteSpace(image.Description), $"(7) 絵 {image.File}: 読み上げの名前が在る (「{image.Description}」)");
        }
        var dup = images.GroupBy(i => i.File, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        Isolation.Check(dup.Count == 0, $"(7) 同じ絵のファイルを 2 回使っていない (2 回以上: {(dup.Count == 0 ? "なし" : string.Join(", ", dup))})");
    }

    /// <summary>「元に戻す」の導入 (1 つ目の文)。無ければ null。</summary>
    private static string? UndoIntro(Keymap keymap) =>
        HelpContent.Build(keymap).FirstOrDefault(t => t.Title == UndoTitle)?.Blocks.OfType<HelpText>().FirstOrDefault()?.Text;

    /// <summary>(3) キーの置き換えが、キーマップに従う。</summary>
    private static void CheckKeys()
    {
        var ctrlZ = CommandDescriptions.GestureText("Ctrl+Z");
        var standard = UndoIntro(Keymap.Default);
        Isolation.Check(standard?.Contains(ctrlZ, StringComparison.Ordinal) == true, $"(3) 既定のキーマップ: 「元に戻す」の導入に {ctrlZ} が在る (「{standard}」)");

        var shifted = UndoIntro(Keymap.Default.Merge(Overrides(CommandIds.EditUndo, "Ctrl+Shift+Z")));
        var shiftText = CommandDescriptions.GestureText("Ctrl+Shift+Z");
        Isolation.Check(shifted is not null && shifted.Contains(shiftText, StringComparison.Ordinal)
                && !shifted.Replace(shiftText, "", StringComparison.Ordinal).Contains(ctrlZ, StringComparison.Ordinal),
            $"(3) edit.undo = Ctrl+Shift+Z だけ: 導入に {shiftText} が在り、{ctrlZ} だけの言い方は無い (「{shifted}」)");

        var none = UndoIntro(Keymap.Default.Merge(Overrides(CommandIds.EditUndo)));
        Isolation.Check(none?.Contains(HelpKeys.NoKey, StringComparison.Ordinal) == true && !none.Contains(ctrlZ, StringComparison.Ordinal),
            $"(3) edit.undo を空にしたキーマップ: 導入に「{HelpKeys.NoKey}」が在る (「{none}」)");

        // 「検索の窓」: 既定では Ctrl+T と Ctrl+Shift+P。keymap.json で tab.new に Ctrl+T を割り当てると、palette.tabs はキーを失う (Keymap.Merge)
        var ctrlT = CommandDescriptions.GestureText("Ctrl+T");
        var ctrlShiftP = CommandDescriptions.GestureText("Ctrl+Shift+P");
        var palette = PaletteText(Keymap.Default);
        Isolation.Check(palette.Contains(ctrlT, StringComparison.Ordinal) && palette.Contains(ctrlShiftP, StringComparison.Ordinal),
            $"(3) 既定のキーマップ: 「{PaletteTitle}」の文に {ctrlT} と {ctrlShiftP} が在る (文 {palette.Length} 字)");
        var taken = PaletteText(Keymap.Default.Merge(Overrides(CommandIds.TabNew, "Ctrl+T")));
        Isolation.Check(taken.Contains(HelpKeys.NoKey, StringComparison.Ordinal) && taken.Contains(ctrlShiftP, StringComparison.Ordinal),
            $"(3) tab.new に Ctrl+T を割り当てたキーマップ: 「{PaletteTitle}」の文に「{HelpKeys.NoKey}」と {ctrlShiftP} が在る (文 {taken.Length} 字)");

        // スポットライト (0.5.0 Task 5): 「親タブと分割」の小見出し「スポットライト」の段 (次の小見出しまで) に、絵が 1 つと、view.spotlight のキー
        var spotKey = CommandDescriptions.GestureText("Ctrl+Shift+Enter");
        var (spotText, spotImages) = SpotlightSection(Keymap.Default);
        Isolation.Check(spotText is not null && spotImages == 1,
            $"(10) 「{SplitTitle}」に小見出し「{SpotlightHeading}」が在り、その段に絵が 1 つ ({(spotText is null ? "小見出しが無い" : $"絵 {spotImages} 枚")})");
        Isolation.Check(spotText?.Contains(spotKey, StringComparison.Ordinal) == true, $"(10) 既定のキーマップ: スポットライトの段に {spotKey} が在る");
        var (unbound, _) = SpotlightSection(Keymap.Default.Merge(Overrides(CommandIds.ViewSpotlight)));
        Isolation.Check(unbound is not null && unbound.Contains(HelpKeys.NoKey, StringComparison.Ordinal) && !unbound.Contains(spotKey, StringComparison.Ordinal),
            $"(10) view.spotlight を空にしたキーマップ: スポットライトの段に「{HelpKeys.NoKey}」が在り、{spotKey} が無い");
        var loupe = HelpContent.Build(Keymap.Default).SelectMany(t => Texts(t).Where(s => s.Contains("虫めがね", StringComparison.Ordinal)).Select(s => $"{t.Title}: {s}")).ToList();
        Isolation.Check(loupe.Count == 0, $"(10) 解説のどこにも「虫めがね」が無い ({loupe.Count} 件{(loupe.Count == 0 ? "" : ": " + string.Join(" | ", loupe))})");
    }

    private const string SplitTitle = "親タブと分割";

    private const string SpotlightHeading = "スポットライト";

    /// <summary>「親タブと分割」の小見出し「スポットライト」から次の小見出しまでの文 (無ければ null) と、絵の数。</summary>
    private static (string? Text, int Images) SpotlightSection(Keymap keymap) => Section(keymap, SplitTitle, SpotlightHeading);

    /// <summary>項目 <paramref name="title"/> の小見出し <paramref name="heading"/> から次の小見出しまでの文 (無ければ null) と、絵の数。</summary>
    private static (string? Text, int Images) Section(Keymap keymap, string title, string heading)
    {
        var blocks = HelpContent.Build(keymap).FirstOrDefault(t => t.Title == title)?.Blocks.ToList() ?? new List<HelpBlock>();
        var start = blocks.FindIndex(b => b is HelpHeading h && h.Text == heading);
        if (start < 0)
        {
            return (null, 0);
        }
        var section = blocks.Skip(start + 1).TakeWhile(b => b is not HelpHeading).ToList();
        var topic = new HelpTopic(title, section);
        return (string.Join("\n", Texts(topic)), section.OfType<HelpImage>().Count());
    }

    /// <summary>
    /// (11) 0.6.0: 「一覧」の「隠しファイルとアドレスの行」の段に、兄弟フォルダーのメニュー (「›」と「中のフォルダー」) の文と絵が 1 つ。
    /// 「ファイルの操作」の「名前の変更と新しいフォルダー」の段に、日付付きの新しいフォルダーのキーが在り、キーマップに従う。
    /// </summary>
    private static void CheckDatedAndSiblings()
    {
        var (address, addressImages) = Section(Keymap.Default, "一覧", "隠しファイルとアドレスの行");
        Isolation.Check(address is not null && address.Contains('›') && address.Contains("中のフォルダー", StringComparison.Ordinal),
            $"(11) 「一覧」の「隠しファイルとアドレスの行」に「›」と「中のフォルダー」の文が在る ({(address is null ? "小見出しが無い" : $"文 {address.Length} 字")})");
        Isolation.Check(addressImages == 1, $"(11) 「隠しファイルとアドレスの行」の段に絵が 1 つ ({addressImages} 枚)");
        const string renameHeading = "名前の変更と新しいフォルダー";
        var datedKey = CommandDescriptions.GestureText("Ctrl+Shift+D");
        var (rename, _) = Section(Keymap.Default, "ファイルの操作", renameHeading);
        Isolation.Check(rename?.Contains(datedKey, StringComparison.Ordinal) == true && rename.Contains("日付付きの新しいフォルダー", StringComparison.Ordinal),
            $"(11) 既定のキーマップ: 「{renameHeading}」の段に「日付付きの新しいフォルダー」と {datedKey} が在る");
        var (unbound, _) = Section(Keymap.Default.Merge(Overrides(CommandIds.ListNewDatedFolder)), "ファイルの操作", renameHeading);
        Isolation.Check(unbound is not null && unbound.Contains(HelpKeys.NoKey, StringComparison.Ordinal) && !unbound.Contains(datedKey, StringComparison.Ordinal),
            $"(11) list.newDatedFolder を空にしたキーマップ: 「{renameHeading}」の段に「{HelpKeys.NoKey}」が在り、{datedKey} が無い");
    }

    /// <summary>「検索の窓」の文・箇条書き・小見出しを 1 つにつないだ物 (項目が無ければ空)。</summary>
    private static string PaletteText(Keymap keymap) =>
        HelpContent.Build(keymap).FirstOrDefault(t => t.Title == PaletteTitle) is { } topic ? string.Join("\n", Texts(topic)) : "";

    private static Keymap Overrides(string id, params string[] gestures) =>
        new(new Dictionary<string, IReadOnlyList<string>> { [id] = gestures });

    /// <summary>(4) (5) (6)。</summary>
    private void CheckWindow(SceneContext context, HelpWindow w, HelpViewModel vm)
    {
        var root = BackgroundChecks.ContentOf(w);
        Isolation.Check(ReferenceEquals(root, w.ContentRoot), "「使い方」の窓の中身の根は、テンプレートを持つ Root");
        var scale = VisualTreeHelper.GetDpi(context.Window).DpiScaleX;

        // ---- (4) 860 × 620: 1 つ目の項目と「元に戻す」 ----
        var bmp = BackgroundChecks.RenderDetached(root, w.Background, Width, Height, scale);
        CheckTitle(root, vm, Titles[0]);
        var list = Descendants<ListBox>(root).SingleOrDefault(l => l.Name == "TopicList");
        Isolation.Check(list is not null && list.Items.Count == Titles.Length && list.AllowDrop == false,
            $"(4) 左の目次 (TopicList) は {Titles.Length} 行 ({(list is null ? "目次が無い" : list.Items.Count + " 行")})");
        context.WriteImage(BackgroundChecks.RenderDetached(root, w.Background, Width, Height, 1));

        // ---- 開いたときのフォーカス: 受け口を差し替えて、選んでいる項目の行へ 1 回だけ渡ることを見る (本物のフォーカスは与えない) ----
        var fallbackBefore = FocusSeam.Fallback;
        var focused = new List<(string Kind, UIElement Target)>();
        try
        {
            FocusSeam.Fallback = (kind, target) => focused.Add((kind, target));
            w.FocusSelectedTopic();
        }
        finally
        {
            FocusSeam.Fallback = fallbackBefore;
        }
        Isolation.Check(focused.Count == 1 && focused[0].Kind == "help-topic" && focused[0].Target is ListBoxItem { IsSelected: true },
            $"目次へのフォーカス: 受け口が、選んでいる項目の行で 1 回呼ばれた ({focused.Count} 回、{(focused.Count > 0 ? focused[0].Kind + " / " + focused[0].Target.GetType().Name : "")})");

        // ---- (6) 色 ----
        var (_, baseColor, surface) = BackgroundChecks.Colors(context, BackgroundTheme.Default);
        var face = Descendants<Border>(root).SingleOrDefault(b => b.Name == "ContentSurface");
        Isolation.Check(Is(w.Background, "Tnd.Base") && ReferenceEquals(w.Background, Application.Current.Resources[ThemeService.BaseKey]),
            $"(6) 窓の地は Tnd.Base ({Describe(w.Background)})");
        Isolation.Check(face is not null && Is(face.Background, "Tnd.Surface"), $"(6) 右の面 (ContentSurface) は Tnd.Surface ({Describe(face?.Background)})");
        CheckPixel(bmp, new Point(4 * scale, (Height - 4) * scale), baseColor, "(6) 左 (目次の下) の画素 = Base");
        CheckPixel(bmp, new Point((Width - 4) * scale, (Height - 4) * scale), surface, "(6) 右の面の画素 = Surface");

        var undo = vm.Topics.FirstOrDefault(t => t.Title == UndoTitle);
        vm.SelectedTopic = undo;
        BackgroundChecks.RenderDetached(root, w.Background, Width, Height, scale);
        CheckTitle(root, vm, UndoTitle);
        var scroll = Descendants<ScrollViewer>(root).SingleOrDefault(s => s.Name == "ContentScroll");
        Isolation.Check(scroll is not null && scroll.VerticalOffset == 0, $"(4) 項目を変えたあと、右は先頭 (縦のずれ {scroll?.VerticalOffset})");
        context.WriteImage(BackgroundChecks.RenderDetached(root, w.Background, Width, Height, 1), "undo");
        CheckHeadings(root, vm);
        if (scroll is not null)
        {
            CheckScrollToTop(root, w, vm, scroll);
        }

        // ---- (5) 560 × 400 で並べ直す ----
        var shown = 0;
        var shrunk = 0;
        foreach (var topic in vm.Topics.DefaultIfEmpty())
        {
            vm.SelectedTopic = topic;
            BackgroundChecks.RenderDetached(root, w.Background, MinWidth, MinHeight, 1);
            var tag = topic?.Title ?? "(項目なし)";
            if (face is null || scroll is null)
            {
                Isolation.Check(false, $"(5) [{tag}] 右の面 (ContentSurface) と ContentScroll が在る");
                continue;
            }
            var all = Descendants<Image>(face).ToList();
            var wide = all.Where(i => i.ActualWidth > face.ActualWidth + 0.5).ToList();
            shown += all.Count;
            // 元の大きさ (DIP) が面より広い絵: 縮んで収まっていることを見る (広い絵が 1 枚も無いと、縮めることを確かめていない)
            shrunk += all.Count(i => i.Source is BitmapSource b && b.Width > face.ActualWidth + 0.5 && i.ActualWidth <= face.ActualWidth + 0.5 && i.ActualWidth > 0);
            Isolation.Check(wide.Count == 0, $"(5) [{tag}] 560 × 400: 右の面の中の絵 {all.Count} 枚が、どれも面の幅 ({face.ActualWidth:0.#}) を超えない ({wide.Count} 枚が超える)");
            Isolation.Check(scroll.ComputedHorizontalScrollBarVisibility != Visibility.Visible && scroll.ExtentWidth <= scroll.ViewportWidth + 0.5,
                $"(5) [{tag}] 560 × 400: 横のスクロール バーが出ない (中身の幅 {scroll.ExtentWidth:0.#}、見える幅 {scroll.ViewportWidth:0.#})");
        }
        Isolation.Check(shown >= 1 && shrunk >= 1,
            $"(5) 560 × 400: 絵が 1 枚以上描かれ ({shown} 枚)、元の大きさが面より広い絵が、面の幅に縮んで収まっている ({shrunk} 枚)");
        context.WriteImage(BackgroundChecks.RenderDetached(root, w.Background, MinWidth, MinHeight, 1), "min");

        // ---- (8) Task 4・5: 11 項目を選んだ窓の中身 (読みやすさ・はみ出しを目で見る用) ----
        for (var i = 0; i < vm.Topics.Count; i++)
        {
            vm.SelectedTopic = vm.Topics[i];
            BackgroundChecks.RenderDetached(root, w.Background, Width, Height, 1);
            var extent = scroll?.ExtentHeight ?? 0;
            // 縦に全部を見るため、中身の高さまで伸ばした窓で描く
            context.WriteImage(BackgroundChecks.RenderDetached(root, w.Background, Width, Math.Max(Height, extent + 8), 1), $"topic{i + 1}");
        }
    }

    /// <summary>(9) 読み上げの見出しの印: 右の題は Level1、小見出しは Level2。</summary>
    private static void CheckHeadings(FrameworkElement root, HelpViewModel vm)
    {
        var title = Descendants<TextBlock>(root).SingleOrDefault(t => t.Name == "TopicTitle");
        Isolation.Check(title is not null && AutomationProperties.GetHeadingLevel(title) == AutomationHeadingLevel.Level1,
            $"(9) 右の題 (TopicTitle) の見出しの印は Level1 ({(title is null ? "題が無い" : AutomationProperties.GetHeadingLevel(title))})");
        var withHeading = vm.Topics.FirstOrDefault(t => t.Blocks.OfType<HelpHeading>().Any());
        if (!Isolation.Check(withHeading is not null, "(9) 小見出しを持つ項目が在る"))
        {
            return;
        }
        vm.SelectedTopic = withHeading;
        BackgroundChecks.RenderDetached(root, null, Width, Height, 1);
        var host = Descendants<ItemsControl>(root).Single(c => c.Name == "BlocksHost");
        var texts = withHeading!.Blocks.OfType<HelpHeading>().Select(h => h.Text).ToHashSet();
        var headings = Descendants<TextBlock>(host).Where(t => texts.Contains(t.Text)).ToList();
        Isolation.Check(headings.Count >= 1 && headings.All(h => AutomationProperties.GetHeadingLevel(h) == AutomationHeadingLevel.Level2),
            $"(9) 「{withHeading.Title}」の小見出し {headings.Count} 個の見出しの印は Level2 ({string.Join(", ", headings.Select(h => AutomationProperties.GetHeadingLevel(h)))})");
    }

    /// <summary>
    /// (4) 項目を変えたら、右のスクロールが先頭へ戻る。860 × 620 で縦に送れる項目を 2 つ選び、1 つ目を下へ送ってから 2 つ目へ変える。
    /// 送る量は 2 つ目でも送れる量 (どちらの送れる量よりも小さい) にするので、ScrollToTop が無ければ、2 つ目でも同じずれのまま残る。
    /// </summary>
    private static void CheckScrollToTop(FrameworkElement root, HelpWindow w, HelpViewModel vm, ScrollViewer scroll)
    {
        var scrollable = new List<(HelpTopic Topic, double Max)>();
        foreach (var topic in vm.Topics)
        {
            vm.SelectedTopic = topic;
            BackgroundChecks.RenderDetached(root, w.Background, Width, Height, 1);
            if (scroll.ScrollableHeight > 40)
            {
                scrollable.Add((topic, scroll.ScrollableHeight));
            }
        }
        if (!Isolation.Check(scrollable.Count >= 2, $"(4) 860 × 620 で縦に送れる項目が 2 つ以上在る ({string.Join(" / ", scrollable.Select(s => $"{s.Topic.Title} {s.Max:0}"))})"))
        {
            return;
        }
        var (a, b) = (scrollable[0], scrollable[1]);
        var amount = Math.Min(a.Max, b.Max) / 2;
        vm.SelectedTopic = a.Topic;
        BackgroundChecks.RenderDetached(root, w.Background, Width, Height, 1);
        scroll.ScrollToVerticalOffset(amount);
        BackgroundChecks.RenderDetached(root, w.Background, Width, Height, 1);
        var before = scroll.VerticalOffset;
        vm.SelectedTopic = b.Topic;
        BackgroundChecks.RenderDetached(root, w.Background, Width, Height, 1);
        Isolation.Check(before > 0 && scroll.VerticalOffset == 0,
            $"(4) 「{a.Topic.Title}」を {before:0} 送ってから「{b.Topic.Title}」へ変えると、右は先頭 (縦のずれ {scroll.VerticalOffset:0.#})");
    }

    private static void CheckTitle(FrameworkElement root, HelpViewModel vm, string expected)
    {
        var title = Descendants<TextBlock>(root).SingleOrDefault(t => t.Name == "TopicTitle");
        Isolation.Check(vm.SelectedTopic?.Title == expected && title?.Text == expected,
            $"(4) 右の題は、選んだ項目の題「{expected}」(選択 「{vm.SelectedTopic?.Title}」、題の文字 「{title?.Text}」)");
    }
}
