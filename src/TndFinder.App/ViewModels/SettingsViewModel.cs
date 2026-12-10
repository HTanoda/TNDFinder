using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TndFinder.App.Services;
using TndFinder.Core.Paths;
using TndFinder.Core.Settings;
using TndFinder.Core.Theme;

namespace TndFinder.App.ViewModels;

// ---- 設定画面の項目 (Task 24)。項目を 1 つ足すのは SettingsViewModel の Toggle / Choice / Number の 1 行 ----

/// <summary>設定画面の右側の 1 項目。<see cref="Refresh"/> で動いている設定から読み直す (画面に戻ったとき・取り込みのあと)。</summary>
public abstract class SettingItem : ObservableObject
{
    protected SettingItem(string label, string? note)
    {
        Label = label;
        Note = note;
    }

    public string Label { get; }

    /// <summary>項目の下に出す補足 (「次の起動から反映」など)。無ければ null。</summary>
    public string? Note { get; }

    public bool HasNote => !string.IsNullOrEmpty(Note);

    public virtual void Refresh()
    {
    }
}

/// <summary>オン/オフ。値は getter / setter のラムダで動いている設定を読み書きし、変えたら changed (反映と保存) を呼ぶ。</summary>
public sealed class ToggleItem : SettingItem
{
    private readonly Func<bool> _get;
    private readonly Action<bool>? _set;
    private readonly Action? _changed;
    private bool _value;

    public ToggleItem(string label, Func<bool> get, Action<bool>? set, Action? changed, string? note = null) : base(label, note)
    {
        _get = get;
        _set = set;
        _changed = changed;
        _value = get();
    }

    /// <summary>表示だけ (setter が無い)。</summary>
    public bool IsReadOnly => _set is null;

    public bool IsEditable => !IsReadOnly;

    public bool Value
    {
        get => _value;
        set
        {
            if (_value == value || _set is null)
            {
                OnPropertyChanged();
                return;
            }
            _value = value;
            _set(value);
            OnPropertyChanged();
            _changed?.Invoke();
        }
    }

    public override void Refresh()
    {
        var v = _get();
        if (v != _value)
        {
            _value = v;
            OnPropertyChanged(nameof(Value));
        }
    }
}

/// <summary>選択肢の 1 つ (Value は settings.json に書く値、Text は画面の表示)。</summary>
public sealed record ChoiceOption(string Value, string Text)
{
    /// <summary>読み上げ・UI オートメーションの名前 (コンボボックスの項目)。</summary>
    public override string ToString() => Text;
}

/// <summary>いくつかの中から 1 つ (コンボボックス)。今の値が選択肢に無ければ最初の選択肢を表示する (値は書き換えない)。</summary>
public sealed class ChoiceItem : SettingItem
{
    private readonly Func<string?> _get;
    private readonly Action<string> _set;
    private readonly Action? _changed;
    private readonly bool _exactMatch;
    private readonly Func<string?, IReadOnlyList<ChoiceOption>>? _optionsFor;
    private ChoiceOption? _selected;
    private bool _rebuilding;

    /// <param name="exactMatch">true なら、今の値と選べる物を、前後の空白を落とさず大文字・小文字も区別して比べる (日付の書式の mm と MM)。</param>
    /// <param name="optionsFor">
    /// 読み直し (<see cref="Refresh"/>) で、今の値が選べる物に無いとき、今の値から選べる物を作り直す (日付の書式: 5 つ目として足す)。null なら作り直さない (先頭を表示)。
    /// </param>
    public ChoiceItem(string label, IReadOnlyList<ChoiceOption> options, Func<string?> get, Action<string> set, Action? changed,
        string? note = null, bool exactMatch = false, Func<string?, IReadOnlyList<ChoiceOption>>? optionsFor = null) : base(label, note)
    {
        Options = options;
        _get = get;
        _set = set;
        _changed = changed;
        _exactMatch = exactMatch;
        _optionsFor = optionsFor;
        _selected = Find(get());
    }

    public IReadOnlyList<ChoiceOption> Options { get; private set; }

    public ChoiceOption? Selected
    {
        get => _selected;
        set
        {
            // 読み直しで選べる物を入れ替えている間は書かない (束縛が、新しい一覧の中の等しい物を押し戻して、設定の値を上書きしうる)
            if (value is null || ReferenceEquals(value, _selected) || _rebuilding)
            {
                return;
            }
            _selected = value;
            _set(value.Value);
            OnPropertyChanged();
            _changed?.Invoke();
        }
    }

    public override void Refresh()
    {
        var value = _get();
        if (_optionsFor is not null && Match(value) is null)
        {
            // 画面を開いたまま、選べる物に無い値になった (取り込みなど): 選べる物を作り直す (設定の値は書き換えない)
            _rebuilding = true;
            try
            {
                Options = _optionsFor(value);
                OnPropertyChanged(nameof(Options));
                _selected = Find(value);
                OnPropertyChanged(nameof(Selected));
            }
            finally
            {
                _rebuilding = false;
            }
            return;
        }
        var found = Find(value);
        if (!ReferenceEquals(found, _selected))
        {
            _selected = found;
            OnPropertyChanged(nameof(Selected));
        }
    }

    private ChoiceOption? Find(string? value) => Match(value) ?? Options.FirstOrDefault();

    private ChoiceOption? Match(string? value) =>
        _exactMatch
            ? Options.FirstOrDefault(o => string.Equals(o.Value, value, StringComparison.Ordinal))
            : Options.FirstOrDefault(o => string.Equals(o.Value, value?.Trim(), StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// 数値の入力 (範囲と単位つき)。整数の欄と、小数の欄 (<see cref="Decimals"/> &gt; 0。例: ペインの濃さ 0.5〜1.0) がある。
/// 範囲外・数字でない入力 (打鍵の途中の「0.」なども) は Error に理由を出し、設定には書かない。
/// </summary>
public sealed class NumberItem : SettingItem
{
    private readonly Func<double> _get;
    private readonly Action<double> _set;
    private readonly Action? _changed;
    private string _text;
    private string _error = "";

    /// <summary>整数の欄。</summary>
    public NumberItem(string label, string unit, int min, int max, Func<int> get, Action<int> set, Action? changed, string? note = null)
        : this(label, unit, min, max, 0, () => get(), v => set((int)v), changed, note)
    {
    }

    /// <summary>小数の欄 (<paramref name="decimals"/> は範囲の表示の桁数。0 なら整数の欄)。</summary>
    public NumberItem(string label, string unit, double min, double max, int decimals, Func<double> get, Action<double> set, Action? changed,
        string? note = null)
        : base(label, note)
    {
        Unit = unit;
        Min = min;
        Max = max;
        Decimals = decimals;
        _get = get;
        _set = set;
        _changed = changed;
        _text = Format(get());
    }

    public string Unit { get; }

    public double Min { get; }

    public double Max { get; }

    /// <summary>0 なら整数だけを受け付ける。</summary>
    public int Decimals { get; }

    public string RangeText =>
        $"{Min.ToString("N" + Decimals, CultureInfo.InvariantCulture)}〜{Max.ToString("N" + Decimals, CultureInfo.InvariantCulture)} {Unit}".TrimEnd();

    public string Error
    {
        get => _error;
        private set
        {
            if (SetProperty(ref _error, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => Error.Length > 0;

    /// <summary>入力欄の文字列。打つたびに確かめ、正しければすぐ設定に書く。</summary>
    public string Text
    {
        get => _text;
        set
        {
            if (!SetProperty(ref _text, value ?? ""))
            {
                return;
            }
            if (!TryParse(_text.Trim(), out var n))
            {
                Error = Decimals == 0 ? $"整数で入力してください ({RangeText})" : $"数値で入力してください ({RangeText})";
                return;
            }
            if (n < Min || n > Max)
            {
                Error = $"{RangeText} の範囲で入力してください";
                return;
            }
            Error = "";
            if (n != _get())
            {
                _set(n);
                _changed?.Invoke();
            }
        }
    }

    public override void Refresh()
    {
        if (HasError)
        {
            return; // 打ちかけの誤りは残す (設定には書いていない)
        }
        var s = Format(_get());
        if (s != _text)
        {
            _text = s;
            OnPropertyChanged(nameof(Text));
        }
    }

    private bool TryParse(string s, out double value)
    {
        if (Decimals == 0)
        {
            var ok = int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i);
            value = i;
            return ok;
        }
        return double.TryParse(s, NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
    }

    private string Format(double v) => Decimals == 0
        ? ((int)v).ToString(CultureInfo.InvariantCulture)
        : v.ToString("0.0##", CultureInfo.InvariantCulture);
}

/// <summary>背景の色の見本 1 つ (<see cref="BackgroundSwatchesItem"/>)。色はいまの明暗 (ライト / ダーク) の chrome / base / surface。</summary>
public sealed partial class BackgroundSwatch : ObservableObject
{
    public BackgroundSwatch(BackgroundTheme theme)
    {
        Theme = theme;
        Name = BackgroundThemes.DisplayName(theme);
        Value = BackgroundThemes.NameOf(theme);
    }

    public BackgroundTheme Theme { get; }

    /// <summary>見本の下の名前・読み上げの名前 (既定 / ブルー …)。</summary>
    public string Name { get; }

    /// <summary>設定ファイルの値 (default / blue …)。</summary>
    public string Value { get; }

    /// <summary>見本の上の帯 (chrome)。</summary>
    [ObservableProperty]
    private System.Windows.Media.Brush? _chrome;

    /// <summary>見本の左 (base)。</summary>
    [ObservableProperty]
    private System.Windows.Media.Brush? _base;

    /// <summary>見本の中の面 (surface)。</summary>
    [ObservableProperty]
    private System.Windows.Media.Brush? _surface;

    /// <summary>いまの明暗の色を入れ直す (トークンの値は Core の DesignTokens の 1 か所)。</summary>
    internal void Paint(bool dark)
    {
        Chrome = ThemeService.Frozen(DesignTokens.Get(Token.Chrome, dark, Theme));
        Base = ThemeService.Frozen(DesignTokens.Get(Token.Base, dark, Theme));
        Surface = ThemeService.Frozen(DesignTokens.Get(Token.Surface, dark, Theme));
    }

    /// <summary>読み上げ・UI オートメーションの名前 (見本の列の項目)。</summary>
    public override string ToString() => Name;
}

/// <summary>
/// 背景の色 (設定 <c>appearance.background</c>、UI 仕様書「テーマカラー（背景の色）」、Task U-C)。7 つの窓の形の見本を横に並べ (幅が足りなければ折り返す)、
/// 選んだ時点で反映して保存を頼む (ラジオボタンの組と同じ: Tab で列に入り、←→ で選ぶ)。今の値が知らない名前なら「既定」を選んで見せる (値は書き換えない)。
/// 見本の色はいまの明暗 (<see cref="Repaint"/>。テーマを切り替えたら塗り直す)。
/// </summary>
public sealed class BackgroundSwatchesItem : SettingItem
{
    private readonly Func<string?> _get;
    private readonly Action<string> _set;
    private readonly Action? _changed;
    private readonly Func<bool> _isDark;
    private BackgroundSwatch _selected;

    public BackgroundSwatchesItem(string label, Func<string?> get, Action<string> set, Action? changed, Func<bool> isDark, string? note = null)
        : base(label, note)
    {
        _get = get;
        _set = set;
        _changed = changed;
        _isDark = isDark;
        Swatches = BackgroundThemes.All.Select(t => new BackgroundSwatch(t)).ToList();
        _selected = Find(get());
        Repaint();
    }

    public IReadOnlyList<BackgroundSwatch> Swatches { get; }

    public BackgroundSwatch Selected
    {
        get => _selected;
        set
        {
            if (value is null || ReferenceEquals(value, _selected))
            {
                return;
            }
            _selected = value;
            _set(value.Value);
            OnPropertyChanged();
            _changed?.Invoke();
        }
    }

    /// <summary>見本の色を、いまの明暗で塗り直す。</summary>
    public void Repaint()
    {
        var dark = _isDark();
        foreach (var swatch in Swatches)
        {
            swatch.Paint(dark);
        }
    }

    public override void Refresh()
    {
        Repaint();
        var found = Find(_get());
        if (!ReferenceEquals(found, _selected))
        {
            _selected = found;
            OnPropertyChanged(nameof(Selected));
        }
    }

    private BackgroundSwatch Find(string? value)
    {
        var theme = BackgroundThemes.Parse(value);
        return Swatches.First(s => s.Theme == theme);
    }
}

/// <summary>読むだけの 1 行 (版・著作権など)。</summary>
public sealed class InfoItem : SettingItem
{
    public InfoItem(string label, string text, string? note = null) : base(label, note)
    {
        Text = text;
    }

    public string Text { get; }
}

/// <summary>ボタン (別の画面を開く・フォルダーを開くなど)。</summary>
public sealed class ActionItem : SettingItem
{
    public ActionItem(string label, string buttonText, Action run, string? note = null) : base(label, note)
    {
        ButtonText = buttonText;
        Command = new RelayCommand(run);
    }

    public string ButtonText { get; }

    public IRelayCommand Command { get; }
}

/// <summary>キーの一覧の 1 行。Gestures は keymap.json の表記のまま、GestureText は画面向け。</summary>
public sealed record KeyRow(string CommandId, string Description, IReadOnlyList<string> Gestures, string GestureText);

/// <summary>キー割当の一覧 (読むだけ。編集は第 2 段階)。</summary>
public sealed class KeysItem : SettingItem
{
    private readonly Func<Keymap> _keymap;

    public KeysItem(Func<Keymap> keymap, string? note) : base("キー割当", note)
    {
        _keymap = keymap;
        Rows = new ObservableCollection<KeyRow>(BuildRows(keymap()));
    }

    public ObservableCollection<KeyRow> Rows { get; }

    public override void Refresh()
    {
        Rows.Clear();
        foreach (var r in BuildRows(_keymap()))
        {
            Rows.Add(r);
        }
    }

    internal static IEnumerable<KeyRow> BuildRows(Keymap keymap) => CommandIds.All.Select(id =>
    {
        var gestures = keymap.Bindings.TryGetValue(id, out var g) ? g : Array.Empty<string>();
        return new KeyRow(id, CommandDescriptions.For(id), gestures,
            gestures.Count == 0 ? "(なし)" : string.Join("、", gestures.Select(CommandDescriptions.GestureText)));
    });
}

/// <summary>復元ポイントの一覧 (「復元ポイントから戻す」の画面と同じ <see cref="RestorePointsViewModel"/>)。</summary>
public sealed class RestorePointsItem : SettingItem
{
    public RestorePointsItem(RestorePointsViewModel points) : base("復元ポイント", null)
    {
        Points = points;
        points.Finished += (_, _) => _ = points.LoadAsync();
    }

    public RestorePointsViewModel Points { get; }

    private bool _loaded;

    /// <summary>カテゴリーを初めて開いたときに一覧を読む (SQLite はワーカー)。</summary>
    public void EnsureLoaded()
    {
        if (_loaded)
        {
            return;
        }
        _loaded = true;
        _ = Points.LoadAsync();
    }
}

/// <summary>左側のカテゴリー 1 つ。</summary>
public sealed class SettingsCategory
{
    public SettingsCategory(string name, IReadOnlyList<SettingItem> items)
    {
        Name = name;
        Items = items;
    }

    public string Name { get; }

    public IReadOnlyList<SettingItem> Items { get; }

    /// <summary>読み上げ・UI オートメーションの名前 (左の一覧の項目)。</summary>
    public override string ToString() => Name;
}

/// <summary>
/// 設定画面 (<see cref="Views.SettingsWindow"/>、設計書 6.18 の第 1 段階)。OK ボタンは無く、変えたらすぐ動いている
/// <see cref="AppSettings"/> に書き、<see cref="SettingsApplier"/> で画面へ反映し、<see cref="SettingsSaver"/> に保存を頼む
/// (500 ms まとめてワーカーで書く)。項目を足すときは <see cref="BuildCategories"/> に Toggle / Choice / Number を 1 行足す。
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    public const string Copyright = "Copyright (c) 2026 HIROKI TANODA (TND)";

    private readonly AppSettings _s;
    private readonly SettingsApplier _applier;
    private readonly SettingsSaver _saver;
    private readonly MainViewModel _main;
    private readonly Func<Keymap> _keymap;
    private readonly AutosaveService? _autosave;
    private readonly SettingsActions _actions;

    [ObservableProperty]
    private SettingsCategory? _selectedCategory;

    public SettingsViewModel(AppSettings settings, SettingsApplier applier, SettingsSaver saver, MainViewModel main,
        Func<Keymap> keymap, AutosaveService? autosave, SettingsActions actions)
    {
        _s = settings;
        _applier = applier;
        _saver = saver;
        _main = main;
        _keymap = keymap;
        _autosave = autosave;
        _actions = actions;
        Categories = BuildCategories();
        _selectedCategory = Categories[0];
        // 明暗が変わったら (設定画面のテーマの選択でも、OS の明暗・ハイコントラストの切り替えでも)、背景の色の見本をその明暗の色に塗り直す (U-C の修正 X6)
        _applier.ThemeRefreshed += OnThemeRefreshed;
        // 画面の外 (メニュー・コマンド・ツリーの追従) で設定が変わったら、開いている間は項目を読み直す (0.2.5 L06 の続き)。
        // 窓がアクティブになったときの RefreshAll だけでは、設定画面を前にしたまま変わった値を見せられない
        _main.SettingsSaveRequested += OnSettingsChangedOutside;
        _main.Tree.SettingsChanged += OnSettingsChangedOutside;
    }

    /// <summary>
    /// 知らせから外れる (設定画面を閉じたとき。開くたびに新しい VM を作るので、残すと閉じた画面の VM が残り続ける)。
    /// テーマの道、設定の保存の頼み (<see cref="MainViewModel.SettingsSaveRequested"/>)、ツリーの追従の変更。
    /// </summary>
    public void Detach()
    {
        _applier.ThemeRefreshed -= OnThemeRefreshed;
        _main.SettingsSaveRequested -= OnSettingsChangedOutside;
        _main.Tree.SettingsChanged -= OnSettingsChangedOutside;
    }

    private void OnThemeRefreshed(object? sender, EventArgs e) => Background?.Repaint();

    /// <summary>設定画面の外が設定を変えた (保存の頼みが出た) あと。値を持つ項目を動いている設定から読み直す。</summary>
    private void OnSettingsChangedOutside(object? sender, EventArgs e) => RefreshAll();

    public IReadOnlyList<SettingsCategory> Categories { get; }

    public SettingsCategory Category(string name) => Categories.First(c => c.Name == name);

    /// <summary>すべての項目を動いている設定から読み直す (画面がアクティブになったとき)。</summary>
    public void RefreshAll()
    {
        foreach (var item in Categories.SelectMany(c => c.Items))
        {
            item.Refresh();
        }
    }

    partial void OnSelectedCategoryChanged(SettingsCategory? value)
    {
        foreach (var item in value?.Items.OfType<RestorePointsItem>() ?? Enumerable.Empty<RestorePointsItem>())
        {
            item.EnsureLoaded();
        }
    }

    /// <summary>変えた: 反映して保存を頼む。</summary>
    private Action Changed(SettingsScope scope) => () =>
    {
        _applier.Apply(scope);
        _saver.Request();
    };

    /// <summary>「外観」の背景の色の見本の列 (確認用にも引く)。</summary>
    public BackgroundSwatchesItem? Background { get; private set; }

    private ToggleItem Toggle(string label, Func<bool> get, Action<bool> set, SettingsScope scope, string? note = null) =>
        new(label, get, set, Changed(scope), note);

    private ChoiceItem Choice(string label, IReadOnlyList<ChoiceOption> options, Func<string?> get, Action<string> set,
        SettingsScope scope, string? note = null, bool exactMatch = false, Func<string?, IReadOnlyList<ChoiceOption>>? optionsFor = null) =>
        new(label, options, get, set, Changed(scope), note, exactMatch, optionsFor);

    /// <summary>
    /// 日付の書式の選べる物 (4 つ。文字は今日の見本つき)。今の値がどれとも同じ (Ordinal) でなければ、その値を 5 つ目に足す
    /// (settings.json に手で書いた書式を生かす。0.6.0 設計 5.4)。見本は行を作る時点の今日。
    /// </summary>
    private static ChoiceOption[] DatedFolderFormats(string? current)
    {
        var today = DateTime.Now;
        var formats = new List<string> { DatedFolderName.DefaultFormat, "yyyy-MM-dd_", "yyMMdd_", "yyyyMMdd" };
        if (current is not null && !formats.Contains(current, StringComparer.Ordinal))
        {
            formats.Add(current);
        }
        return formats.Select(f => new ChoiceOption(f, $"{f} (今日なら {DatedFolderName.Prefix(f, today)})")).ToArray();
    }

    private NumberItem Number(string label, string unit, int min, int max, Func<int> get, Action<int> set, SettingsScope scope,
        string? note = null) => new(label, unit, min, max, get, set, Changed(scope), note);

    private IReadOnlyList<SettingsCategory> BuildCategories()
    {
        var s = _s;
        var list = new List<SettingsCategory>
        {
            new("全般", new SettingItem[]
            {
                new ToggleItem("起動時に前回の作業場を復元する", () => true, null, null, "常にオンです (第 1 段階では切り替えられません)"),
                Toggle("UI スレッドの監視 (診断ログ)", () => s.Diagnostics.UiWatchdog, v => s.Diagnostics.UiWatchdog = v, SettingsScope.None,
                    "オンにすると短い停止 (50 ms 超) も記録します。オフでも、合計 1 秒以上操作を受け付けなかった回は記録します。次の起動から反映されます"),
            }),
            new("外観", new SettingItem[]
            {
                Choice("テーマ", new ChoiceOption[] { new("System", "Windows の設定に合わせる"), new("Light", "ライト"), new("Dark", "ダーク") },
                    () => s.Appearance.Theme, v => s.Appearance.Theme = v, SettingsScope.Theme),
                // appearance.background (Task U-C): SettingsApplier の Background の分で 3 つのブラシを張り替える (一覧の行のスタイルは作り直さない) (隠れた親タブの表示・ほかの窓にも DynamicResource で届く)
                Background = new BackgroundSwatchesItem("背景の色", () => s.Appearance.Background, v => s.Appearance.Background = v, Changed(SettingsScope.Background),
                    () => _applier.IsDark,
                    "タイトルバー・左側・面の 3 か所の色が変わります。ライトとダークのどちらでも、同じ名前の色になります。ハイコントラストのときは使いません"),
                Choice("密度", new ChoiceOption[] { new("Normal", "標準"), new("Compact", "詰める") },
                    () => s.List.Density, v => s.List.Density = v, SettingsScope.List, "一覧の詳細表示・左ペインのお気に入り・フォルダーツリーの行の高さ (標準 28、詰める 24)"),
                Toggle("親タブをタイトルバーに並べる", () => s.Appearance.CustomTitleBar, v => s.Appearance.CustomTitleBar = v, SettingsScope.None,
                    "次の起動から反映されます。オフにすると Windows 標準のタイトルバーに戻り、親タブはその下の行に並びます (窓の動きに困ったとき用)"),
            }),
            // 一覧の動き (0.7.1。0.7.0 の試用の T02: 外観にオンオフの行が在るのは据わりが悪いので移した。設定のキー (list.*) は同じ)
            new("一覧", new SettingItem[]
            {
                // list.showHidden (0.2.4 K05): SettingsApplier の List の分で、開いている全部の一覧を読み直さずに組み立て直す
                Toggle("隠しファイルと隠しフォルダーを表示する", () => s.List.ShowHidden, v => s.List.ShowHidden = v, SettingsScope.List,
                    "オフ (既定) のとき、隠し属性の項目と、名前が ~$ で始まる項目 (Office の一時ファイル) を、一覧とツリーに出しません。"),
                // list.datedFolderPrefix (0.6.0 設計 5.4): 作る時に読むので反映は無い (保存だけ)。MM (月) と mm (分) を区別して比べる
                Choice("日付付きの新しいフォルダーの、日付の書式", DatedFolderFormats(s.List.DatedFolderPrefix),
                    () => s.List.DatedFolderPrefix, v => s.List.DatedFolderPrefix = v, SettingsScope.None, exactMatch: true, optionsFor: DatedFolderFormats),
                // list.doubleClickBlankGoesUp: 押す時に読むので反映は無い (保存だけ)
                Toggle("一覧の何も無い所のダブルクリックで、上のフォルダーへ移る", () => s.List.DoubleClickBlankGoesUp, v => s.List.DoubleClickBlankGoesUp = v, SettingsScope.None,
                    "何も無い所は、行の無い所、最後の列より右、名前の文字より右の空きです (ドラッグで矩形選択が始まる所と同じ)。オンにすると、そこでのダブルクリックは項目を開きません"),
                // list.singleClickOpens: 押す時・動かす時に読むので反映は無い (保存だけ)
                Choice("クリック方法", new ChoiceOption[] { new("Double", "シングルクリックで選択し、ダブルクリックで開く"), new("Single", "ポイントして選択し、シングルクリックで開く") },
                    () => s.List.SingleClickOpens ? "Single" : "Double", v => s.List.SingleClickOpens = v == "Single", SettingsScope.None,
                    "エクスプローラーのフォルダー オプションと同じです。「ポイントして選択」では、項目の上でマウスを止めると選び (Ctrl で足す・外す、Shift で範囲)、1 回のクリックで開きます。ゆっくり 2 回クリックしての名前の変更は効かなくなります (F2 か右クリックから)"),
            }),
            new("タブ", new SettingItem[]
            {
                Choice("タブバーでのホイール", new ChoiceOption[] { new("Scroll", "タブの行を送る"), new("Switch", "タブを切り替える") },
                    () => s.Tabs.WheelOnTabBar, v => s.Tabs.WheelOnTabBar = v, SettingsScope.None),
                Choice("新しいタブの初期パス", new ChoiceOption[] { new("SameAsCurrent", "今のタブと同じ場所"), new("PC", "PC") },
                    () => s.Tabs.NewTabPath, v => s.Tabs.NewTabPath = v, SettingsScope.None),
                Toggle("普通のフォルダーのタブにもアイコンを出す", () => s.Tabs.ShowIcons, v => s.Tabs.ShowIcons = v, SettingsScope.Tabs,
                    "オフでも、ドライブ・特別な場所 (PC・デスクトップなど)・検索のタブにはアイコンを出します"),
                Number("タブの列の最大の行数", "行", 0, TabSettings.MaxRowsLimit, () => s.Tabs.MaxRows, v => s.Tabs.MaxRows = v, SettingsScope.Tabs,
                    "入りきらないタブは最後の行の「他 N ▾」にまとめます (押すと全部のタブの一覧)。0 にすると制限なし (全部を折り返し、6 行目からスクロールバー)"),
                // tabs.separators (Task U-B、UI 仕様書「ペインのタブ」): SettingsApplier の Tabs の分で、開いているタブバー (隠れた親タブの分も) へすぐ反映
                Toggle("タブの区切り線", () => s.Tabs.Separators, v => s.Tabs.Separators = v, SettingsScope.Tabs,
                    "タブとタブの間に細い縦線を入れます。オフにすると線が消え、タブどうしの間が詰まって 1 行に入るタブが増えます"),
                // tabs.keptGroups (feedback-2 H02): ペインを並べるパネルが起動時に 1 回だけ読む (MainWindow の PaneGrid.MaxSets)。
                // 動いている間は変えないので反映はしない (SettingsScope.None。保存だけ)
                // 名前と説明 (0.2.1 の試用、H07): 前の名前「表示を残しておく親タブの数」は「この数を超えた親タブは表示されなくなる」と読めた。
                // 画面を覚えておく (キャッシュする) 数で、親タブそのものは何も変わらないことを先に言う
                Number("すばやく切り替えられる親タブの数", "個", 1, TabSettings.KeptGroupsLimit, () => s.Tabs.KeptGroups, v => s.Tabs.KeptGroups = v,
                    SettingsScope.None,
                    "最近使った親タブの画面を、この数だけメモリに覚えておきます。覚えている親タブへは、すぐに切り替わります。" +
                    "親タブが隠れたり閉じたりすることはありません (この数を超えた分は、切り替えのたびに画面を作り直すので、少し時間がかかるだけです)。" +
                    "数を大きくするほどメモリを多く使います。次の起動から反映されます"),
                // panes.spotlight (0.5.0): SettingsApplier の Panes の分で、その場で見せるペインと読み込みを決め直す
                Toggle("スポットライト (アクティブなペインだけを全面に表示する)", () => s.Panes.Spotlight, v => s.Panes.Spotlight = v, SettingsScope.Panes,
                    "既定のキーは Ctrl+Shift+Enter です。全部の親タブに効きます。分割の種類と比率は変わりません"),
            }),
            new("ツリー", new SettingItem[]
            {
                Toggle("ツリーを表示する", () => s.Tree.Visible, v => s.Tree.Visible = v, SettingsScope.Tree,
                    "Ctrl+B でも切り替えられます。「機能」の「フォルダーツリー」がオフのときは出ません。下の「親タブごとに覚える」がオンの間は、まだ覚えていない親タブの値になります"),
                Toggle("左ペインの表示 / 非表示を、親タブごとに覚える", () => s.Tree.PerGroupVisible, v => s.Tree.PerGroupVisible = v, SettingsScope.Tree,
                    "オンにすると、Ctrl+B とツールバーのボタンは、今の親タブだけに効きます。幅と「ツリー / お気に入り」は、全部の親タブで共通です"),
                Choice("左ペインに出すもの", new ChoiceOption[] { new(TreeSettings.SideModeFavorites, "お気に入り"), new(TreeSettings.SideModeTree, "フォルダーツリー") },
                    () => s.Tree.SideMode, v => s.Tree.SideMode = v, SettingsScope.Tree,
                    "左ペインの上の「ツリー | お気に入り」でも切り替えられます。幅は共通です"),
                Toggle("アクティブなタブに追従する", () => s.Tree.FollowActiveTab, v => _main.Tree.FollowActiveTab = v, SettingsScope.None),
                Toggle("ネットワーク上のフォルダーでも追従して展開する", () => s.Tree.FollowLoadsNetwork, v => s.Tree.FollowLoadsNetwork = v, SettingsScope.None,
                    "接続を確かめられているネットワーク ドライブで、まだ開いていないフォルダーも読んでたどります。次の追従から反映されます"),
            }),
            new("ネットワーク", new SettingItem[]
            {
                Number("接続の確認のタイムアウト", "ミリ秒", 200, 30000, () => s.Network.ProbeTimeoutMs, v => s.Network.ProbeTimeoutMs = v,
                    SettingsScope.Network, "ネットワーク ドライブに届くかを確かめるときの待ち時間"),
                Number("切断中の確認の間隔", "秒", 1, 600, () => s.Network.DisconnectedPollSec, v => s.Network.DisconnectedPollSec = v,
                    SettingsScope.Network, "次の確認から反映されます"),
                Number("接続中の確認の間隔", "秒", 5, 3600, () => s.Network.ConnectedPollSec, v => s.Network.ConnectedPollSec = v,
                    SettingsScope.Network, "次の確認から反映されます"),
                Toggle("ネットワーク上のフォルダーの変更を見張る", () => s.Network.WatchRemoteFolders, v => s.Network.WatchRemoteFolders = v,
                    SettingsScope.Network, "表示中のタブのフォルダーを、接続を確かめられている間だけ見張ります。通知を出さないサーバーでは F5 で読み直してください"),
            }),
            new("キー", new SettingItem[]
            {
                new KeysItem(_keymap, "第 1 段階では一覧の表示だけです。keymap.json を編集したときは、次の起動から反映されます"),
                new ActionItem("keymap.json", "keymap.json を開く", _actions.OpenKeymapFile),
            }),
            new("取り込みと持ち運び", new SettingItem[]
            {
                new ActionItem("Tablacus Explorer からの取り込み、設定とワークスペースの書き出し・読み込み", "取り込みと持ち運びを開く…", _actions.OpenImportWizard),
                Toggle("エクスプローラーのウィンドウを取り込んだら閉じる", () => s.Import.CloseExplorerAfterImport,
                    v => s.Import.CloseExplorerAfterImport = v, SettingsScope.None,
                    "ツールバーの「エクスプローラーのウィンドウを取り込む」(Ctrl+Alt+I) で、タブに開けたウィンドウを閉じます"),
            }),
            new("機能", new SettingItem[]
            {
                Toggle("フォルダーツリー", () => s.Features.Tree, v => s.Features.Tree = v, SettingsScope.Tree),
                Toggle("ドライブバー", () => s.Features.DriveBar, v => s.Features.DriveBar = v, SettingsScope.Bars),
                Toggle("お気に入りバー", () => s.Features.FavoritesBar, v => s.Features.FavoritesBar = v, SettingsScope.Bars),
                Toggle("ステータスバー", () => s.Features.StatusBar, v => s.Features.StatusBar = v, SettingsScope.Bars),
                Toggle("フィルターバー (一覧の絞り込み欄)", () => s.Features.FilterBar, v => s.Features.FilterBar = v, SettingsScope.List),
                Toggle("ペインごとのアドレス欄も出す", () => s.Features.PaneAddressRows, v => s.Features.PaneAddressRows = v, SettingsScope.Bars,
                    "オンにすると、分割した各ペインの中にも、アドレスと絞り込みの行を出します。上の行は、いつも出ます。"),
                Toggle("閉じたタブを戻す (Ctrl+Shift+T)", () => s.Features.UndoCloseTab, v => s.Features.UndoCloseTab = v, SettingsScope.Commands),
            }),
        };

        list.Add(new SettingsCategory("復元ポイント", _autosave is { HasSnapshots: true } autosave
            ? new SettingItem[] { new RestorePointsItem(new RestorePointsViewModel(autosave, _main)) }
            : new SettingItem[] { new InfoItem("復元ポイント", "復元ポイントのデータベースを開けなかったため、使えません。詳細はログを確認してください") }));

        list.Add(new SettingsCategory("情報", new SettingItem[]
        {
            new InfoItem("TND Finder", "Ver. " + VersionText()),
            new InfoItem("著作権", Copyright),
            new ActionItem("ログ", "ログフォルダーを開く", _actions.OpenLogFolder),
        }));
        return list;
    }

    internal static string VersionText() =>
        typeof(SettingsViewModel).Assembly.GetName().Version is { } v ? v.ToString(3) : "不明";
}

/// <summary>設定画面のボタンが行うこと (App が差し込む。確認用ハーネスは画面やエクスプローラーを出さない差し替えを渡す)。</summary>
public sealed class SettingsActions
{
    public Action OpenImportWizard { get; init; } = () => { };

    public Action OpenKeymapFile { get; init; } = () => { };

    public Action OpenLogFolder { get; init; } = () => { };
}
