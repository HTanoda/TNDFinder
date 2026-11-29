using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using TndFinder.Core.Logging;
using TndFinder.Core.Theme;

namespace TndFinder.App.Services;

/// <summary>
/// テーマ (System / Light / Dark) を <see cref="Application.ThemeMode"/> に反映し、配色トークン (<see cref="Token"/>、値は Core の
/// <see cref="DesignTokens"/> の 1 か所だけ) を凍結したブラシにして <c>app.Resources</c> の <c>Tnd.&lt;トークン名&gt;</c> (<c>Tnd.Base</c>、<c>Tnd.Text1</c> …) に入れる。
/// XAML と C# は色を直書きせず、このキーを <c>DynamicResource</c> で引く。アクセント色は固定 (Windows のアクセント色は使わない)。
/// 暗いかどうかは、Fluent が適用した <c>SolidBackgroundFillColorBaseBrush</c> の明るさで判断する (System のときも Fluent が選んだ結果に従う)。
/// ハイコントラストのときは固定の色を使わず、各トークンのキーにシステムの色のブラシを入れる (<see cref="HighContrastBrush"/>)。
/// 入力の誤り (<see cref="ErrorBrushKey"/>) と警告 (再接続中のドット) は Fluent の色のまま。
/// </summary>
public sealed class ThemeService : IDisposable
{
    /// <summary>トークンのリソースキー: <c>"Tnd." + トークン名</c>。</summary>
    public static string KeyOf(Token token) => KeyPrefix + token;

    private const string KeyPrefix = "Tnd.";

    public const string ChromeKey = KeyPrefix + nameof(Token.Chrome);
    public const string BaseKey = KeyPrefix + nameof(Token.Base);
    public const string SurfaceKey = KeyPrefix + nameof(Token.Surface);
    public const string SubtleKey = KeyPrefix + nameof(Token.Subtle);
    public const string StrokeKey = KeyPrefix + nameof(Token.Stroke);
    public const string Text1Key = KeyPrefix + nameof(Token.Text1);
    public const string Text2Key = KeyPrefix + nameof(Token.Text2);
    public const string Text3Key = KeyPrefix + nameof(Token.Text3);
    public const string AccentKey = KeyPrefix + nameof(Token.Accent);
    public const string AccentTintKey = KeyPrefix + nameof(Token.AccentTint);
    public const string AccentRingKey = KeyPrefix + nameof(Token.AccentRing);
    public const string HoverKey = KeyPrefix + nameof(Token.Hover);
    public const string PinKey = KeyPrefix + nameof(Token.Pin);
    public const string LockKey = KeyPrefix + nameof(Token.Lock);
    public const string LockLineKey = KeyPrefix + nameof(Token.LockLine);
    public const string FolderKey = KeyPrefix + nameof(Token.Folder);
    public const string OkKey = KeyPrefix + nameof(Token.Ok);
    public const string OnAccentKey = KeyPrefix + nameof(Token.OnAccent);
    public const string CloseHoverKey = KeyPrefix + nameof(Token.CloseHover);
    public const string OnCloseHoverKey = KeyPrefix + nameof(Token.OnCloseHover);
    public const string TabSeparatorKey = KeyPrefix + nameof(Token.TabSeparator);

    /// <summary>入力の誤り (アドレスの赤枠)。Fluent の Critical、無ければ赤。</summary>
    public const string ErrorBrushKey = "Tnd.ErrorBrush";

    /// <summary>
    /// アクティブなグループのタブの下の線。ふだんは透明 (選択中のタブは面の色でツールバーの行とつながるので線は要らない)。
    /// ハイコントラストでは帯・面・ツールバーがシステムの色になり、つながりで見分けられないことがあるので、システムの強調色 (Highlight) の線を出す。
    /// </summary>
    public const string ActiveGroupMarkBrushKey = "Tnd.ActiveGroupMarkBrush";

    /// <summary>
    /// 非アクティブなペインの選択の 1 px の枠 (ui-refresh Task 5 の選択タブ、Task 7 の一覧の選択行)。ふだんは透明 (選択は Subtle の背景で示す)。
    /// ハイコントラストでは Subtle も Window になり背景で見分けられないので、WindowText の枠を出す (アクティブなペインの選択は AccentRing / Highlight)。
    /// </summary>
    public const string InactiveSelectionRingKey = "Tnd.InactiveSelectionRing";

    /// <summary>
    /// アドレス行の 2 つの欄 (パンくず欄・絞り込み欄) の 1 px の枠 (ui-refresh Task 6)。ふだんは透明 (欄は Subtle の背景で示す)。
    /// ハイコントラストでは Subtle も Window になり背景で見分けられないので、WindowText の枠を出す。
    /// </summary>
    public const string FieldBorderKey = "Tnd.FieldBorder";

    /// <summary>
    /// 2 つの欄の中 (クラム・畳みのボタン・消去の ×) のホバーの背景 = トークン <see cref="Token.FieldHover"/> のブラシ (ほかのトークンと同じく <see cref="UpdateSurfaces"/> が張る。
    /// 半透明で、欄の Subtle の上にもう 1 回重なる)。ライトは Hover と同じ、ダークだけ白 6 % (Hover は 7 %。2026-11-14 に利用者が決めた)。
    /// 経緯: 0.2.0 では不透明の Hover が Subtle とほぼ同じ色で見えなかったので Stroke、U-C の修正 X1 で Hover、修正 3 回目で自分の値を持つトークン
    /// (Hover のままではダークのシーフォーム・グリーン・イエローゴールドで text-2 が 4.44〜4.47 だった)。ハイコントラストでは ControlLight (Hover と同じ)。
    /// </summary>
    public const string FieldHoverKey = KeyPrefix + nameof(Token.FieldHover);

    /// <summary>
    /// アクティブなペインの一覧の選択行の背景 (ui-refresh Task 7)。ふだんは AccentTint。ハイコントラストでは AccentTint が Window で縦棒 (Highlight) だけになり、
    /// 選択が縦棒だけに頼ることになるので、システムの選択の色 (Highlight) にする。その上の文字は <see cref="SelectedRowTextKey"/> / <see cref="SelectedRowText2Key"/>。
    /// </summary>
    public const string SelectedRowKey = "Tnd.SelectedRow";

    /// <summary>アクティブなペインの選択行の名前の文字。ふだんは Text1、ハイコントラストでは HighlightText。</summary>
    public const string SelectedRowTextKey = "Tnd.SelectedRowText";

    /// <summary>
    /// アクティブなペインの選択行の日時・種類・サイズ。ふだんは Text2、ハイコントラストでは HighlightText。
    /// (沈める項目の名前は、2026-11-14 の利用者の方針で選択中は <see cref="SelectedRowTextKey"/> = Text1。前はこのキーだった)
    /// </summary>
    public const string SelectedRowText2Key = "Tnd.SelectedRowText2";

    /// <summary>
    /// 一覧の矩形選択の 1 px の枠 (ui-refresh Task 10)。ふだんは Accent (塗りと同じ色)。ハイコントラストでは塗りの Accent も選択行の地も Highlight になり、
    /// 選択行の上で矩形が見えなくなるので、枠だけ HighlightText にする (塗りは Highlight を 0.2 のまま)。
    /// </summary>
    public const string MarqueeBorderKey = "Tnd.MarqueeBorder";

    /// <summary>ハイコントラストか (確認用に差し替えられる。既定は <see cref="SystemParameters.HighContrast"/>)。</summary>
    internal Func<bool> IsHighContrast { get; set; } = () => SystemParameters.HighContrast;

    /// <summary>
    /// いま当てている配色がハイコントラストか (最後の <see cref="UpdateSurfaces"/> が <see cref="IsHighContrast"/> から決めた値)。ブラシでなく分岐で見た目を変える所
    /// (タブのドラッグの薄さと影、0.2.3 Task 11) が読む。配色を当てる前は false。
    /// </summary>
    internal static bool HighContrastInEffect { get; private set; }

    private const string CriticalKey = "SystemFillColorCriticalBrush";
    private const string FluentBaseKey = "SolidBackgroundFillColorBaseBrush";
    private const string Module = "theme";

    private readonly AppLog _log;
    private bool _warned;

    public ThemeService(AppLog log)
    {
        _log = log;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
    }

    public string Theme { get; private set; } = "System";

    public bool IsDark { get; private set; }

    /// <summary>
    /// 背景の色のテーマ (<c>appearance.background</c>、Task U-C)。変わるのは <see cref="ChromeKey"/> / <see cref="BaseKey"/> / <see cref="SurfaceKey"/> の 3 つのブラシだけで、
    /// 画面は <c>DynamicResource</c> で引くのでテーマ名で分岐しない。ハイコントラストでは使わない (システムの色のまま。値は覚えておき、外れたら戻る)。
    /// </summary>
    public BackgroundTheme Background { get; private set; } = BackgroundTheme.Default;

    /// <summary>
    /// テーマ ("Light" / "Dark" (大小無視)、それ以外は "System") と背景の色 (<see cref="BackgroundThemes.Parse"/>。知らない値・null は既定) を当てる。
    /// </summary>
    public void Apply(string theme, string? background)
    {
        Background = BackgroundThemes.Parse(background);
        Apply(theme);
    }

    /// <summary>"Light" / "Dark" (大小無視)、それ以外は "System"。背景の色は今のまま。</summary>
    public void Apply(string theme)
    {
        var app = Application.Current;
#pragma warning disable WPF0001 // ThemeMode is marked experimental.
        var mode = theme?.Trim().ToLowerInvariant() switch
        {
            "light" => ThemeMode.Light,
            "dark" => ThemeMode.Dark,
            _ => ThemeMode.System,
        };
        // 同じ値でも入れ直すと Fluent の辞書が読み直され、画面の項目のテンプレートが作り直される (設定画面で背景の色の見本を選ぶと、
        // 見本の列が作り直されてキーボードのフォーカスが外れた。Task U-C)。変わるときだけ入れる。
        // ただし Fluent の地のリソースがまだ無いとき (辞書が読み込まれていない) は、同じ値でも入れて読み込ませる (U-C の修正 X3)
        if (app.ThemeMode != mode || app.TryFindResource(FluentBaseKey) is null)
        {
            app.ThemeMode = mode;
        }
        Theme = mode == ThemeMode.Light ? "Light" : mode == ThemeMode.Dark ? "Dark" : "System";
#pragma warning restore WPF0001
        UpdateSurfaces();
    }

    /// <summary>トークンのブラシを、いま適用されているテーマ (明暗・ハイコントラスト) で張り直す。</summary>
    public void UpdateSurfaces()
    {
        var app = Application.Current;
        // 行の文字の大きさ (システムの値 + 1)。配色と違い Fluent の辞書に頼らないので、先に張る
        Controls.ListText.Apply(app.Resources);
        if (app.TryFindResource(FluentBaseKey) is SolidColorBrush baseBrush)
        {
            var c = baseBrush.Color;
            IsDark = (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255 < 0.5;
        }
        else
        {
            // Fluent の地の色が無い: 明暗を決められないのでライトとして続ける (戻ると Tnd.* のブラシが 1 つも無く、画面に色が付かない。final F9)
            WarnMissing(FluentBaseKey);
            IsDark = false;
        }

        var highContrast = IsHighContrast();
        HighContrastInEffect = highContrast;
        var res = app.Resources;
        foreach (var token in Enum.GetValues<Token>())
        {
            // 背景の色のテーマで変わるのは Chrome / Base / Surface だけ (DesignTokens.Get がほかのトークンを既定の値で返す)
            SetBrush(res, KeyOf(token), highContrast ? HighContrastBrush(token) : Frozen(DesignTokens.Get(token, IsDark, Background)));
        }
        SetBrush(res, ErrorBrushKey, app.TryFindResource(CriticalKey) as Brush ?? Brushes.Red);
        SetBrush(res, ActiveGroupMarkBrushKey, highContrast ? SystemColors.HighlightBrush : Brushes.Transparent);
        SetBrush(res, InactiveSelectionRingKey, highContrast ? SystemColors.WindowTextBrush : Brushes.Transparent);
        SetBrush(res, FieldBorderKey, highContrast ? SystemColors.WindowTextBrush : Brushes.Transparent);
        SetBrush(res, SelectedRowKey, highContrast ? SystemColors.HighlightBrush : Frozen(DesignTokens.Get(Token.AccentTint, IsDark)));
        SetBrush(res, SelectedRowTextKey, highContrast ? SystemColors.HighlightTextBrush : Frozen(DesignTokens.Get(Token.Text1, IsDark)));
        SetBrush(res, SelectedRowText2Key, highContrast ? SystemColors.HighlightTextBrush : Frozen(DesignTokens.Get(Token.Text2, IsDark)));
        SetBrush(res, MarqueeBorderKey, highContrast ? SystemColors.HighlightTextBrush : Frozen(DesignTokens.Get(Token.Accent, IsDark)));
        _popupStyles.Apply(app, highContrast);
        SurfacesUpdated?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// アプリのリソースにブラシを入れる。同じブラシ、または同じ色の凍結したブラシが入っていれば入れ直さない (U-C の修正 X8: アプリのリソースの変更は
    /// 窓の木を全部たどって参照を引き直すので、背景の色を選ぶたびに 29 個を入れ直すと、変わる 3 つの何倍も時間がかかった)。入れ直した回数を数える (確認用)。
    /// </summary>
    private void SetBrush(ResourceDictionary resources, string key, Brush brush)
    {
        var current = resources[key];
        if (ReferenceEquals(current, brush)
            || (current is SolidColorBrush { IsFrozen: true } a && brush is SolidColorBrush { IsFrozen: true } b && a.Color == b.Color && a.Opacity == b.Opacity))
        {
            return;
        }
        resources[key] = brush;
        BrushWrites++;
    }

    /// <summary>アプリのリソースへブラシを入れ直した回数 (確認用。<see cref="SetBrush"/>)。</summary>
    internal int BrushWrites { get; private set; }

    /// <summary>暗黙のスタイルを作り直した回数 (確認用)。</summary>
    internal int PopupStyleWrites => _popupStyles.Writes;

    private readonly PopupStyles _popupStyles = new();

    /// <summary>
    /// トークンのブラシを張り直した (<see cref="UpdateSurfaces"/> の終わり)。設定画面の背景の色の見本が、OS の明暗・ハイコントラストの切り替えでも
    /// いまの明暗の色に塗り直すために聞く (U-C の修正 X6)。UI スレッドで来る。
    /// </summary>
    public event EventHandler? SurfacesUpdated;

    /// <summary>
    /// メニュー・ツールチップ・コンボボックスの一覧の背景 (仕様書「メニューやポップアップの背景には surface を使います」、Task U-C) を、アプリのリソースの
    /// 暗黙のスタイル 3 つ (<see cref="PopupStyleTypes"/>) で当てる。どれも Fluent の既定のスタイルを元にして (<c>BasedOn</c>)、背景と枠だけを差し替える
    /// (テンプレート・影・角丸・項目の寸法・ショートカットの表示は Fluent のまま)。コードで <c>new ContextMenu</c> している所 (MenuBuilder ほか) にも、
    /// XAML の ContextMenu にも、省略された文字のツールチップ (TrimTip) にも、生成箇所に書き足さずに届く。
    /// <list type="bullet">
    /// <item>ContextMenu・ToolTip: Fluent のテンプレートが <c>TemplateBinding Background / BorderBrush</c> なので、<see cref="SurfaceKey"/> / <see cref="StrokeKey"/> を
    /// <c>DynamicResource</c> の Setter で入れる。メニューの項目のホバー (Fluent の MenuItem のテンプレートが引く <see cref="FluentMenuItemHoverKey"/>) は、
    /// ContextMenu のスタイルの Resources で <see cref="HoverKey"/> のブラシに置き換える (サブメニューの項目にも届く)。</item>
    /// <item>ComboBox: 一覧の枠 (DropDownBorder) は Fluent のテンプレートがリソース (<see cref="FluentComboDropDownBackgroundKey"/> / <see cref="FluentComboDropDownBorderKey"/>) を
    /// 直に引くので、ComboBox のスタイルの Resources でその 2 つを Surface / Stroke のブラシに置き換える。</item>
    /// </list>
    /// Resources に入れるのはブラシそのもの (DynamicResource の別名にはできない) なので、そのブラシが入れ替わったら作り直す。
    /// シェルが出すメニュー (エクスプローラーの右クリックのメニュー) は Windows が描くので対象外。
    /// ハイコントラストでは 3 つとも入れない (外す): Fluent のハイコントラストの見た目 (項目のホバーの強調の色を含む) のまま
    /// (U-C の修正 X2。指示「ハイコントラストでは今のシステムの色のまま」)。ハイコントラストが外れて張り直すとき、また入る。
    /// 作り直すのは、元になる物 (Fluent のスタイル・引いているブラシ) が変わったときだけ (U-C の修正 X8)。
    /// </summary>
    private sealed class PopupStyles
    {
        private readonly Dictionary<Type, object?[]> _inputs = new();

        public int Writes { get; private set; }

        public void Apply(Application app, bool highContrast)
        {
            foreach (var type in PopupStyleTypes)
            {
                if (highContrast)
                {
                    if (_inputs.Remove(type) | OwnKey(app, type))
                    {
                        app.Resources.Remove(type);
                        Writes++;
                    }
                    continue;
                }
                var fluent = FluentStyle(app, type);
                object?[] inputs = type == typeof(ComboBox) ? new[] { fluent, app.Resources[SurfaceKey], app.Resources[StrokeKey] }
                    : type == typeof(ContextMenu) ? new[] { fluent, app.Resources[HoverKey] }
                    : new[] { fluent };
                if (_inputs.TryGetValue(type, out var last) && OwnKey(app, type) && last.Zip(inputs, ReferenceEquals).All(x => x))
                {
                    continue;
                }
                var style = new Style(type, fluent);
                if (type == typeof(ComboBox))
                {
                    style.Resources[FluentComboDropDownBackgroundKey] = app.Resources[SurfaceKey];
                    style.Resources[FluentComboDropDownBorderKey] = app.Resources[StrokeKey];
                }
                else
                {
                    style.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension(SurfaceKey)));
                    style.Setters.Add(new Setter(Control.BorderBrushProperty, new DynamicResourceExtension(StrokeKey)));
                    if (type == typeof(ContextMenu))
                    {
                        style.Resources[FluentMenuItemHoverKey] = app.Resources[HoverKey];
                    }
                }
                app.Resources[type] = style;
                _inputs[type] = inputs;
                Writes++;
            }
        }

        /// <summary>アプリのリソース自身にその型のキーがあるか (<c>Contains</c> は合わせた辞書 (Fluent) の型のスタイルも見つける)。</summary>
        private static bool OwnKey(Application app, Type type) => app.Resources.Keys.Cast<object>().Contains(type);

        /// <summary>
        /// Fluent の既定のスタイル。合わせた辞書 (後のものが勝つ) から引く。見つからなければ、自分のスタイルを一度外してから引く
        /// (アプリの Resources の暗黙のスタイルは Fluent の辞書より先に見つかるため)。
        /// </summary>
        private static Style? FluentStyle(Application app, Type type)
        {
            var merged = app.Resources.MergedDictionaries;
            for (var i = merged.Count - 1; i >= 0; i--)
            {
                if (merged[i].Contains(type) && merged[i][type] is Style style)
                {
                    return style;
                }
            }
            app.Resources.Remove(type);
            return app.TryFindResource(type) as Style;
        }
    }

    /// <summary>背景を Surface にする暗黙のスタイルの型 (<see cref="PopupStyles"/>)。</summary>
    internal static readonly Type[] PopupStyleTypes = { typeof(ContextMenu), typeof(ToolTip), typeof(ComboBox) };

    /// <summary>Fluent の MenuItem のテンプレートが、項目のホバー (IsHighlighted) の背景に引くリソースのキー。</summary>
    internal const string FluentMenuItemHoverKey = "MenuBarItemBackgroundSelected";

    /// <summary>Fluent の ComboBox のテンプレートが、一覧の枠の背景に引くリソースのキー。</summary>
    internal const string FluentComboDropDownBackgroundKey = "ComboBoxDropDownBackground";

    /// <summary>Fluent の ComboBox のテンプレートが、一覧の枠の線に引くリソースのキー。</summary>
    internal const string FluentComboDropDownBorderKey = "ComboBoxDropDownBorderBrush";

    /// <summary>
    /// ハイコントラストでの、トークンごとのシステムの色 (半透明は使わない)。面 (Chrome / Base / Surface / Subtle / AccentTint) は Window、文字 (Text1 / Text2) は WindowText、
    /// 沈める文字 (Text3) は GrayText、強調 (Accent / AccentRing) は Highlight とその上の文字 (OnAccent) は HighlightText、罫線・印・タブの区切り線は WindowText。
    /// ホバー (Hover / 閉じるボタンの CloseHover) だけは面と区別できる ControlLight (閉じるの印 OnCloseHover は WindowText。ほかの操作ボタンと同じ)。AccentTint (選択タブの背景) は Window のまま、輪 (AccentRing) で示す。
    /// 一覧の選択行は AccentTint ではなく <see cref="SelectedRowKey"/> (Highlight) を使う (縦棒だけに頼らないため)。
    /// </summary>
    internal static Brush HighContrastBrush(Token token) => token switch
    {
        Token.Chrome or Token.Base or Token.Surface or Token.Subtle or Token.AccentTint or Token.Lock => SystemColors.WindowBrush,
        Token.Hover or Token.FieldHover or Token.CloseHover => SystemColors.ControlLightBrush,
        Token.Text1 or Token.Text2 or Token.OnCloseHover => SystemColors.WindowTextBrush,
        Token.Text3 => SystemColors.GrayTextBrush,
        Token.Accent or Token.AccentRing => SystemColors.HighlightBrush,
        Token.OnAccent => SystemColors.HighlightTextBrush,
        Token.Stroke or Token.Pin or Token.LockLine or Token.Folder or Token.Ok or Token.TabSeparator => SystemColors.WindowTextBrush,
        _ => throw new ArgumentOutOfRangeException(nameof(token), token, null),
    };

    /// <summary>トークンの色 (0xAARRGGBB、<see cref="DesignTokens.Get"/>) の凍結したブラシ。半透明のトークンはアルファを持つブラシになり、下の面に重なって見える。</summary>
    internal static SolidColorBrush Frozen(uint argb)
    {
        var b = new SolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
        b.Freeze();
        return b;
    }

    public void Dispose() => SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;

    private void WarnMissing(string key)
    {
        if (_warned)
        {
            return;
        }
        _warned = true;
        _log.Warn(Module, $"Fluent テーマのリソース {key} が見つかりません。配色はライトとして続けます");
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        // Window: 書体の大きさ (メッセージの書体) の変更。行の文字の大きさ (ListText) を張り直す
        if (e.Category is not (UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle
            or UserPreferenceCategory.Accessibility or UserPreferenceCategory.Window))
        {
            return;
        }
        // SystemEvents は別スレッドから来る。WPF が Fluent の辞書を入れ替えた後に張り直したいので、アイドルまで遅らせる。
        Application.Current?.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, UpdateSurfaces);
    }
}
