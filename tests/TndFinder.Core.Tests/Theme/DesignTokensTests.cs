using TndFinder.Core.Theme;

namespace TndFinder.Core.Tests.Theme;

public class DesignTokensTests
{
    /// <summary>
    /// UI 仕様書 (docs/ui/TND_Finder_UI_spec.md、2026-11-13) のカラートークンの表の全トークンのライト / ダークの値 (0xAARRGGBB)。
    /// subtle / stroke / accent-tint / accent-ring / hover は半透明、ほかは不透明 (FF)。タブの区切り線は仕様書の「タブ」の節の 2 色。
    /// 表に無い OnAccent / CloseHover / OnCloseHover は 0.2.0 の裁定 (ui-refresh Task 2 / 3)。値を変えるときは仕様書と同時に直す。
    /// </summary>
    private static readonly (Token Token, uint Light, uint Dark)[] Table =
    {
        (Token.Chrome, 0xFFF3F4F6, 0xFF1B1D21),
        (Token.Base, 0xFFF3F4F6, 0xFF1B1D21),
        (Token.Surface, 0xFFFFFFFF, 0xFF25272C),
        (Token.Subtle, 0x0D101828, 0x0FFFFFFF),
        (Token.Stroke, 0x1C101828, 0x17FFFFFF),
        (Token.Text1, 0xFF1B1D21, 0xFFF2F3F5),
        (Token.Text2, 0xFF4B515B, 0xFFB4B9C2),
        // ライトの text-3 だけは、2026-11-14 に利用者が決めた値 #616772 (仕様書の表は #676D78 のまま。仕様書のファイルは利用者の物なので書き換えない)。ダークは仕様書の #98A0AB
        (Token.Text3, 0xFF616772, 0xFF98A0AB),
        (Token.Accent, 0xFF0F6CBD, 0xFF62AEF7),
        (Token.AccentTint, 0x210F6CBD, 0x3362AEF7),
        (Token.AccentRing, 0x660F6CBD, 0x8062AEF7),
        (Token.Hover, 0x0D000000, 0x12FFFFFF),
        // 仕様書に無いトークン: 欄の中のホバー。2026-11-14 に利用者が決めた (ライトは Hover と同じ、ダークだけ白の α 0x10)
        (Token.FieldHover, 0x0D000000, 0x10FFFFFF),
        (Token.Pin, 0xFFD13438, 0xFFFF6B6B),
        (Token.Lock, 0xFFFFC83D, 0xFFFFD257),
        (Token.LockLine, 0xFF946200, 0xFFFFD257),
        (Token.Folder, 0xFFF2B93B, 0xFFF5C451),
        (Token.Ok, 0xFF107C10, 0xFF5FD068),
        (Token.OnAccent, 0xFFFFFFFF, 0xFF1B1D21),
        (Token.CloseHover, 0xFFC42B1C, 0xFFC42B1C),
        (Token.OnCloseHover, 0xFFFFFFFF, 0xFFFFFFFF),
        (Token.TabSeparator, 0xFFCFD3DA, 0xFF474B54),
    };

    public static IEnumerable<object[]> TableRows() =>
        Table.SelectMany(r => new[] { new object[] { r.Token, false, r.Light }, new object[] { r.Token, true, r.Dark } });

    [Theory]
    [MemberData(nameof(TableRows))]
    public void Values_follow_the_spec_table(Token token, bool dark, uint expected)
    {
        Assert.Equal($"#{expected:X8}", $"#{DesignTokens.Get(token, dark):X8}");
    }

    [Fact]
    public void The_table_lists_every_token_once()
    {
        Assert.Equal(Enum.GetValues<Token>().OrderBy(t => t), Table.Select(r => r.Token).OrderBy(t => t));
    }

    [Fact]
    public void Only_the_blending_tokens_are_translucent()
    {
        // 仕様書の 5 つと、利用者が足した欄の中のホバー (FieldHover)
        var translucent = Enum.GetValues<Token>().Where(t => DesignTokens.Get(t, false) >> 24 != 0xFF || DesignTokens.Get(t, true) >> 24 != 0xFF);
        Assert.Equal(new[] { Token.Subtle, Token.Stroke, Token.AccentTint, Token.AccentRing, Token.Hover, Token.FieldHover }.OrderBy(t => t), translucent.OrderBy(t => t));
    }

    /// <summary>
    /// 仕様書の「相当」の値 (半透明のトークンを既定の surface に重ねた色) と、0.2.0 の HoverOnBase (hover を base に重ねた色) を錨にする。
    /// <paramref name="exact"/> は <see cref="ContrastMath.Over"/> の値 (WPF の描画と同じ丸め方。ハーネスで画素と一致を確かめた)。
    /// 仕様書の値と 1 ずれるのは 4 か所 (どれも各チャンネル 1 以内):
    /// subtle (ダーク) の青 0x39 → 0x38 (44 + 211 × 15/255 = 56.41。仕様書は α を 6 % に丸めて 56.66 → 57 としたと見られる)、
    /// accent-tint (ダーク) #314255 → #324254 と accent-ring (ダーク) #446B92 → #436A92 (乗算済みの前景を先に 8 ビットへ丸めるため。一度に丸めると仕様書の値になる)、
    /// hover を base に重ねた色 (ライト) の青 0xEA → 0xE9 (246 × 242/255 = 233.46。HoverOnBase は 234 だった)。
    /// </summary>
    public static IEnumerable<object[]> Equivalents() => new[]
    {
        new object[] { Token.Subtle, false, Token.Surface, 0xFFF3F3F4u, 0xFFF3F3F4u },
        new object[] { Token.Subtle, true, Token.Surface, 0xFF323439u, 0xFF323438u },
        new object[] { Token.Stroke, false, Token.Surface, 0xFFE5E6E7u, 0xFFE5E6E7u },
        new object[] { Token.Stroke, true, Token.Surface, 0xFF393A3Fu, 0xFF393A3Fu },
        new object[] { Token.AccentTint, false, Token.Surface, 0xFFE0ECF6u, 0xFFE0ECF6u },
        new object[] { Token.AccentTint, true, Token.Surface, 0xFF314255u, 0xFF324254u },
        new object[] { Token.AccentRing, false, Token.Surface, 0xFF9FC4E5u, 0xFF9FC4E5u },
        new object[] { Token.AccentRing, true, Token.Surface, 0xFF446B92u, 0xFF436A92u },
        new object[] { Token.Hover, false, Token.Surface, 0xFFF2F2F2u, 0xFFF2F2F2u },
        new object[] { Token.Hover, true, Token.Surface, 0xFF34363Bu, 0xFF34363Bu },
        new object[] { Token.Hover, false, Token.Base, 0xFFE7E8EAu, 0xFFE7E8E9u },
        new object[] { Token.Hover, true, Token.Base, 0xFF2B2D31u, 0xFF2B2D31u },
    };

    [Theory]
    [MemberData(nameof(Equivalents))]
    public void Translucent_tokens_composite_to_the_spec_equivalents(Token token, bool dark, Token under, uint spec, uint exact)
    {
        var actual = ContrastMath.Over(DesignTokens.Get(token, dark), DesignTokens.Get(under, dark));
        Assert.Equal($"#{exact:X8}", $"#{actual:X8}");
        Assert.True(MaxChannelDifference(actual, spec) <= 1, $"{token} on {under} (dark={dark}) = #{actual:X8}, spec #{spec:X8}");
    }

    private static int MaxChannelDifference(uint a, uint b) =>
        new[] { 16, 8, 0 }.Max(s => Math.Abs((int)((a >> s) & 0xFF) - (int)((b >> s) & 0xFF)));

    public static IEnumerable<object[]> Themes() => new[] { new object[] { false }, new object[] { true } };

    private static uint Opaque(Token token, bool dark) => DesignTokens.Get(token, dark);

    private static uint OnSurface(Token token, bool dark) => ContrastMath.Over(DesignTokens.Get(token, dark), DesignTokens.Get(Token.Surface, dark));

    /// <summary>
    /// 既定のテーマで、文字 (text-1〜3) が実際に乗る面の上で 4.5:1 以上: surface、base、surface の上の subtle (欄、非アクティブなペインの選択)、
    /// surface の上の hover (ホバー中の行・タブ・列見出し)。半透明の面は重ねたあとの色で測る。
    /// </summary>
    [Theory]
    [MemberData(nameof(Themes))]
    public void Text_is_readable_on_every_surface(bool dark)
    {
        var surfaces = new (string Name, uint Color)[]
        {
            ("Surface", Opaque(Token.Surface, dark)),
            ("Base", Opaque(Token.Base, dark)),
            ("Subtle on Surface", OnSurface(Token.Subtle, dark)),
            ("Hover on Surface", OnSurface(Token.Hover, dark)),
        };
        foreach (var text in new[] { Token.Text1, Token.Text2, Token.Text3 })
        {
            foreach (var (name, color) in surfaces)
            {
                var ratio = ContrastMath.Ratio(DesignTokens.Get(text, dark), color);
                Assert.True(ratio >= 4.5, $"{text} on {name} (dark={dark}) = {ratio:F2}");
            }
        }
    }

    [Theory]
    [MemberData(nameof(Themes))]
    public void Text1_and_Text2_are_readable_on_the_selection_tint(bool dark)
    {
        foreach (var text in new[] { Token.Text1, Token.Text2 })
        {
            var ratio = ContrastMath.Ratio(DesignTokens.Get(text, dark), OnSurface(Token.AccentTint, dark));
            Assert.True(ratio >= 4.5, $"{text} on AccentTint on Surface (dark={dark}) = {ratio:F2}");
        }
    }

    private static uint OnBase(Token token, bool dark) => ContrastMath.Over(DesignTokens.Get(token, dark), DesignTokens.Get(Token.Base, dark));

    /// <summary>
    /// サイドバー (Base) の上の半透明: ツリー・お気に入りの行のホバーと、ツリーの選択行 (U-A で初めて Base の上に重なるようになった)。
    /// 乗る文字は text-1 (名前。選択行の沈める項目も 2026-11-14 の利用者の方針で text-1) と text-2 (ホバー中の沈める項目)。
    /// </summary>
    [Theory]
    [MemberData(nameof(Themes))]
    public void Text1_and_Text2_are_readable_on_the_translucent_fills_over_Base(bool dark)
    {
        foreach (var fill in new[] { Token.Hover, Token.AccentTint })
        {
            foreach (var text in new[] { Token.Text1, Token.Text2 })
            {
                var ratio = ContrastMath.Ratio(DesignTokens.Get(text, dark), OnBase(fill, dark));
                Assert.True(ratio >= 4.5, $"{text} on {fill} on Base (dark={dark}) = {ratio:F2}");
            }
        }
    }

    [Theory]
    [MemberData(nameof(Themes))]
    public void OnAccent_is_readable_on_Accent(bool dark)
    {
        var ratio = ContrastMath.Ratio(DesignTokens.Get(Token.OnAccent, dark), DesignTokens.Get(Token.Accent, dark));
        Assert.True(ratio >= 4.5, $"OnAccent on Accent (dark={dark}) = {ratio:F2}");
    }

    [Theory]
    [MemberData(nameof(Themes))]
    public void OnCloseHover_is_readable_on_CloseHover(bool dark)
    {
        var ratio = ContrastMath.Ratio(DesignTokens.Get(Token.OnCloseHover, dark), DesignTokens.Get(Token.CloseHover, dark));
        Assert.True(ratio >= 4.5, $"OnCloseHover on CloseHover (dark={dark}) = {ratio:F2}");
    }

    // ---- 背景の色のテーマ (Task U-C) × ライト / ダーク の文字のコントラスト ----

    /// <summary>
    /// 文字が乗る地 (半透明は下の面に 1 回重ねた色)。<c>Used</c> は 2026-11-14 の利用者の方針のあとで実際にその地に乗る文字 (表は 3 つとも計算して報告に出す。主張は乗る文字だけ。
    /// 方針 4: 4.5:1 は文字に当てる。印と線は <see cref="IconGrounds"/> で 3:1):
    /// chrome = タイトルバーの行 (アクティブの印・アプリ名 text-1、非アクティブ・非選択の親タブ text-2。方針 5: text-3 は使わない)、hover/chrome = 親タブ・操作ボタンのホバー、
    /// base = サイドバー (沈める行の名前 text-3)・ステータスバー・お気に入りが空の案内、surface = ツールバー・ペイン (沈める項目 text-3・空の案内・列見出し)、
    /// subtle/surface = パンくず欄 (クラム text-2・末尾 text-1)・絞り込み欄と「他 N ▾」の一覧の絞り込み (方針 3 と答え 2 でプレースホルダーと Ctrl+E は text-2)・
    /// 非アクティブなペインの選択 (方針 2 で沈める文字も text-1)、
    /// hover/surface = ホバー中の行 (方針 2 で沈める文字は text-2)・列見出しのホバー (答え 1)・切断中のタブとドライブのボタンのホバー (答え 3) で、どれも text-2。
    /// text-3 の文字が乗るのは base と surface だけ (2026-11-14 の答えのあと。印として乗る text-3 は <see cref="IconGrounds"/>)、
    /// hover/base = ツリー・お気に入りの行のホバー (方針 2 で沈める文字は text-2)、accent-tint/surface = 選択行・選択タブ (沈める文字は text-1、日時などは text-2)、
    /// accent-tint/base = ツリーの選択行 (名前は text-1 だけ)。
    /// ツリー・お気に入りの「切断中」の名前 (最終レビュー C の 4) も同じ規則で、base の上 text-3・ホバー text-2・選択 text-1 (前は Fluent の無効の色で、表に無かった)。
    /// </summary>
    private static readonly (string Name, Func<bool, BackgroundTheme, uint> Color, Token[] Used)[] Grounds =
    {
        ("chrome", (d, t) => DesignTokens.Get(Token.Chrome, d, t), new[] { Token.Text1, Token.Text2 }),
        ("base", (d, t) => DesignTokens.Get(Token.Base, d, t), new[] { Token.Text1, Token.Text2, Token.Text3 }),
        ("surface", (d, t) => DesignTokens.Get(Token.Surface, d, t), new[] { Token.Text1, Token.Text2, Token.Text3 }),
        ("subtle/surface", (d, t) => Over(Token.Subtle, Token.Surface, d, t), new[] { Token.Text1, Token.Text2 }),
        ("hover/surface", (d, t) => Over(Token.Hover, Token.Surface, d, t), new[] { Token.Text1, Token.Text2 }),
        ("hover/base", (d, t) => Over(Token.Hover, Token.Base, d, t), new[] { Token.Text1, Token.Text2 }),
        ("hover/chrome", (d, t) => Over(Token.Hover, Token.Chrome, d, t), new[] { Token.Text1, Token.Text2 }),
        ("accent-tint/surface", (d, t) => Over(Token.AccentTint, Token.Surface, d, t), new[] { Token.Text1, Token.Text2 }),
        ("accent-tint/base", (d, t) => Over(Token.AccentTint, Token.Base, d, t), new[] { Token.Text1 }),
        // 欄の中のボタン (クラムの文字 text-2・パンくずの末尾 text-1・消去の × text-2) のホバー: surface の上の subtle の上に FieldHover がもう 1 枚重なる (U-C の修正 X1)
        ("field-hover/subtle/surface", (d, t) => ContrastMath.Over(DesignTokens.Get(Token.FieldHover, d, t), Over(Token.Subtle, Token.Surface, d, t)),
            new[] { Token.Text1, Token.Text2 }),
    };

    private static uint Over(Token fill, Token under, bool dark, BackgroundTheme theme) =>
        ContrastMath.Over(DesignTokens.Get(fill, dark, theme), DesignTokens.Get(under, dark, theme));

    private static double ThemeRatio(Token text, string ground, bool dark, BackgroundTheme theme) =>
        ContrastMath.Ratio(DesignTokens.Get(text, dark, theme), Grounds.Single(g => g.Name == ground).Color(dark, theme));

    /// <summary>
    /// 4.5:1 に届かない組 (実際に文字が乗る組だけ) と、その下限 (計算した値を小数 2 桁で切り捨て)。ここに無い組は 4.5 以上を主張する。
    /// 仕様の値どうしの食い違い。利用者に確認中 (仕様書は「text-3 を含めて 4.5:1 以上」と「どのテーマでも文字色を変えない・入力欄は面になじむ」の
    /// 両方を求めるが、仕様の値のままでは両立しない。色は変えず、今の値を下限にして悪くならないことだけを主張する)。
    /// ライトの base の上の hover の text-3 (前は 4.16〜4.33) は、2026-11-14 の利用者の方針 1 (ライトの text-3 = #616772) で全テーマ 4.5 以上になったので外した。
    /// ダークの subtle / hover の上の text-3 (12 組、3.94〜4.31) は、2026-11-14 の利用者の答え 1〜3 (その場所の文字を text-2 にする) で乗らなくなったので外した。
    /// </summary>
    private static readonly Dictionary<(BackgroundTheme Theme, bool Dark, string Ground, Token Text), double> BelowFloors = new()
    {
        // (空。ダークの欄の中のホバーの text-2 (シーフォーム 4.44・グリーン 4.46・イエローゴールド 4.47) は、2026-11-14 の利用者の答え 4 (欄の中のホバーをダークだけ白の α 0x10 に淡くする) で
        // 4.5 以上になったので外した)
    };

    /// <summary>
    /// 方針 4 (2026-11-14 の利用者): 印 (アイコン) は 3:1。印ごとに、乗る地 (半透明は重ねた色)。ロックの塗り (Lock) は輪郭 (LockLine) と組なので輪郭で見る。
    /// text-3 の印 = ツリーの開閉の山形・パンくずの区切り・絞り込み欄の漏斗・接続の丸の輪郭。
    /// 対象外 (2026-11-14 に利用者が決めた「アイコンと線は対象外でよい」。主張しない。値は記録だけ。全テーマ・明暗の最小):
    /// フォルダーの黄色 (Folder) base 1.59 / surface 1.74 / base の上の hover 1.42 / surface の上の hover 1.55 / base の上の選択 1.33 / surface の上の選択 1.45、
    /// ペインのタブの区切り線 (TabSeparator) surface 1.46、罫線 (Stroke) chrome 1.23 / base 1.24 / surface 1.24、
    /// キーボードのフォーカスの輪 (AccentRing) ライト surface 1.81 / base 1.77 / hover の上 1.71〜1.76、ダーク surface 2.47 / base 2.64 / hover の上 2.19〜2.38。
    /// </summary>
    private static readonly (Token Icon, string[] Grounds)[] IconGrounds =
    {
        (Token.Accent, new[] { "surface", "accent-tint/surface", "accent-tint/base" }),
        (Token.Pin, new[] { "surface", "subtle/surface", "hover/surface", "accent-tint/surface" }),
        (Token.LockLine, new[] { "surface", "subtle/surface", "hover/surface", "accent-tint/surface" }),
        (Token.Ok, new[] { "base", "surface" }),
        (Token.Text3, new[] { "base", "surface", "subtle/surface", "hover/base", "accent-tint/base" }),
    };

    /// <summary>3:1 に届かない印の下限 (空。対象外の 4 つは上のコメントに値だけを記録し、表から外した)。</summary>
    private static readonly Dictionary<(Token Icon, string Ground), double> IconFloors = new();

    private static double IconRatio(Token icon, string ground, bool dark, BackgroundTheme theme)
    {
        var under = Grounds.Single(g => g.Name == ground).Color(dark, theme);
        return ContrastMath.Ratio(ContrastMath.Over(DesignTokens.Get(icon, dark, theme), under), under);
    }

    [Fact]
    public void Icons_and_lines_are_at_least_3_or_their_floor()
    {
        var failures = new List<string>();
        foreach (var (icon, grounds) in IconGrounds)
        {
            foreach (var ground in grounds)
            {
                var floor = IconFloors.TryGetValue((icon, ground), out var f) ? f : 3.0;
                var min = BackgroundThemes.All.SelectMany(t => new[] { false, true }.Select(d => IconRatio(icon, ground, d, t))).Min();
                if (min < floor || (floor < 3.0 && (min >= 3.0 || min - floor >= 0.01)))
                {
                    failures.Add($"{icon} on {ground}: min {min:F3}, floor {floor:F2}");
                }
            }
        }
        Assert.True(failures.Count == 0, string.Join(", ", failures));
    }

    /// <summary>
    /// 欄の中のボタンのホバー (FieldHover): ライトは Hover と同じ値、ダークだけ白の α 0x10 (Hover は 0x12)。2026-11-14 に利用者が決めた
    /// (仕様書に無いトークン。「欄の中のホバーを淡くして」)。これでダークの全テーマで、欄の中のホバーの上の text-2 が 4.5 以上になる。
    /// </summary>
    [Fact]
    public void Field_hover_is_the_hover_in_light_and_lighter_in_dark()
    {
        Assert.Equal($"#{DesignTokens.Get(Token.Hover, false):X8}", $"#{DesignTokens.Get(Token.FieldHover, false):X8}");
        Assert.Equal("#10FFFFFF", $"#{DesignTokens.Get(Token.FieldHover, true):X8}");
        foreach (var theme in BackgroundThemes.All)
        {
            var ratio = ThemeRatio(Token.Text2, "field-hover/subtle/surface", true, theme);
            Assert.True(ratio >= 4.5, $"{theme} dark: text-2 on the field hover = {ratio:F3}");
        }
    }

    public static IEnumerable<object[]> ThemeModes() =>
        BackgroundThemes.All.SelectMany(t => new[] { new object[] { t, false }, new object[] { t, true } });

    [Theory]
    [MemberData(nameof(ThemeModes))]
    public void Text_on_every_ground_of_every_theme_is_at_least_4_5_or_its_floor(BackgroundTheme theme, bool dark)
    {
        var failures = new List<string>();
        foreach (var (name, _, used) in Grounds)
        {
            foreach (var text in used)
            {
                var ratio = ThemeRatio(text, name, dark, theme);
                var floor = BelowFloors.TryGetValue((theme, dark, name, text), out var f) ? f : 4.5;
                if (ratio < floor)
                {
                    failures.Add($"{text} on {name} = {ratio:F2} (floor {floor:F2})");
                }
            }
        }
        Assert.True(failures.Count == 0, $"{theme} (dark={dark}): " + string.Join(", ", failures));
    }

    /// <summary>
    /// 全部の組 (乗らない文字も含む) の表を出力に書く (報告用。<c>dotnet test --filter Contrast_matrix --logger "console;verbosity=detailed"</c>)。
    /// 主張は 1 つだけ: どの組も比が 1 以上 (計算が通ること)。
    /// </summary>
    [Fact]
    public void Contrast_matrix_is_printed()
    {
        var lines = new List<string> { "theme\tmode\tground\ttext-1\ttext-2\ttext-3" };
        foreach (var dark in new[] { false, true })
        {
            foreach (var theme in BackgroundThemes.All)
            {
                foreach (var (name, _, used) in Grounds)
                {
                    var cells = new[] { Token.Text1, Token.Text2, Token.Text3 }.Select(t =>
                    {
                        var r = ThemeRatio(t, name, dark, theme);
                        Assert.True(r >= 1);
                        return used.Contains(t) ? $"{r:F2}" : $"({r:F2})";
                    });
                    lines.Add($"{theme}\t{(dark ? "dark" : "light")}\t{name}\t{string.Join("\t", cells)}");
                }
            }
        }
        _output.WriteLine(string.Join("\n", lines));
    }

    private readonly Xunit.Abstractions.ITestOutputHelper _output;

    public DesignTokensTests(Xunit.Abstractions.ITestOutputHelper output) => _output = output;

    [Fact]
    public void Every_floor_is_really_below_4_5_and_close_to_the_measured_value()
    {
        // 下限の表が古くならないように: 載っている組は今も 4.5 未満で、計算した値との差は 0.01 未満 (色を直して 4.5 に届いたら表から外す)
        foreach (var ((theme, dark, ground, text), floor) in BelowFloors)
        {
            var ratio = ThemeRatio(text, ground, dark, theme);
            Assert.True(ratio < 4.5 && ratio - floor is >= 0 and < 0.01, $"{theme} dark={dark} {text} on {ground} = {ratio:F3}, floor {floor:F2}");
        }
    }
}
