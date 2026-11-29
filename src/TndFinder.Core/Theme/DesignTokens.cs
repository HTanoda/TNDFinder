namespace TndFinder.Core.Theme;

/// <summary>
/// 配色トークン (UI 仕様書 docs/ui/TND_Finder_UI_spec.md の「カラートークン」。0.2.0 の設計書 4 章の表を 2026-11-13 の仕様書で置き換えた)。
/// 色の定義はここ 1 か所だけで、App の ThemeService がブラシにして <c>Tnd.&lt;名前&gt;</c> のキーで配る。
/// </summary>
public enum Token
{
    /// <summary>タイトルバー (親タブの行)。背景の色のテーマで変わる (既定のテーマでは Base と同じ値)。</summary>
    Chrome,

    /// <summary>サイドバー、ペインの間、ステータスバー。</summary>
    Base,

    /// <summary>ツールバー、選択中の親タブ、ペイン。</summary>
    Surface,

    /// <summary>パンくず欄、絞り込み欄、非アクティブなペインの選択タブ (半透明)。</summary>
    Subtle,

    /// <summary>罫線、ペインの枠、ドライブのボタンの枠 (半透明)。</summary>
    Stroke,

    /// <summary>ファイル名、選択中のタブ。</summary>
    Text1,

    /// <summary>更新日時、種類、サイズ、非選択のタブ。</summary>
    Text2,

    /// <summary>列見出し、プレースホルダー、沈める項目の名前。</summary>
    Text3,

    /// <summary>アクティブなペインの枠、選択行の縦棒、選択タブ。</summary>
    Accent,

    /// <summary>選択タブ・選択行の背景 (半透明。accent の 13 % / 20 %)。</summary>
    AccentTint,

    /// <summary>選択タブの内側の 1 px の枠 (半透明。accent の 40 % / 50 %)。</summary>
    AccentRing,

    /// <summary>ホバーの背景 (半透明。黒 5 % / 白 7 %。どの面の上でも同じブラシ)。</summary>
    Hover,

    /// <summary>
    /// 欄 (パンくず欄・絞り込み欄。Surface の上の Subtle) の中のボタン (クラム・畳みのボタン・消去の ×) のホバーの背景 (半透明)。仕様書には無いトークン:
    /// ライトは Hover と同じ (黒 5 %)、ダークだけ白 6 % (#10FFFFFF。Hover は 7 %)。2026-11-14 に利用者が決めた (「欄の中のホバーを淡くして」。
    /// ダークの色付きのテーマで、欄の中のホバーの上の text-2 を 4.5:1 に届かせるため)。
    /// </summary>
    FieldHover,

    /// <summary>ピン留めの印。</summary>
    Pin,

    /// <summary>ロックの印の塗り。</summary>
    Lock,

    /// <summary>ロックの印の輪郭 (ライトだけ濃い琥珀色)。</summary>
    LockLine,

    /// <summary>自前で描くフォルダーの印。</summary>
    Folder,

    /// <summary>接続中のドット。</summary>
    Ok,

    /// <summary>Accent の塗りの上の文字。</summary>
    OnAccent,

    /// <summary>タイトルバーの閉じるボタンのホバーの背景 (Windows の決まりの赤。ライト / ダーク共通)。</summary>
    CloseHover,

    /// <summary>CloseHover の上の印 (×)。</summary>
    OnCloseHover,

    /// <summary>ペインのタブの間の短い縦線 (仕様書の「タブ」の節。不透明の 2 色)。</summary>
    TabSeparator,
}

public static class DesignTokens
{
    // ---- タブのドラッグの数値 (0.2.3 Part C、設計書 2026-11-16 の 5.3。色ではないので Token の表には入れない) ----

    /// <summary>ドラッグ中に薄くするほかのタブの中身 (名前とアイコン) の不透明度。動かしている間だけの状態なので 4.5:1 の決まりの対象外 (設計書 9 章の 10)。</summary>
    public const double DragDimOpacity = 0.5;

    /// <summary>一覧の沈める項目 (隠し属性、名前が <c>~$</c> で始まる) と、切り取った項目 (N01) のアイコンの不透明度。一覧の 4 つの型紙が引く。</summary>
    public const double FadedIconOpacity = 0.5;

    /// <summary>持ち上げた写しの拡大の倍率 (Windows の「アニメーション効果」がオフなら拡大しない)。</summary>
    public const double DragLiftScale = 1.03;

    /// <summary>離したあとに写しが落ちる先 (取りやめなら元の場所) へ動く時間 (ms。行き過ぎなし)。</summary>
    public const int DragSettleMs = 180;

    /// <summary>タブの帯の上下に、帯の上として扱う幅 (DIP。Task 12・13 が使う)。</summary>
    public const double DragBandMargin = 24;

    /// <summary>写しの影のぼかしの半径 (DIP)。影の色は既定のまま (色を足さない。設計書 5.3)。</summary>
    public const double DragShadowBlur = 8;

    /// <summary>写しの影のずれ (DIP)。</summary>
    public const double DragShadowDepth = 2;

    /// <summary>写しの影の不透明度。</summary>
    public const double DragShadowOpacity = 0.22;

    /// <summary>写しの影の向き (度。270 = 真下)。</summary>
    public const double DragShadowDirection = 270;

    /// <summary>
    /// トークンの色 (0xAARRGGBB)。不透明のトークンは AA = FF。subtle / stroke / accent-tint / accent-ring / hover は半透明で、下の面の色に重ねて見える
    /// (背景の色のテーマで面の色が変わってもなじむように。仕様書「必ず半透明のブラシで定義」)。重ねた色は <see cref="ContrastMath.Over"/> で求める。
    /// </summary>
    public static uint Get(Token token, bool dark) => token switch
    {
        Token.Chrome => dark ? 0xFF1B1D21u : 0xFFF3F4F6u,
        Token.Base => dark ? 0xFF1B1D21u : 0xFFF3F4F6u,
        Token.Surface => dark ? 0xFF25272Cu : 0xFFFFFFFFu,
        Token.Subtle => dark ? 0x0FFFFFFFu : 0x0D101828u,
        Token.Stroke => dark ? 0x17FFFFFFu : 0x1C101828u,
        Token.Text1 => dark ? 0xFFF2F3F5u : 0xFF1B1D21u,
        Token.Text2 => dark ? 0xFFB4B9C2u : 0xFF4B515Bu,
        // ライトは 2026-11-14 に利用者が決めた #616772 (仕様書の表は #676D78。ライトのテーマのホバーの上で 4.5:1 に届かせるため)。ダークは仕様書の値
        Token.Text3 => dark ? 0xFF98A0ABu : 0xFF616772u,
        Token.Accent => dark ? 0xFF62AEF7u : 0xFF0F6CBDu,
        Token.AccentTint => dark ? 0x3362AEF7u : 0x210F6CBDu,
        Token.AccentRing => dark ? 0x8062AEF7u : 0x660F6CBDu,
        Token.Hover => dark ? 0x12FFFFFFu : 0x0D000000u,
        Token.FieldHover => dark ? 0x10FFFFFFu : 0x0D000000u,
        Token.Pin => dark ? 0xFFFF6B6Bu : 0xFFD13438u,
        Token.Lock => dark ? 0xFFFFD257u : 0xFFFFC83Du,
        Token.LockLine => dark ? 0xFFFFD257u : 0xFF946200u,
        Token.Folder => dark ? 0xFFF5C451u : 0xFFF2B93Bu,
        Token.Ok => dark ? 0xFF5FD068u : 0xFF107C10u,
        Token.OnAccent => dark ? 0xFF1B1D21u : 0xFFFFFFFFu,
        Token.CloseHover => 0xFFC42B1Cu,
        Token.OnCloseHover => 0xFFFFFFFFu,
        Token.TabSeparator => dark ? 0xFF474B54u : 0xFFCFD3DAu,
        _ => throw new ArgumentOutOfRangeException(nameof(token), token, null),
    };

    /// <summary>
    /// 背景の色のテーマ <paramref name="theme"/> でのトークンの色 (仕様書「テーマカラー（背景の色）」の 2 つの表)。テーマで変わるのは Chrome / Base / Surface の 3 つだけで、
    /// ほかは <see cref="Get(Token, bool)"/> と同じ (accent・文字・状態の色はどのテーマでも同じ。半透明のトークンは下の面に重なって、そのままなじむ)。
    /// </summary>
    public static uint Get(Token token, bool dark, BackgroundTheme theme)
    {
        if (theme == BackgroundTheme.Default || token is not (Token.Chrome or Token.Base or Token.Surface))
        {
            return Get(token, dark);
        }
        var (chrome, baseColor, surface) = Surfaces(theme, dark);
        return 0xFF000000u | (token == Token.Chrome ? chrome : token == Token.Base ? baseColor : surface);
    }

    /// <summary>既定以外のテーマの (chrome, base, surface) (0xRRGGBB)。</summary>
    private static (uint Chrome, uint Base, uint Surface) Surfaces(BackgroundTheme theme, bool dark) => (theme, dark) switch
    {
        (BackgroundTheme.Blue, false) => (0xCFE0F5, 0xEDF3FB, 0xFBFDFF),
        (BackgroundTheme.Seafoam, false) => (0xC9E8E6, 0xECF7F6, 0xFAFEFD),
        (BackgroundTheme.Green, false) => (0xD3E8D2, 0xEFF7EE, 0xFBFEFB),
        (BackgroundTheme.Iris, false) => (0xDEDAF3, 0xF3F1FB, 0xFDFCFF),
        (BackgroundTheme.Rose, false) => (0xF6D3E0, 0xFCEFF4, 0xFFFCFD),
        (BackgroundTheme.Gold, false) => (0xF5E6B8, 0xFDF7E6, 0xFFFEF9),
        (BackgroundTheme.Blue, true) => (0x14233C, 0x1B2536, 0x243044),
        (BackgroundTheme.Seafoam, true) => (0x11302F, 0x18292A, 0x213535),
        (BackgroundTheme.Green, true) => (0x17301B, 0x1B2A1E, 0x243527),
        (BackgroundTheme.Iris, true) => (0x25224A, 0x23223A, 0x2D2C47),
        (BackgroundTheme.Rose, true) => (0x3D1B2C, 0x2E1F28, 0x3A2833),
        (BackgroundTheme.Gold, true) => (0x352C12, 0x2B2618, 0x363022),
        _ => throw new ArgumentOutOfRangeException(nameof(theme), theme, null),
    };
}
