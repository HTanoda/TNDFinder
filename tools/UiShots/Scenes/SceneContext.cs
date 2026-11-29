using TndFinder.App;
using TndFinder.App.ViewModels;

namespace UiShots.Scenes;

/// <summary>場面に渡すもの: 窓、ViewModel、確認用のフォルダー、テーマの名前、画像の書き出し。</summary>
internal sealed class SceneContext
{
    private readonly Session _session;
    private readonly string _outDir;

    public SceneContext(Session session, Fixture fixture, string theme, string outDir, string sceneName, bool highContrast = false,
        TndFinder.App.Services.ThemeService? themeService = null)
    {
        ThemeService = themeService;
        HighContrast = highContrast;
        _session = session;
        Fixture = fixture;
        Theme = theme;
        _outDir = outDir;
        SceneName = sceneName;
    }

    public MainWindow Window => _session.Window;

    /// <summary>
    /// ハーネスのテーマの道 (Program が作った 1 つ。背景の色を切り替える場面が <see cref="TndFinder.App.Services.SettingsApplier"/> に渡す)。
    /// 切り替えた場面は、終わる前に既定へ戻す (後の場面は既定の色を前提にしている)。
    /// </summary>
    public TndFinder.App.Services.ThemeService? ThemeService { get; }

    /// <summary>この場面の中で別の名前の画像を書く (ほかの場面を、背景の色を変えた状態で走らせるとき)。</summary>
    public SceneContext Named(string sceneName) => new(_session, Fixture, Theme, _outDir, sceneName, HighContrast, ThemeService);

    /// <summary>この窓の設定の保存の口 (書き込みは差し替えてあり、ファイルに書かない)。設定画面を作る場面が使う。</summary>
    public TndFinder.App.Services.SettingsSaver Saver => _session.Saver;

    /// <summary>
    /// 同じテーマ・同じ確認用のフォルダーで、設定の違う窓をもう 1 つ画面外に開く (窓を作るときに読む設定の確認用。使ったら Dispose する)。
    /// 隔離の主張が落ちたら null。
    /// </summary>
    public Session? OpenSession(bool customTitleBar) => Session.Open(Fixture, _session.Log, Theme, customTitleBar);

    public MainViewModel Main => _session.Main;

    /// <summary>この窓の記録の書き先 (今回の一時フォルダーの中)。</summary>
    public TndFinder.Core.Logging.AppLog Log => _session.Log;

    public Fixture Fixture { get; }

    /// <summary>"light" / "dark"。</summary>
    public string Theme { get; }

    public string SceneName { get; }

    /// <summary>画像を書くフォルダー (<c>--out</c>)。計測の場面が、1 回ごとの値の CSV もここに書く。</summary>
    public string OutDir => _outDir;

    /// <summary>--high-contrast で撮っているか (画像の名前の末尾に <c>-hc</c> が付く)。</summary>
    public bool HighContrast { get; }

    /// <summary>
    /// 窓の中身を <c>&lt;場面&gt;[-&lt;part&gt;]-&lt;テーマ&gt;.png</c> に書く。書く直前に窓が画面外にあることを確かめ直す (落ちたら書かずに false)。
    /// </summary>
    public bool Shoot(string? part = null) => Shoot(Window, part);

    /// <summary>
    /// 窓の中身の一部 (DIP の矩形) を <paramref name="zoom"/> 倍で <c>&lt;場面&gt;-&lt;part&gt;-&lt;テーマ&gt;.png</c> に書く (小さな部品を目で確かめる用)。
    /// 書く前に窓が画面外にあることを確かめ直す。
    /// </summary>
    public bool ShootRegion(System.Windows.Rect region, double zoom, string part)
    {
        var theme = HighContrast ? Theme + "-hc" : Theme;
        var name = $"{SceneName}-{part}-{theme}.png";
        if (!Isolation.CheckOffScreen(Window, name + " を書く前"))
        {
            return false;
        }
        Ui.Pump();
        var bmp = Ui.RenderWindowContent(Window, zoom);
        var rect = new System.Windows.Int32Rect((int)Math.Round(region.X * zoom), (int)Math.Round(region.Y * zoom),
            (int)Math.Round(region.Width * zoom), (int)Math.Round(region.Height * zoom));
        var crop = new System.Windows.Media.Imaging.CroppedBitmap(bmp, rect);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(crop));
        using var fs = File.Create(Path.Combine(_outDir, name));
        enc.Save(fs);
        Console.WriteLine($"  shot  {name} ({rect.Width}x{rect.Height})");
        return true;
    }

    /// <summary>
    /// 窓に入っていない要素を画像にしたもの (確認のダイアログの中身。<see cref="ConfirmChecks"/>) を <c>&lt;場面&gt;[-&lt;part&gt;]-&lt;テーマ&gt;.png</c> に書く。
    /// </summary>
    public void WriteImage(System.Windows.Media.Imaging.BitmapSource bmp, string? part = null)
    {
        var theme = HighContrast ? Theme + "-hc" : Theme;
        var name = part is null ? $"{SceneName}-{theme}.png" : $"{SceneName}-{part}-{theme}.png";
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var fs = File.Create(Path.Combine(_outDir, name));
        enc.Save(fs);
        Console.WriteLine($"  shot  {name} ({bmp.PixelWidth}x{bmp.PixelHeight})");
    }

    /// <summary><see cref="Shoot(string?)"/> の、別の窓 (<see cref="OpenSession"/> で開いた窓) 版。</summary>
    public bool Shoot(System.Windows.Window window, string? part = null)
    {
        var theme = HighContrast ? Theme + "-hc" : Theme;
        var name = part is null ? $"{SceneName}-{theme}.png" : $"{SceneName}-{part}-{theme}.png";
        if (!Isolation.CheckOffScreen(window, name + " を書く前"))
        {
            return false;
        }
        Ui.Pump();
        var (w, h) = Ui.SaveWindowContent(window, Path.Combine(_outDir, name));
        Console.WriteLine($"  shot  {name} ({w}x{h})");
        return true;
    }
}
