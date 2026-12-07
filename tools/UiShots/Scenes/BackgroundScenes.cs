using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TndFinder.App;
using TndFinder.App.Services;
using TndFinder.App.ViewModels;
using TndFinder.App.Views;
using TndFinder.Core.Settings;
using TndFinder.Core.Theme;
using TndFinder.Core.Time;
using static UiShots.Scenes.OverlayChecks;
using static UiShots.Scenes.PaneChecks;
using static UiShots.Scenes.Probe;

namespace UiShots.Scenes;

/// <summary>
/// 背景の色 (Task U-C、UI 仕様書「テーマカラー（背景の色）」) の場面が共有する道具。切り替えは設定画面と同じ経路
/// (設定 <c>appearance.background</c> を書いて <see cref="SettingsApplier"/> の Background の分)。期待の色は Core のトークン
/// (<see cref="DesignTokens.Get(Token, bool, BackgroundTheme)"/>) と重ねる関数から計算する (場面に色を直書きしない)。
/// </summary>
internal static class BackgroundChecks
{
    /// <summary>設定画面と同じ経路で背景の色を <paramref name="theme"/> にする。</summary>
    public static void Apply(SceneContext context, MainViewModel main, MainWindow window, BackgroundTheme theme)
    {
        main.Settings.Appearance.Background = BackgroundThemes.NameOf(theme);
        new SettingsApplier(main.Settings, main, window, context.ThemeService, null).Apply(SettingsScope.Background);
        Ui.WaitFor(200);
    }

    /// <summary>場面の終わり: 既定に戻し、戻ったことを主張する (後の場面は既定の色を前提にしている)。</summary>
    public static void Restore(SceneContext context, MainViewModel main, MainWindow window)
    {
        Apply(context, main, window, BackgroundTheme.Default);
        var surface = (SolidColorBrush)Application.Current.Resources[ThemeService.SurfaceKey];
        Isolation.Check(context.ThemeService!.Background == BackgroundTheme.Default
                && (context.HighContrast ? ReferenceEquals(surface, SystemColors.WindowBrush) : Argb(surface.Color) == DesignTokens.Get(Token.Surface, context.Theme == "dark")),
            $"場面の終わり: 背景の色を既定に戻した (Tnd.Surface {Describe(surface)})");
    }

    /// <summary>テーマの 3 色 (画素の 0xRRGGBB)。ハイコントラストではシステムの Window。</summary>
    public static (uint Chrome, uint Base, uint Surface) Colors(SceneContext context, BackgroundTheme theme)
    {
        if (context.HighContrast)
        {
            var w = Rgb(SystemColors.WindowColor);
            return (w, w, w);
        }
        var dark = context.Theme == "dark";
        return (Opaque(DesignTokens.Get(Token.Chrome, dark, theme)), Opaque(DesignTokens.Get(Token.Base, dark, theme)),
            Opaque(DesignTokens.Get(Token.Surface, dark, theme)));
    }

    /// <summary>
    /// 窓を出さない画面 (設定画面・取り込みの画面) の中身の根を、窓から外して <paramref name="width"/> × <paramref name="height"/> で並べ、
    /// 窓の地 (<paramref name="windowBackground"/>、本物の窓では中身の透明な所に出る) の上に描く。<paramref name="scale"/> は窓の DPI の倍率。
    /// </summary>
    public static RenderTargetBitmap RenderDetached(FrameworkElement root, Brush? windowBackground, double width, double height, double scale)
    {
        root.Measure(new Size(width, height));
        root.Arrange(new Rect(0, 0, width, height));
        root.UpdateLayout();
        Ui.Pump();
        root.UpdateLayout();
        var bmp = new RenderTargetBitmap((int)Math.Round(width * scale), (int)Math.Round(height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        var background = new DrawingVisual();
        using (var dc = background.RenderOpen())
        {
            dc.DrawRectangle(windowBackground ?? Brushes.Transparent, null, new Rect(0, 0, width, height));
        }
        bmp.Render(background);
        bmp.Render(root);
        return bmp;
    }

    /// <summary>
    /// 窓 (表示しない) の中身の根。窓からは外さない: 窓はアプリの窓の一覧にあるので、アプリのリソースの張り替え (背景の色の切り替え) が
    /// 窓から中身へ届く (外した根には届かない)。根だけを測って並べて描く (<see cref="RenderDetached"/>)。
    /// </summary>
    public static FrameworkElement ContentOf(Window window) => (FrameworkElement)window.Content;

    /// <summary>設定画面の ViewModel (確認用。保存は書かない差し替え、取り込み・ファイルを開くボタンは何もしない)。</summary>
    public static SettingsViewModel SettingsViewModel(SceneContext context, MainViewModel main, MainWindow window) =>
        new(main.Settings, new SettingsApplier(main.Settings, main, window, context.ThemeService, null), context.Saver, main, () => Keymap.Default, null,
            new SettingsActions());

    /// <summary>設定画面の窓を作る (HWND を持たせず、表示しない)。</summary>
    public static SettingsWindow SettingsWindow(SceneContext context, SettingsViewModel vm)
    {
        var w = new SettingsWindow(vm, context.Saver);
        Isolation.Check(new System.Windows.Interop.WindowInteropHelper(w).Handle == IntPtr.Zero && !w.IsVisible,
            "設定画面の窓は HWND を持たず、表示していない (中身だけを画像にする)");
        return w;
    }

    /// <summary>設定画面の窓の中身の大きさ (窓の 760 × 560 から OS の枠とタイトルバーの分を引いた目安。実際の枠の幅は要手動確認)。</summary>
    public const double SettingsWidth = 744;
    public const double SettingsHeight = 521;

    /// <summary>取り込みの画面の中身の大きさ (窓の 680 × 620 から同じだけ引いた目安)。</summary>
    public const double WizardWidth = 664;
    public const double WizardHeight = 581;
}

/// <summary>
/// background-themes (Task U-C): 背景の色の 7 テーマを設定画面と同じ経路で順に当て、テーマごとに
/// (1) リソース 21 個が (テーマ × 明暗) の表の値 (Chrome / Base / Surface 以外は既定と同じ値)・画素 (タイトルバーの行 = Chrome、帯 = Base、面 = Surface、
/// アクティブなペインの枠 = Accent、非アクティブなペインの枠 = Surface の上の Stroke) (<see cref="ColorTokensScene.Check"/>)、
/// (2) 選択中の親タブ = Surface でツールバーと切れ目なくつながる、非選択の親タブの地 = Chrome、ツールバーの下の線 = Surface の上の Stroke、
/// パンくず欄 = Surface の上の Subtle、ステータスバー = Base、
/// (3) 一覧の行 (選択行 = Surface の上の SelectedRow、ホバー) とアドレス行 (欄 = Surface の上の Subtle) を、既存の場面 list-rows / address-row を
/// このテーマのまま走らせて確かめる (どちらも期待の色を今のリソースから計算する)、
/// (4) 確認のダイアログ (confirm-delete-recycle-1 をこのテーマで)、設定画面と取り込みの画面の中身 (窓を出さずに描く。窓の地 = Base、右の面 = Surface)、
/// (5) 窓の中の重ね層の 2 つの箱 (「＋」の小窓とタブの一覧。地 = Surface、縁 = その上の Stroke) を開いて閉じる。
/// ハイコントラスト (<c>--high-contrast</c>) では、テーマを変えてもリソースはシステムの色のまま (値は覚えている) で、画素は Window の色。
/// 画像はテーマごとに <c>background-themes-&lt;テーマ&gt;-&lt;明暗&gt;.png</c> と、ダイアログ・設定画面・取り込みの画面・箱。
/// </summary>
internal sealed class BackgroundThemesScene : IScene
{
    public string Name => "background-themes";

    public void Run(SceneContext context)
    {
        var main = context.Main;
        var window = context.Window;
        try
        {
            foreach (var theme in BackgroundThemes.All)
            {
                var tag = BackgroundThemes.NameOf(theme);
                BackgroundChecks.Apply(context, main, window, theme);
                Isolation.Check(context.ThemeService!.Background == theme && main.Settings.Appearance.Background == tag,
                    $"[{tag}] 設定 appearance.background = {main.Settings.Appearance.Background}、ThemeService.Background = {context.ThemeService.Background}");
                ColorTokensScene.Check(context, theme);
                CheckTitleAndToolbar(context, theme, tag);
                context.Shoot(tag);

                new ListRowsScene().Run(context.Named($"{Name}-{tag}-list-rows"));
                new AddressRowScene().Run(context.Named($"{Name}-{tag}-address-row"));
                new ConfirmDeleteRecycle1Scene().Run(context.Named($"{Name}-{tag}-confirm"));
                CheckSettingsWindow(context, theme, tag);
                CheckImportWizard(context, theme, tag);
            }
            CheckOverlays(context);
        }
        finally
        {
            BackgroundChecks.Restore(context, main, window);
        }
    }

    private void CheckTitleAndToolbar(SceneContext context, BackgroundTheme theme, string tag)
    {
        var window = context.Window;
        var root = Root(context);
        var hc = context.HighContrast;
        var dark = context.Theme == "dark";
        var (chrome, baseColor, surface) = BackgroundChecks.Colors(context, theme);
        var stroke = hc ? Rgb(SystemColors.WindowTextColor) : Over(DesignTokens.Get(Token.Stroke, dark, theme), surface);
        var subtle = hc ? Rgb(SystemColors.WindowColor) : Over(DesignTokens.Get(Token.Subtle, dark, theme), surface);
        var scale = VisualTreeHelper.GetDpi(window).DpiScaleX;
        var bmp = Ui.RenderWindowContent(window, scale);

        // 親タブの行: 選択中だけ Surface で、ツールバー (Surface) と切れ目なくつながる。非選択は Chrome
        var groupBar = (GroupBar)window.FindName("GroupBarView")!;
        var host = (FrameworkElement)groupBar.FindName("GroupsHost")!;
        var tabs = Descendants<Button>(host).Where(b => b.DataContext is GroupViewModel).ToList();
        var activeTab = tabs.Single(b => ((GroupViewModel)b.DataContext).IsActive);
        CheckPixel(bmp, Local(activeTab, root, 3, 12), surface, $"[{tag}] 選択中の親タブの地 = Surface");
        foreach (var tab in tabs.Where(t => !ReferenceEquals(t, activeTab)))
        {
            CheckPixel(bmp, Local(tab, root, 3, 12), chrome, $"[{tag}] 非選択の親タブの地 = Chrome");
        }
        CheckPixel(bmp, Local(activeTab, root, activeTab.ActualWidth / 2, -4), chrome, $"[{tag}] 選択中の親タブの上の空き = Chrome");
        var x = (int)Math.Round(Local(activeTab, root, 3, 0).X);
        int y0 = (int)Math.Round(Local(activeTab, root, 0, 14).Y), y1 = (int)Math.Round((40 + 6) * scale);
        var seam = Enumerable.Range(y0, y1 - y0).Select(y => (y, px: Ui.PixelAt(bmp, x, y))).Where(p => p.px != surface).ToList();
        Isolation.Check(seam.Count == 0, $"[{tag}] 選択中の親タブからツールバーまで ({x}, {y0}〜{y1 - 1}) がすべて Surface" +
            (seam.Count == 0 ? "" : ": " + string.Join(" ", seam.Take(6).Select(p => $"y{p.y}=#{p.px:X6}"))));

        // ツールバーの下の 1 px の線 (内側の ToolBarEdge が行の Surface の上に描く) と、その下のペインの間 (Base)
        var row = (FrameworkElement)window.FindName("ToolBarRow")!;
        CheckPixel(bmp, Local(row, root, root.ActualWidth - 60, 43.5), stroke, $"[{tag}] ツールバーの下の線 = Surface の上の Stroke");
        CheckPixel(bmp, Local(row, root, root.ActualWidth - 60, 42.5), surface, $"[{tag}] 線の上はツールバーの Surface");

        // パンくず欄 (Surface の上の Subtle): 窓の上の行の欄の右寄りの上端の近く (文字の無い所。ペインの選び方に依らない)
        var area = (Border)AddressRows.TopBar(window).FindName("AddressArea")!;
        CheckPixel(bmp, Local(area, root, area.ActualWidth - 30, 3), subtle, $"[{tag}] パンくず欄の地 = Surface の上の Subtle");

        // ステータスバー (Base)
        var status = (FrameworkElement)window.FindName("StatusBarRow")!;
        CheckPixel(bmp, Local(status, root, status.ActualWidth / 2, 2), baseColor, $"[{tag}] ステータスバー = Base");
    }

    /// <summary>設定画面 (「外観」) の中身: 窓の地 = Base (左のカテゴリーの所)、右の面 = Surface、選択中の見本 = 今のテーマ。</summary>
    private void CheckSettingsWindow(SceneContext context, BackgroundTheme theme, string tag)
    {
        var (_, baseColor, surface) = BackgroundChecks.Colors(context, theme);
        var vm = BackgroundChecks.SettingsViewModel(context, context.Main, context.Window);
        var w = BackgroundChecks.SettingsWindow(context, vm);
        try
        {
            var root = BackgroundChecks.ContentOf(w);
            vm.SelectedCategory = vm.Category("外観");
            var scale = VisualTreeHelper.GetDpi(context.Window).DpiScaleX;
            var bmp = BackgroundChecks.RenderDetached(root, w.Background, BackgroundChecks.SettingsWidth, BackgroundChecks.SettingsHeight, scale);
            Isolation.Check(ReferenceEquals(w.Background, Application.Current.Resources[ThemeService.BaseKey]),
                $"[{tag}] 設定画面の窓の地は Tnd.Base のブラシ ({Describe(w.Background)})");
            CheckPixel(bmp, new Point(4 * scale, (BackgroundChecks.SettingsHeight - 4) * scale), baseColor, $"[{tag}] 設定画面の左 (カテゴリーの下) = Base");
            CheckPixel(bmp, new Point((BackgroundChecks.SettingsWidth - 4) * scale, (BackgroundChecks.SettingsHeight - 4) * scale), surface,
                $"[{tag}] 設定画面の右の面 = Surface");
            Isolation.Check(vm.Background?.Selected.Theme == theme, $"[{tag}] 見本の列の選択 = {vm.Background?.Selected.Name}");
            context.WriteImage(BackgroundChecks.RenderDetached(root, w.Background, BackgroundChecks.SettingsWidth, BackgroundChecks.SettingsHeight, 1),
                $"{tag}-settings");
        }
        finally
        {
            w.Close();
            // 表示していない窓の Close で Closed が来なくても、テーマの道の知らせから外す (2 回目の取り外しは何もしない)
            vm.Detach();
        }
    }

    /// <summary>
    /// 取り込みの画面の中身 (始めのページ)。窓の地 = Base (中身は Fluent のボタンと文字で、地の色を持たない)。取り込みの道は作るだけで動かさない
    /// (画面のボタンを押さない。ファイルを選ぶダイアログ・確認は出ない)。
    /// </summary>
    private void CheckImportWizard(SceneContext context, BackgroundTheme theme, string tag)
    {
        var (_, baseColor, _) = BackgroundChecks.Colors(context, theme);
        var import = new ImportService(context.Main, null!, null!, null!, () => Keymap.Default, SystemClock.Instance, context.Log, _ => { });
        var wizardVm = new ImportWizardViewModel(import, ImportWizardMode.Manage, Path.GetTempPath());
        var wizard = new ImportWizard(wizardVm);
        try
        {
            // ページを移ると、前のページの経過の文が消える (K06: 始めのページの「書き出しました。」が zip のページに残っていた)。
            // 文は直接入れる (書き出しは動かさない)。ページを移るコマンドはダイアログを出さない。確かめたら始めのページへ戻す
            wizardVm.Progress = "書き出しました。";
            wizardVm.ChooseBundleCommand.Execute(null);
            Isolation.Check(wizardVm.IsBundlePage && wizardVm.Progress.Length == 0 && wizardVm.ErrorText.Length == 0,
                $"[{tag}] 取り込みの画面: zip のページへ移ると経過の文が消える (Progress = \"{wizardVm.Progress}\")");
            wizardVm.Progress = "読み込んでいます…";
            wizardVm.BackCommand.Execute(null);
            Isolation.Check(wizardVm.IsStartPage && wizardVm.Progress.Length == 0,
                $"[{tag}] 取り込みの画面: 始めのページへ戻ると経過の文が消える (Progress = \"{wizardVm.Progress}\")");

            Isolation.Check(new System.Windows.Interop.WindowInteropHelper(wizard).Handle == IntPtr.Zero && !wizard.IsVisible,
                $"[{tag}] 取り込みの画面の窓は HWND を持たず、表示していない");
            var root = BackgroundChecks.ContentOf(wizard);
            // 表示しない窓には Fluent の窓のスタイルが当たらず、窓から受け継ぐ文字の色が既定の黒になる (ダークの画像で読めない。U-C の修正 X9)。
            // 本物の窓と同じく文字を Text1 にしてから描く (主張は地の画素だけなので結果は変わらない)
            root.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, ThemeService.Text1Key);
            var scale = VisualTreeHelper.GetDpi(context.Window).DpiScaleX;
            var bmp = BackgroundChecks.RenderDetached(root, wizard.Background, BackgroundChecks.WizardWidth, BackgroundChecks.WizardHeight, scale);
            Isolation.Check(ReferenceEquals(wizard.Background, Application.Current.Resources[ThemeService.BaseKey]),
                $"[{tag}] 取り込みの画面の窓の地は Tnd.Base のブラシ ({Describe(wizard.Background)})");
            CheckPixel(bmp, new Point(4 * scale, 4 * scale), baseColor, $"[{tag}] 取り込みの画面の左上の余白 = Base");
            CheckPixel(bmp, new Point((BackgroundChecks.WizardWidth - 4) * scale, (BackgroundChecks.WizardHeight / 2) * scale), baseColor,
                $"[{tag}] 取り込みの画面の右の余白 = Base");
            context.WriteImage(BackgroundChecks.RenderDetached(root, wizard.Background, BackgroundChecks.WizardWidth, BackgroundChecks.WizardHeight, 1), $"{tag}-import");
        }
        finally
        {
            wizard.Close();
        }
    }

    /// <summary>
    /// 窓の中の重ね層の 2 つの箱をテーマごとに開いて、縁 = 箱の Surface の上の Stroke・中 = Surface を画素で確かめて閉じる
    /// (開き方・閉じ方は overlay-new-item / overlay-tabs-list-edge と同じ。フォーカスは差し込み口で控えるだけ)。
    /// </summary>
    private void CheckOverlays(SceneContext context)
    {
        var main = context.Main;
        var window = context.Window;
        var root = Root(context);
        var host = Host(window);
        using var setup = new TabsOverflowSetup(context);
        var strip = setup.Strip;
        var list = setup.Pane.TabList;
        var view = strip.OverflowListControl;
        var pane = setup.Pane;
        // アクティブなタブの「+」の働き: 窓の上の行のボタン・箱・差し込み口と、その ViewModel (R09)
        var bar = AddressRows.TopBar(window);
        var newButton = (Button)bar.FindName("NewButton")!;
        var item = AddressRows.TopVm(pane.ActiveTab!).NewItem;
        var focused = new List<TextBox>();
        var listRequests = 0;
        strip.PopupOpenOverride = null;
        view.FocusBoxOverride = focused.Add;
        bar.NewItemFocusOverride = focused.Add;
        bar.FocusListRequestOverride = () => listRequests++;
        try
        {
            foreach (var theme in BackgroundThemes.All)
            {
                var tag = BackgroundThemes.NameOf(theme);
                BackgroundChecks.Apply(context, main, window, theme);

                newButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Ui.WaitFor(300);
                var content = bar.NewItemContent;
                if (Isolation.Check(item.IsOpen && host.IsShowing(content), $"[{tag}] 「＋」の小窓が重ね層に出た"))
                {
                    var box = RectIn(content, host);
                    CheckBoxEdge(window, box, "Tnd.Surface", $"[{tag}] 「＋」の小窓");
                    context.ShootRegion(Around(box, root), 1, $"{tag}-new-item");
                }
                item.Close();
                Ui.WaitFor(200);

                strip.MoreButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Ui.WaitFor(300);
                if (Isolation.Check(list.IsOpen && host.IsShowing(view), $"[{tag}] タブの一覧が重ね層に出た"))
                {
                    var box = RectIn(view, host);
                    CheckBoxEdge(window, box, "Tnd.Surface", $"[{tag}] タブの一覧");
                    context.ShootRegion(Around(box, root), 1, $"{tag}-tabs-list");
                }
                list.Dismiss();
                Ui.WaitFor(200);
                Isolation.Check(!host.IsOpen && host.ChildCount == 0, $"[{tag}] 2 つの箱を閉じた (層に子が残らない)");
            }
            Console.WriteLine($"  info 重ね層の箱: 入力欄へのフォーカスの依頼 {focused.Count} 回、一覧へのフォーカスの依頼 {listRequests} 回 (どれも差し込み口で控えただけ)");
        }
        finally
        {
            item.Close();
            list.Dismiss();
            view.FocusBoxOverride = null;
            bar.NewItemFocusOverride = null;
            bar.FocusListRequestOverride = null;
            Ui.WaitFor(200);
        }
    }
}

/// <summary>
/// background-kept-view (Task U-C): 表示を残して隠している親タブの表示にも、背景の色の切り替えが届く。親タブ 1 → 2 → 1 で親タブ 2 の表示を隠して残し、
/// 背景の色を変える (設定画面と同じ経路) と、隠れているペインのカードの地がその場で新しい Surface のブラシになっている (DynamicResource)。
/// 親タブ 2 へ切り替えると、同じ表示 (作り直していない) のカードの中の画素が新しい Surface。
/// </summary>
internal sealed class BackgroundKeptViewScene : IScene
{
    public string Name => "background-kept-view";

    public void Run(SceneContext context)
    {
        using var session = GroupViewsChecks.Open(context, keptGroups: 3);
        if (session is null)
        {
            return;
        }
        var main = session.Main;
        var window = session.Window;
        var g1 = main.Groups[0];
        var g2 = main.Groups[1];
        try
        {
            var ok = GroupViewsChecks.Switch(session, g2) && GroupViewsChecks.Switch(session, g1);
            var hidden = GroupViewsChecks.ViewOf(window, g2.Panes[0]);
            if (!Isolation.Check(ok && hidden is not null && !hidden.IsVisible, "親タブ 1 → 2 → 1: 親タブ 2 の表示は隠れて残っている"))
            {
                return;
            }
            MeasureSelection(context, session);
            var card = (Border)Card(hidden!);
            var before = card.Background;
            const BackgroundTheme theme = BackgroundTheme.Rose;
            BackgroundChecks.Apply(context, main, window, theme);
            var surfaceBrush = Application.Current.Resources[ThemeService.SurfaceKey];
            var (_, _, surface) = BackgroundChecks.Colors(context, theme);
            Isolation.Check(!hidden!.IsVisible && ReferenceEquals(card.Background, surfaceBrush)
                    && (context.HighContrast || !ReferenceEquals(card.Background, before)),
                $"隠れたままの親タブ 2 のカードの地が、切り替えた Surface のブラシになった ({Describe(before)} → {Describe(card.Background)})");
            GroupViewsChecks.Switch(session, g2);
            var shown = GroupViewsChecks.ViewOf(window, g2.Panes[0]);
            var root = (FrameworkElement)window.Content;
            var scale = VisualTreeHelper.GetDpi(window).DpiScaleX;
            var bmp = Ui.RenderWindowContent(window, scale);
            var shownCard = Card(shown!);
            Isolation.Check(ReferenceEquals(shown, hidden) && shown!.IsVisible, "親タブ 2 へ切り替えると、残っていた同じ表示が見える");
            CheckPixel(bmp, Local(shownCard, root, shownCard.ActualWidth - 8, shownCard.ActualHeight - 8), surface, "親タブ 2 のカードの中 = 切り替えた Surface");
            context.Shoot(window);
        }
        finally
        {
            BackgroundChecks.Restore(context, main, window);
        }
    }

    /// <summary>
    /// U-C の修正 X8: 設定画面で見本を 1 つ選ぶ (VM の Selected。反映 → 保存の依頼 → ディスパッチャーが暇になるまで) のにかかる時間を測る。
    /// 残してある親タブの表示が 3 組 (親タブ 1・2・3 を順に見せたあと) の形で、ブルーとローズを交互に 10 回。info に出すだけ (主張しない。機械の速さで変わるため)。
    /// </summary>
    private static void MeasureSelection(SceneContext context, Session session)
    {
        var main = session.Main;
        GroupViewsChecks.Switch(session, main.Groups[2]);
        GroupViewsChecks.Switch(session, main.Groups[0]);
        var (all, visible) = GroupViewsChecks.Count(session.Window);
        var vm = BackgroundChecks.SettingsViewModel(context, main, session.Window);
        try
        {
            var item = vm.Background!;
            var service = context.ThemeService!;
            int brushes0 = service.BrushWrites, styles0 = service.PopupStyleWrites;
            var times = new List<double>();
            for (var i = 0; i < 10; i++)
            {
                var target = item.Swatches.Single(s => s.Theme == (i % 2 == 0 ? BackgroundTheme.Blue : BackgroundTheme.Rose));
                var sw = System.Diagnostics.Stopwatch.StartNew();
                item.Selected = target;
                Ui.Pump();
                times.Add(sw.Elapsed.TotalMilliseconds);
            }
            var sorted = times.OrderBy(t => t).ToList();
            Console.WriteLine($"  info 見本を 1 つ選ぶ時間 (ペインの表示 {all} 個・見えている {visible} 個): 中央値 {sorted[sorted.Count / 2]:0.0} ms、" +
                              $"最小 {sorted[0]:0.0} ms、最大 {sorted[^1]:0.0} ms ({string.Join(" ", times.Select(t => t.ToString("0.0")))})、" +
                              $"1 回あたりのブラシの入れ直し {(service.BrushWrites - brushes0) / 10.0:0.#} 個・暗黙のスタイルの作り直し {(service.PopupStyleWrites - styles0) / 10.0:0.#} 個");
            if (!context.HighContrast)
            {
                // 変わるのは Chrome / Base / Surface の 3 つ (既定の背景ではない 2 色の間なので、3 つとも変わる)。スタイルは Surface を引く ComboBox だけ
                Isolation.Check(service.BrushWrites - brushes0 == 30 && service.PopupStyleWrites - styles0 == 10,
                    $"見本を 1 つ選ぶと、入れ直すブラシは 3 つ・作り直す暗黙のスタイルは 1 つ (10 回で {service.BrushWrites - brushes0} 個 / {service.PopupStyleWrites - styles0} 個)");
            }
        }
        finally
        {
            vm.Detach();
            // 次の主張 (隠れた表示に「切り替えた」ブラシが届く) のために既定へ戻す
            BackgroundChecks.Apply(context, main, session.Window, BackgroundTheme.Default);
        }
    }
}

/// <summary>
/// settings-background (Task U-C): 設定画面「外観 → 背景の色」の見本の列。窓は出さず、中身を窓から外して描く。
/// 7 つの見本 (名前・読み上げの名前・窓の形の 3 色 = いまの明暗の表の値)、折り返し、選択中の見本 (Accent の 2 px の輪・印・太字)、
/// キーボード (Tab で列に 1 回入る・矢印で選ぶ: ListBox の決まり。フォーカスの輪は Fluent の FocusVisualStyle。本物のキーとフォーカスは要手動確認)。
/// 見本を選ぶ (VM の Selected と、ListBox の SelectedItem の 2 つの経路) と、その場で設定・ThemeService・ブラシが変わり、保存を頼み、
/// 描き直した画面の面と輪が新しい色・位置になる。
/// </summary>
internal sealed class SettingsBackgroundScene : IScene
{
    public string Name => "settings-background";

    public void Run(SceneContext context)
    {
        var main = context.Main;
        var window = context.Window;
        var vm = BackgroundChecks.SettingsViewModel(context, main, window);
        var w = BackgroundChecks.SettingsWindow(context, vm);
        try
        {
            Run(context, vm, w);
        }
        finally
        {
            w.Close();
            vm.Detach();
            BackgroundChecks.Restore(context, main, window);
        }
    }

    private void Run(SceneContext context, SettingsViewModel vm, SettingsWindow w)
    {
        var dark = context.Theme == "dark";
        var root = BackgroundChecks.ContentOf(w);
        Isolation.Check(ReferenceEquals(root, w.ContentRoot), "設定画面の中身の根は、テンプレートを持つ Root");
        vm.SelectedCategory = vm.Category("外観");
        var scale = VisualTreeHelper.GetDpi(context.Window).DpiScaleX;
        var bmp = BackgroundChecks.RenderDetached(root, w.Background, BackgroundChecks.SettingsWidth, BackgroundChecks.SettingsHeight, scale);
        var item = vm.Background!;
        var listBox = Descendants<ListBox>(root).Single(l => l.Name == "SwatchList");
        Isolation.Check(ReferenceEquals(listBox.DataContext, item) && vm.Category("外観").Items.Contains(item)
                && vm.Category("外観").Items.ToList().IndexOf(item) == 1,
            "「外観」の 2 番目 (テーマの次) に「背景の色」の見本の列がある");
        var names = item.Swatches.Select(s => s.Name).ToList();
        Isolation.Check(names.SequenceEqual(BackgroundThemes.All.Select(BackgroundThemes.DisplayName)) && names.Count == 7,
            $"見本は 7 つ: {string.Join(" / ", names)}");
        var containers = item.Swatches.Select(s => (ListBoxItem)listBox.ItemContainerGenerator.ContainerFromItem(s)).ToList();
        Isolation.Check(containers.All(c => c is not null), "7 つの見本の入れ物がある");
        Isolation.Check(AutomationProperties.GetName(listBox) == "背景の色"
                && containers.Select((c, i) => AutomationProperties.GetName(c) == names[i]).All(x => x),
            $"読み上げの名前: 列 = 「{AutomationProperties.GetName(listBox)}」、見本 = テーマ名 ({string.Join(" / ", containers.Select(AutomationProperties.GetName))})");
        Isolation.Check(listBox.SelectionMode == SelectionMode.Single && KeyboardNavigation.GetTabNavigation(listBox) == KeyboardNavigationMode.Once
                && containers.All(c => c.FocusVisualStyle is not null && c.Focusable),
            "キーボード: 選べるのは 1 つ (ラジオボタンの組と同じ)、Tab で列に 1 回入る、見本はフォーカスでき、フォーカスの輪 (FocusVisualStyle) がある (本物のキーとフォーカスは要手動確認)");
        // U-C の修正 X7: 列の中にスクロールの部品が無い (あるとホイールを処理済みにして、見本の上で設定画面が送れない。本物のホイールは要手動確認)
        var scrollers = Descendants<ScrollViewer>(listBox).Count();
        Isolation.Check(scrollers == 0, $"見本の列の中に ScrollViewer が無い ({scrollers} 個)");
        Isolation.Check(item.Selected.Theme == BackgroundTheme.Default && ReferenceEquals(listBox.SelectedItem, item.Selected),
            $"初めは「既定」が選ばれている ({item.Selected.Name})");

        // 並び: 横に並べ、入らなければ折り返す。どの見本も列の幅の中
        var listLeft = Offset(listBox, root).X;
        var rects = containers.Select(c => new Rect(Offset(c, root), c.RenderSize)).ToList();
        var rows = rects.Select(r => Math.Round(r.Top)).Distinct().Count();
        Console.WriteLine($"  info 見本の並び: 列の幅 {listBox.ActualWidth:0.#}、行 {rows}、" + string.Join(" ", rects.Select((r, i) => $"{names[i]}({r.Left - listLeft:0},{r.Top:0} {r.Width:0}x{r.Height:0})")));
        Isolation.Check(rects.All(r => r.Right <= listLeft + listBox.ActualWidth + 0.5) && rects.Zip(rects.Skip(1), (a, b) => b.Left > a.Left || b.Top > a.Top).All(x => x),
            $"見本は左から順に並び、列の幅 ({listBox.ActualWidth:0.#}) からはみ出さない (行 {rows})");

        CheckSwatches(bmp, root, containers, item, dark, scale, "初め");
        context.WriteImage(BackgroundChecks.RenderDetached(root, w.Background, BackgroundChecks.SettingsWidth, BackgroundChecks.SettingsHeight, 1));

        // ---- 選ぶ (見本を押したときと同じ: VM の Selected) → その場で反映・保存を頼む ----
        var writesBefore = context.Saver.WriteCount;
        item.Selected = item.Swatches.Single(s => s.Theme == BackgroundTheme.Blue);
        Ui.WaitFor(200);
        CheckApplied(context, item, listBox, BackgroundTheme.Blue, writesBefore);
        bmp = BackgroundChecks.RenderDetached(root, w.Background, BackgroundChecks.SettingsWidth, BackgroundChecks.SettingsHeight, scale);
        var (_, baseColor, surface) = BackgroundChecks.Colors(context, BackgroundTheme.Blue);
        CheckPixel(bmp, new Point((BackgroundChecks.SettingsWidth - 4) * scale, (BackgroundChecks.SettingsHeight - 4) * scale), surface, "選んだ直後: 設定画面の右の面 = ブルーの Surface");
        CheckPixel(bmp, new Point(4 * scale, (BackgroundChecks.SettingsHeight - 4) * scale), baseColor, "選んだ直後: 設定画面の左 = ブルーの Base");
        // 選んだあとも同じ列と同じ見本の入れ物 (作り直すと、矢印キーで選んでいる途中のキーボードのフォーカスが列から外れる)
        var listAfter = Descendants<ListBox>(root).SingleOrDefault(l => l.Name == "SwatchList");
        var containersAfter = listAfter is null ? new List<ListBoxItem>()
            : item.Swatches.Select(s => (ListBoxItem)listAfter.ItemContainerGenerator.ContainerFromItem(s)).ToList();
        var sameList = ReferenceEquals(listAfter, listBox);
        var sameContainers = containersAfter.Count == containers.Count && containersAfter.Zip(containers, ReferenceEquals).All(x => x);
        var connected = containers.All(c => c.IsDescendantOf(root));
        Isolation.Check(sameList && sameContainers && connected,
            $"選んだあとも見本の列 (同じ {sameList}) と 7 つの入れ物 (同じ {sameContainers}、画面の木の中 {connected}) は作り直されていない");
        CheckSwatches(bmp, root, containersAfter.Count == 7 ? containersAfter : containers, item, dark, scale, "ブルーを選んだあと");
        context.WriteImage(BackgroundChecks.RenderDetached(root, w.Background, BackgroundChecks.SettingsWidth, BackgroundChecks.SettingsHeight, 1), "blue");

        // ---- ListBox の選択 (矢印キー・クリックで ListBox が選ぶ経路) → 束縛で VM → 反映 ----
        writesBefore = context.Saver.WriteCount;
        listBox.SelectedItem = item.Swatches.Single(s => s.Theme == BackgroundTheme.Gold);
        Ui.WaitFor(200);
        CheckApplied(context, item, listBox, BackgroundTheme.Gold, writesBefore);

        // ---- ←→ (U-C の修正 X4): 並びの前 / 次へ、端で回る。折り返した 2 行目にも届く。キーは要素へ直接流すだけ (合成入力ではない)、
        // フォーカスは差し込み口で控える (本物のフォーカスは動かさない) ----
        CheckArrowKeys(context, item, listBox);

        // ---- 選択を外す操作 (Ctrl+クリック / Ctrl+Space で ListBox が選択を null にする経路。U-C の修正 X5): 元の選択に戻り、輪と印は消えない ----
        var kept = item.Selected;
        var keptContainer = (ListBoxItem)listBox.ItemContainerGenerator.ContainerFromItem(kept);
        // 2 つの経路: 見本の入れ物の選択を外す (Ctrl+クリック / Ctrl+Space は ListBoxItem の選択を切り替える) と、列の選択を null にする
        keptContainer.IsSelected = false;
        Ui.WaitFor(200);
        Console.WriteLine($"  info 見本の選択を外したあと: 列 {(listBox.SelectedItem as BackgroundSwatch)?.Name ?? "なし"}、見本 {keptContainer.IsSelected}");
        Isolation.Check(ReferenceEquals(listBox.SelectedItem, kept) && keptContainer.IsSelected,
            $"見本の選択を外す (Ctrl+クリックの経路) と、元の「{kept.Name}」に戻る (列 {(listBox.SelectedItem as BackgroundSwatch)?.Name ?? "なし"})");
        listBox.SelectedItem = null;
        Ui.WaitFor(200);
        var keptCheck = Descendants<Border>(keptContainer).Single(b => b.Name == "Check");
        Isolation.Check(ReferenceEquals(listBox.SelectedItem, kept) && keptContainer.IsSelected && keptCheck.Visibility == Visibility.Visible
                && ReferenceEquals(item.Selected, kept) && context.Main.Settings.Appearance.Background == kept.Value,
            $"選択を外す操作のあと: 列の選択は元の「{kept.Name}」に戻る (列 {(listBox.SelectedItem as BackgroundSwatch)?.Name ?? "なし"}、印 {keptCheck.Visibility})、設定はそのまま");

        CheckOsThemeChange(context, item, dark);
        CheckModeSwitchKeepsBackground(context, vm, item, dark);

        // ---- 知らない値 (手で書いた設定) は「既定」を選んで見せ、値は書き換えない ----
        context.Main.Settings.Appearance.Background = "purple";
        item.Refresh();
        Isolation.Check(item.Selected.Theme == BackgroundTheme.Default && context.Main.Settings.Appearance.Background == "purple",
            $"知らない値「purple」: 見本は「{item.Selected.Name}」、設定の値はそのまま ({context.Main.Settings.Appearance.Background})");
    }

    /// <summary>
    /// U-C の修正 X6: 設定画面を開いたまま、設定画面を通らずに明暗が変わる (OS の明暗・ハイコントラストの切り替えは ThemeService が張り直すだけ) と、見本も塗り直される。
    /// ここでは ThemeService に反対の明暗を直接当てて (OS の切り替えと同じく設定画面の VM を通らない)、見本の帯の色を見る。終わったら元の明暗に戻す。
    /// </summary>
    private static void CheckOsThemeChange(SceneContext context, BackgroundSwatchesItem item, bool dark)
    {
        var service = context.ThemeService!;
        var original = context.Main.Settings.Appearance.Theme;
        var swatch = item.Swatches.Single(s => s.Theme == BackgroundTheme.Rose);
        try
        {
            service.Apply(dark ? "Light" : "Dark");
            Ui.WaitFor(300);
            var expected = DesignTokens.Get(Token.Chrome, !dark, BackgroundTheme.Rose);
            var actual = swatch.Chrome is SolidColorBrush b ? Argb(b.Color) : 0;
            Isolation.Check(service.IsDark == !dark && actual == expected,
                $"設定画面を通らずに明暗が {(dark ? "ライト" : "ダーク")} に変わると、見本 (ローズの帯) も塗り直される (#{actual:X8}、期待 #{expected:X8})");
        }
        finally
        {
            service.Apply(original);
            Ui.WaitFor(300);
        }
        var back = swatch.Chrome is SolidColorBrush c ? Argb(c.Color) : 0;
        Isolation.Check(service.IsDark == dark && back == DesignTokens.Get(Token.Chrome, dark, BackgroundTheme.Rose),
            $"元の明暗に戻すと、見本も元の色 (#{back:X8})");
    }

    /// <summary>
    /// U-C の修正 X9: 色付きの背景 (ブルー) のまま、設定画面の「テーマ」で反対の明暗を選ぶと、Tnd.Chrome / Base / Surface はブルーの反対の明暗の値になり、
    /// 見本も反対の明暗で塗り直される。終わったら元の明暗と背景に戻す。
    /// </summary>
    private static void CheckModeSwitchKeepsBackground(SceneContext context, SettingsViewModel vm, BackgroundSwatchesItem item, bool dark)
    {
        var settings = context.Main.Settings;
        var themeChoice = vm.Category("外観").Items.OfType<ChoiceItem>().First(c => c.Label == "テーマ");
        var original = themeChoice.Selected;
        var originalBackground = item.Selected;
        try
        {
            item.Selected = item.Swatches.Single(s => s.Theme == BackgroundTheme.Blue);
            themeChoice.Selected = themeChoice.Options.Single(o => o.Value == (dark ? "Light" : "Dark"));
            Ui.WaitFor(300);
            var res = Application.Current.Resources;
            var surface = (SolidColorBrush)res[ThemeService.SurfaceKey];
            var chrome = (SolidColorBrush)res[ThemeService.ChromeKey];
            var swatchSurface = item.Swatches.Single(s => s.Theme == BackgroundTheme.Blue).Surface as SolidColorBrush;
            var ok = context.HighContrast
                ? ReferenceEquals(surface, SystemColors.WindowBrush)
                : Argb(surface.Color) == DesignTokens.Get(Token.Surface, !dark, BackgroundTheme.Blue) && Argb(chrome.Color) == DesignTokens.Get(Token.Chrome, !dark, BackgroundTheme.Blue);
            Isolation.Check(ok && settings.Appearance.Background == "blue" && context.ThemeService!.IsDark == !dark
                    && swatchSurface is not null && Argb(swatchSurface.Color) == DesignTokens.Get(Token.Surface, !dark, BackgroundTheme.Blue),
                $"ブルーのまま「テーマ」を{(dark ? "ライト" : "ダーク")}にすると、Tnd.Surface {Describe(surface)}・Tnd.Chrome {Describe(chrome)} はブルーの{(dark ? "ライト" : "ダーク")}の値" +
                $"{(context.HighContrast ? " (ハイコントラストはシステムの色のまま)" : "")}、見本 (ブルーの面) も塗り直し {Describe(swatchSurface)}");
        }
        finally
        {
            themeChoice.Selected = original;
            item.Selected = originalBackground;
            Ui.WaitFor(300);
        }
        Isolation.Check(context.ThemeService!.IsDark == dark && settings.Appearance.Theme == original?.Value,
            $"元の明暗 ({settings.Appearance.Theme}) と背景 ({settings.Appearance.Background}) に戻した");
    }

    private static void CheckArrowKeys(SceneContext context, BackgroundSwatchesItem item, ListBox listBox)
    {
        var focused = new List<ListBoxItem>();
        SettingsWindow.SwatchFocusOverride = focused.Add;
        try
        {
            var themes = BackgroundThemes.All;
            void Press(Key key)
            {
                var target = (ListBoxItem)listBox.ItemContainerGenerator.ContainerFromItem(item.Selected);
                OverlayChecks.RaiseKey(target, context.Window, Keyboard.PreviewKeyDownEvent, key);
                Ui.WaitFor(150);
            }
            void Expect(BackgroundTheme theme, string what)
            {
                var container = listBox.ItemContainerGenerator.ContainerFromItem(item.Selected);
                Isolation.Check(item.Selected.Theme == theme && context.Main.Settings.Appearance.Background == BackgroundThemes.NameOf(theme)
                        && focused.Count > 0 && ReferenceEquals(focused[^1], container),
                    $"{what}: 選択 {item.Selected.Name} (期待 {BackgroundThemes.DisplayName(theme)})、設定 {context.Main.Settings.Appearance.Background}、" +
                    $"フォーカスの依頼 {focused.Count} 回 (最後は選んだ見本 {focused.Count > 0 && ReferenceEquals(focused[^1], container)})");
            }
            item.Selected = item.Swatches.Single(s => s.Theme == themes[4]);
            Ui.WaitFor(150);
            Press(Key.Right);
            Expect(themes[5], $"{BackgroundThemes.DisplayName(themes[4])} (1 行目の末尾) で →: 2 行目の先頭へ");
            Press(Key.Right);
            Expect(themes[6], "→");
            Press(Key.Right);
            Expect(themes[0], "末尾で →: 先頭へ回る");
            Press(Key.Left);
            Expect(themes[6], "先頭で ←: 末尾へ回る");
            Press(Key.Left);
            Press(Key.Left);
            Expect(themes[4], "← ← : 2 行目の先頭から 1 行目の末尾へ");
        }
        finally
        {
            SettingsWindow.SwatchFocusOverride = null;
        }
    }

    private static void CheckApplied(SceneContext context, BackgroundSwatchesItem item, ListBox listBox, BackgroundTheme theme, int writesBefore)
    {
        var tag = BackgroundThemes.NameOf(theme);
        var surface = (SolidColorBrush)Application.Current.Resources[ThemeService.SurfaceKey];
        var expected = context.HighContrast ? ReferenceEquals(surface, SystemColors.WindowBrush)
            : Argb(surface.Color) == DesignTokens.Get(Token.Surface, context.Theme == "dark", theme);
        Isolation.Check(context.Main.Settings.Appearance.Background == tag && context.ThemeService!.Background == theme && expected
                && item.Selected.Theme == theme && ReferenceEquals(listBox.SelectedItem, item.Selected),
            $"「{BackgroundThemes.DisplayName(theme)}」を選ぶと、その場で設定 {context.Main.Settings.Appearance.Background}・ThemeService {context.ThemeService!.Background}・" +
            $"Tnd.Surface {Describe(surface)}{(context.HighContrast ? " (ハイコントラストはシステムの色のまま)" : "")}・列の選択 {item.Selected.Name}");
        Isolation.Check(context.Saver.IsPending || context.Saver.WriteCount > writesBefore,
            $"保存を頼んだ (待ち {context.Saver.IsPending}、書いた回数 {writesBefore} → {context.Saver.WriteCount}。書き込みは差し替えでファイルに書かない)");
    }

    /// <summary>見本ごと: 帯 = Chrome、左 = Base、中 = Surface (いまの明暗の表の値)。選択中だけ輪 = Accent・印・太字。</summary>
    private static void CheckSwatches(BitmapSource bmp, FrameworkElement root, IReadOnlyList<ListBoxItem> containers, BackgroundSwatchesItem item, bool dark,
        double scale, string when)
    {
        Point D(FrameworkElement e, double x, double y)
        {
            var p = Offset(e, root);
            return new Point((p.X + x) * scale, (p.Y + y) * scale);
        }
        var accent = ColorOf(ThemeService.AccentKey);
        for (var i = 0; i < containers.Count; i++)
        {
            var c = containers[i];
            var s = item.Swatches[i];
            var band = Descendants<Border>(c).Single(b => b.Name == "SwatchChrome");
            var left = Descendants<Border>(c).Single(b => b.Name == "SwatchBase");
            var swatch = Descendants<Border>(c).Single(b => b.Name == "Swatch");
            var ring = Descendants<Border>(c).Single(b => b.Name == "Ring");
            var check = Descendants<Border>(c).Single(b => b.Name == "Check");
            var name = Descendants<TextBlock>(c).Single(t => t.Name == "SwatchName");
            var label = $"{when}: 見本「{s.Name}」";
            CheckPixel(bmp, D(band, band.ActualWidth / 2, band.ActualHeight / 2), Opaque(DesignTokens.Get(Token.Chrome, dark, s.Theme)), $"{label}の上の帯 = Chrome");
            CheckPixel(bmp, D(left, left.ActualWidth / 2, left.ActualHeight / 2), Opaque(DesignTokens.Get(Token.Base, dark, s.Theme)), $"{label}の左 = Base");
            CheckPixel(bmp, D(swatch, swatch.ActualWidth - 10, swatch.ActualHeight - 8), Opaque(DesignTokens.Get(Token.Surface, dark, s.Theme)), $"{label}の中 = Surface");
            var selected = ReferenceEquals(s, item.Selected);
            Isolation.Check(c.IsSelected == selected && (check.Visibility == Visibility.Visible) == selected
                    && (name.FontWeight == FontWeights.SemiBold) == selected && name.Text == s.Name && name.Visibility == Visibility.Visible,
                $"{label}: 選択 {selected} (印 {check.Visibility}、名前「{name.Text}」{name.FontWeight})");
            if (selected)
            {
                Isolation.Check(Is(ring.BorderBrush, ThemeService.AccentKey) && ring.BorderThickness == new Thickness(2), $"{label}の輪 = Accent の 2 px");
                CheckPixel(bmp, D(ring, 1, ring.ActualHeight / 2), accent, $"{label}の輪の画素 = Accent");
            }
            else
            {
                Isolation.Check(IsTransparent(ring.BorderBrush), $"{label}の輪は出ない");
            }
        }
    }
}

/// <summary>
/// popup-surfaces (Task U-C): メニュー・ツールチップ・コンボボックスの一覧の背景。どれも別の窓 (Popup) なので開かない (決まり)。
/// アプリのリソースの暗黙のスタイル (<see cref="ThemeService.PopupStyleTypes"/>) が当たり、背景 = Tnd.Surface・枠 = Tnd.Stroke・メニューの項目のホバー = Tnd.Hover
/// のブラシを引いていることをプロパティで主張する。ContextMenu と ToolTip は、開かずに中身だけを並べて画像にして、中の画素 = Surface も見る。
/// 既定とアイリスの 2 つのテーマで、そのテーマに切り替えたあとに作ったメニュー・ツールチップ・コンボボックスが、そのテーマのブラシを引く
/// (開いている途中のメニューの切り替えと、見た目 (影・角丸・実際の表示) は要手動確認)。
/// ハイコントラスト (<c>--high-contrast</c>) では 3 つのスタイルが入っていない (Fluent のまま) ことと、外れると入り直し戻ると外れることを主張する (U-C の修正 X2)。
/// </summary>
internal sealed class PopupSurfacesScene : IScene
{
    public string Name => "popup-surfaces";

    public void Run(SceneContext context)
    {
        var main = context.Main;
        var window = context.Window;
        try
        {
            foreach (var theme in new[] { BackgroundTheme.Default, BackgroundTheme.Iris })
            {
                var tag = BackgroundThemes.NameOf(theme);
                BackgroundChecks.Apply(context, main, window, theme);
                var (menu, open, sub, tip, combo) = Create();
                if (context.HighContrast)
                {
                    CheckHighContrast(context, menu, open, tip, combo, tag);
                }
                else
                {
                    Check(context, menu, open, sub, tip, combo, theme, tag);
                }
            }
        }
        finally
        {
            BackgroundChecks.Restore(context, main, window);
        }
    }

    /// <summary>
    /// 製品と同じく開くたびに作る (MenuBuilder などは右クリックのたびに new ContextMenu)。木につながらないまま描くので、
    /// XAML の読み込みと同じ初期化 (BeginInit / EndInit) で暗黙のスタイルを引かせる。
    /// </summary>
    private static (ContextMenu Menu, MenuItem Open, MenuItem Sub, ToolTip Tip, ComboBox Combo) Create()
    {
        var menu = Init(new ContextMenu());
        var open = Init(new MenuItem { Header = "開く" });
        var sub = Init(new MenuItem { Header = "新規作成" });
        sub.Items.Add(Init(new MenuItem { Header = "フォルダー" }));
        menu.Items.Add(open);
        menu.Items.Add(Init(new MenuItem { Header = "名前の変更", InputGestureText = "F2" }));
        menu.Items.Add(sub);
        var tip = Init(new ToolTip { Content = "20261106_【ABC】見積_最終版.xlsx" });
        var combo = Init(new ComboBox());
        combo.Items.Add("ライト");
        combo.Items.Add("ダーク");
        return (menu, open, sub, tip, combo);
    }

    /// <summary>
    /// U-C の修正 X2: ハイコントラストでは 3 つの暗黙のスタイルを入れない (Fluent のハイコントラストの見た目のまま。項目のホバーも Fluent の色)。
    /// ハイコントラストが外れたら入れ直し、また入ったら外す (ThemeService の判定だけを差し替えて往復する)。
    /// </summary>
    private static void CheckHighContrast(SceneContext context, ContextMenu menu, MenuItem open, ToolTip tip, ComboBox combo, string tag)
    {
        var res = Application.Current.Resources;
        // アプリのリソース自身のキーだけを見る (Contains は Fluent の辞書 (合わせた辞書) の型のスタイルも見つける)
        bool Own(Type t) => res.Keys.Cast<object>().Contains(t);
        var installed = ThemeService.PopupStyleTypes.Where(Own).Select(t => t.Name).ToList();
        Isolation.Check(installed.Count == 0, $"[{tag}] ハイコントラスト: アプリのリソースに暗黙のスタイルが無い (在る: {(installed.Count == 0 ? "なし" : string.Join(", ", installed))})");
        Layout(menu);
        Layout(tip);
        Layout(combo);
        var dropDown = (combo.Template?.FindName("PART_Popup", combo) as Popup)?.Child as Border;
        Isolation.Check(!ReferenceEquals(menu.Background, res[ThemeService.SurfaceKey]) && !ReferenceEquals(tip.Background, res[ThemeService.SurfaceKey])
                && !ReferenceEquals(open.TryFindResource(ThemeService.FluentMenuItemHoverKey), res[ThemeService.HoverKey])
                && (dropDown is null || !ReferenceEquals(dropDown.Background, res[ThemeService.SurfaceKey])),
            $"[{tag}] ハイコントラスト: メニュー ({Describe(menu.Background)})・ツールチップ・コンボボックスの一覧・項目のホバーは Fluent のまま (Tnd のブラシではない)");

        var service = context.ThemeService!;
        var saved = service.IsHighContrast;
        try
        {
            service.IsHighContrast = () => false;
            service.UpdateSurfaces();
            Isolation.Check(ThemeService.PopupStyleTypes.All(Own), $"[{tag}] ハイコントラストが外れると、3 つの暗黙のスタイルが入り直す");
        }
        finally
        {
            service.IsHighContrast = saved;
            service.UpdateSurfaces();
        }
        Isolation.Check(!ThemeService.PopupStyleTypes.Any(Own), $"[{tag}] ハイコントラストに戻ると、また外れる");
    }

    private static void Check(SceneContext context, ContextMenu menu, MenuItem open, MenuItem sub, ToolTip tip, ComboBox combo, BackgroundTheme theme, string tag)
    {
        var res = Application.Current.Resources;
        var surface = res[ThemeService.SurfaceKey];
        var stroke = res[ThemeService.StrokeKey];
        var hover = res[ThemeService.HoverKey];
        var (_, _, surfaceColor) = BackgroundChecks.Colors(context, theme);
        foreach (var type in ThemeService.PopupStyleTypes)
        {
            var style = res[type] as Style;
            Isolation.Check(style is not null && style.TargetType == type && style.BasedOn is { } b && b.TargetType == type && !ReferenceEquals(b, style),
                $"[{tag}] アプリのリソースに {type.Name} の暗黙のスタイル (Fluent の既定のスタイルを元にする: BasedOn {style?.BasedOn?.TargetType.Name})");
        }

        // ---- ContextMenu (コードで new ContextMenu している所と同じ作り方。開かない) ----
        Layout(menu);
        var menuBorder = menu.Template?.FindName("Border", menu) as Border;
        Isolation.Check(ReferenceEquals(menu.Style, res[typeof(ContextMenu)]) && ReferenceEquals(menu.Background, surface) && ReferenceEquals(menu.BorderBrush, stroke)
                && menuBorder is not null && ReferenceEquals(menuBorder.Background, surface) && !menu.IsOpen,
            $"[{tag}] メニュー: 暗黙のスタイル、背景 = Tnd.Surface ({Describe(menu.Background)})、枠 = Tnd.Stroke ({Describe(menu.BorderBrush)})、テンプレートの枠の地も Surface、開いていない");
        Isolation.Check(ReferenceEquals(open.TryFindResource(ThemeService.FluentMenuItemHoverKey), hover)
                && ReferenceEquals(((MenuItem)sub.Items[0]).TryFindResource(ThemeService.FluentMenuItemHoverKey), hover),
            $"[{tag}] メニューの項目のホバー (Fluent の {ThemeService.FluentMenuItemHoverKey}) = Tnd.Hover (サブメニューの項目も)");
        var menuBmp = Render(menu);
        CheckPixel(menuBmp, new Point(menu.ActualWidth / 2, 2), surfaceColor, $"[{tag}] メニューの中 (上の余白) = Surface");
        context.WriteImage(menuBmp, $"{tag}-menu");

        // ---- ToolTip (省略された文字のツールチップ TrimTip も、WPF が ToolTip に包むので同じスタイル) ----
        Layout(tip);
        Isolation.Check(ReferenceEquals(tip.Style, res[typeof(ToolTip)]) && ReferenceEquals(tip.Background, surface) && ReferenceEquals(tip.BorderBrush, stroke) && !tip.IsOpen,
            $"[{tag}] ツールチップ: 背景 = Tnd.Surface ({Describe(tip.Background)})、枠 = Tnd.Stroke、開いていない");
        var tipBmp = Render(tip);
        CheckPixel(tipBmp, new Point(4, 3), surfaceColor, $"[{tag}] ツールチップの中 (左上の余白) = Surface");
        context.WriteImage(tipBmp, $"{tag}-tooltip");

        // ---- ComboBox の一覧 (開かない。テンプレートの一覧の枠が引くブラシ) ----
        Layout(combo);
        var popup = combo.Template?.FindName("PART_Popup", combo) as Popup;
        var dropDown = popup?.Child as Border;
        Isolation.Check(ReferenceEquals(combo.Style, res[typeof(ComboBox)]) && dropDown is not null && ReferenceEquals(dropDown.Background, surface)
                && ReferenceEquals(dropDown.BorderBrush, stroke) && !combo.IsDropDownOpen,
            $"[{tag}] コンボボックスの一覧の枠 ({dropDown?.Name}): 地 = Tnd.Surface ({Describe(dropDown?.Background)})、線 = Tnd.Stroke ({Describe(dropDown?.BorderBrush)})、開いていない");
    }

    private static T Init<T>(T e) where T : FrameworkElement
    {
        e.BeginInit();
        e.EndInit();
        return e;
    }

    private static void Layout(FrameworkElement e)
    {
        e.ApplyTemplate();
        e.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        e.Arrange(new Rect(e.DesiredSize));
        e.UpdateLayout();
    }

    private static RenderTargetBitmap Render(FrameworkElement e)
    {
        var bmp = new RenderTargetBitmap(Math.Max(1, (int)Math.Ceiling(e.ActualWidth)), Math.Max(1, (int)Math.Ceiling(e.ActualHeight)), 96, 96, PixelFormats.Pbgra32);
        bmp.Render(e);
        return bmp;
    }
}
