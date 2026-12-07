using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TndFinder.App.Services;
using TndFinder.Core.Import;
using TndFinder.Core.Paths;
using TndFinder.Storage;

namespace TndFinder.App.ViewModels;

/// <summary>取り込みの画面の開き方。</summary>
public enum ImportWizardMode
{
    /// <summary>初回起動: 「Tablacus から取り込む」「zip から復元」「空で始める」の 3 択。</summary>
    FirstRun,

    /// <summary>「取り込みと持ち運び」: Tablacus から取り込み直す・書き出す・zip から読み込む (上書きの前に確認)。</summary>
    Manage,
}

public enum ImportWizardPage
{
    Start,
    Tablacus,
    Bundle,
}

/// <summary>ドライブの対応表の 1 行 (ドライブ文字 → UNC)。</summary>
public sealed partial class DriveMapRow : ObservableObject
{
    [ObservableProperty]
    private string _letter = "";

    [ObservableProperty]
    private string _unc = "";
}

/// <summary>パスの置き換えの 1 行 (From → To)。</summary>
public sealed partial class PathRuleRow : ObservableObject
{
    [ObservableProperty]
    private string _from = "";

    [ObservableProperty]
    private string _to = "";
}

/// <summary>
/// 取り込みの画面 (<see cref="Views.ImportWizard"/>)。読み込み・置き換えは <see cref="ImportService"/> (ワーカー)。
/// 処理の間は <see cref="IsBusy"/> でボタンを止め、<see cref="Progress"/> に経過を出す。失敗は <see cref="ErrorText"/> に
/// ログの場所と一緒に出す (警告やパスはログへ書かない)。
/// </summary>
public sealed partial class ImportWizardViewModel : ObservableObject
{
    public const string OverwriteConfirmText = "現在の作業場は復元ポイントに残して上書きします。よろしいですか?";
    public const string FolderHint = "Tablacus Explorer のフォルダー (config と addons がある場所)";

    private readonly ImportService _import;
    private readonly string _logDir;
    private bool _driveMapLoaded;
    private string? _finishNotice;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStartPage), nameof(IsTablacusPage), nameof(IsBundlePage), nameof(ShowBack))]
    private ImportWizardPage _page = ImportWizardPage.Start;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ChooseTablacusCommand), nameof(ChooseBundleCommand), nameof(StartEmptyCommand),
        nameof(ExportCommand), nameof(BackCommand), nameof(BrowseTablacusCommand), nameof(CheckTablacusCommand),
        nameof(ImportTablacusCommand), nameof(BrowseBundleCommand), nameof(ImportBundleCommand),
        nameof(AddRuleCommand), nameof(RemoveRuleCommand), nameof(AddDriveCommand), nameof(RemoveDriveCommand))]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    private bool _isBusy;

    [ObservableProperty]
    private string _progress = "";

    [ObservableProperty]
    private string _errorText = "";

    [ObservableProperty]
    private string _tablacusDir = "";

    [ObservableProperty]
    private string _folderStatus = FolderHint;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ImportTablacusCommand))]
    [NotifyPropertyChangedFor(nameof(HasPreview))]
    private ImportPreview? _preview;

    [ObservableProperty]
    private string _previewText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PolicyKeep), nameof(PolicyLetter), nameof(PolicyUnc))]
    private UncPolicy _policy = UncPolicy.KeepAsIs;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ImportBundleCommand))]
    private string _bundlePath = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveRuleCommand))]
    private PathRuleRow? _selectedRule;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveDriveCommand))]
    private DriveMapRow? _selectedDrive;

    public ImportWizardViewModel(ImportService import, ImportWizardMode mode, string logDir)
    {
        _import = import;
        Mode = mode;
        _logDir = logDir;
    }

    public ImportWizardMode Mode { get; }

    public bool IsFirstRun => Mode == ImportWizardMode.FirstRun;

    public bool IsManage => Mode == ImportWizardMode.Manage;

    public string Title => IsFirstRun ? "TND Finder へようこそ" : "取り込みと持ち運び";

    public bool IsStartPage => Page == ImportWizardPage.Start;

    public bool IsTablacusPage => Page == ImportWizardPage.Tablacus;

    public bool IsBundlePage => Page == ImportWizardPage.Bundle;

    public bool IsIdle => !IsBusy;

    public bool ShowBack => !IsStartPage;

    public bool HasPreview => Preview is not null;

    /// <summary>警告 (未加工のパスを含む。画面に見せるだけでログには書かない)。</summary>
    public ObservableCollection<string> Warnings { get; } = new();

    public ObservableCollection<DriveMapRow> Drives { get; } = new();

    public ObservableCollection<PathRuleRow> Rules { get; } = new();

    public bool PolicyKeep
    {
        get => Policy == UncPolicy.KeepAsIs;
        set
        {
            if (value)
            {
                Policy = UncPolicy.KeepAsIs;
            }
        }
    }

    public bool PolicyLetter
    {
        get => Policy == UncPolicy.PreferLetter;
        set
        {
            if (value)
            {
                Policy = UncPolicy.PreferLetter;
            }
        }
    }

    public bool PolicyUnc
    {
        get => Policy == UncPolicy.PreferUnc;
        set
        {
            if (value)
            {
                Policy = UncPolicy.PreferUnc;
            }
        }
    }

    // ---- View が差し込むもの (ダイアログ) ----

    /// <summary>Tablacus のフォルダーを選ぶ (OpenFolderDialog)。キャンセルは null。</summary>
    public Func<string?> PickFolder { get; set; } = () => null;

    /// <summary>読み込む zip を選ぶ (OpenFileDialog)。</summary>
    public Func<string?> PickBundleToOpen { get; set; } = () => null;

    /// <summary>書き出す zip の場所を選ぶ (SaveFileDialog)。</summary>
    public Func<string?> PickBundleToSave { get; set; } = () => null;

    /// <summary>上書きの確認 (OK で true)。</summary>
    public Func<string, bool> Confirm { get; set; } = _ => true;

    /// <summary>取り込み・読み込みを終えた (引数は知らせの文)。View が閉じる。</summary>
    public event EventHandler<string?>? Finished;

    /// <summary>最後に取り込んだ件数 (確認用)。</summary>
    public ImportOutcome? LastOutcome { get; private set; }

    private bool CanAct() => !IsBusy;

    // ---- 始めのページ ----

    /// <summary>
    /// ページを移ったら、前のページの経過の文と失敗の文を消す (どの向きの移動でも同じ)。経過の文 (<see cref="Progress"/>) は 3 つのページが
    /// 同じ 1 行を共有しているので、消さないと、始めのページの「書き出しました。」が次のページに残る (0.2.3 の試用フィードバック K06)。
    /// </summary>
    partial void OnPageChanged(ImportWizardPage value)
    {
        ErrorText = "";
        Progress = "";
    }

    [RelayCommand(CanExecute = nameof(CanAct))]
    private async Task ChooseTablacusAsync()
    {
        Page = ImportWizardPage.Tablacus;
        await LoadDriveMapAsync().ConfigureAwait(true);
    }

    [RelayCommand(CanExecute = nameof(CanAct))]
    private void ChooseBundle() => Page = ImportWizardPage.Bundle;

    [RelayCommand(CanExecute = nameof(CanAct))]
    private void StartEmpty() => Finished?.Invoke(this, null);

    [RelayCommand(CanExecute = nameof(CanAct))]
    private void Back() => Page = ImportWizardPage.Start;

    [RelayCommand(CanExecute = nameof(CanAct))]
    private async Task ExportAsync()
    {
        ErrorText = "";
        if (PickBundleToSave() is not { } path)
        {
            return;
        }
        await RunAsync("書き出しています…", async () =>
        {
            await _import.ExportAsync(path).ConfigureAwait(true);
            Progress = "書き出しました。";
        }, "書き出しに失敗しました。").ConfigureAwait(true);
    }

    // ---- Tablacus ----

    /// <summary>ドライブの対応表を今の割り当てから作る (ページを初めて開いたとき)。</summary>
    internal async Task LoadDriveMapAsync()
    {
        if (_driveMapLoaded)
        {
            return;
        }
        _driveMapLoaded = true;
        try
        {
            var map = await _import.CurrentDriveMapAsync().ConfigureAwait(true);
            Drives.Clear();
            foreach (var (letter, unc) in map.Entries.OrderBy(e => e.Key))
            {
                Drives.Add(new DriveMapRow { Letter = letter + ":", Unc = unc });
            }
        }
        catch (Exception ex)
        {
            _import.Log.Error("import", "ネットワーク ドライブの割り当てを読めませんでした", ex);
        }
    }

    [RelayCommand(CanExecute = nameof(CanAct))]
    private async Task BrowseTablacusAsync()
    {
        if (PickFolder() is not { } dir)
        {
            return;
        }
        TablacusDir = dir;
        await CheckTablacusAsync().ConfigureAwait(true);
    }

    /// <summary>フォルダーを確かめて (ワーカー) 下見を出す。</summary>
    [RelayCommand(CanExecute = nameof(CanAct))]
    private async Task CheckTablacusAsync()
    {
        Preview = null;
        PreviewText = "";
        Warnings.Clear();
        ErrorText = "";
        var dir = PathNormalizer.TrimPath(TablacusDir);
        if (dir.Length == 0)
        {
            FolderStatus = FolderHint;
            return;
        }
        await RunAsync("確認しています…", async () =>
        {
            var check = await _import.CheckTablacusFolderAsync(dir).ConfigureAwait(true);
            if (check == TablacusFolderCheck.NotFound)
            {
                FolderStatus = "このフォルダーに config\\window1.xml が見つかりません。" + FolderHint + "を選んでください。";
                return;
            }
            if (check == TablacusFolderCheck.Unknown)
            {
                FolderStatus = "フォルダーを確認できませんでした (アクセスできない・接続が切れているなど)。場所と権限を確かめてください。";
                return;
            }
            FolderStatus = "Tablacus Explorer の設定が見つかりました。";
            var preview = await _import.PreviewAsync(dir, BuildDriveMap()).ConfigureAwait(true);
            foreach (var w in preview.Warnings)
            {
                Warnings.Add(w);
            }
            PreviewText = $"親タブ {preview.GroupCount}、ペイン {preview.PaneCount}、タブ {preview.TabCount}、" +
                          $"お気に入り {preview.FavoriteCount}、閉じたタブ {preview.ClosedTabCount}、警告 {preview.Warnings.Count} 件";
            Preview = preview;
        }, "Tablacus の設定を読めませんでした。").ConfigureAwait(true);
    }

    private bool CanImportTablacus() => !IsBusy && Preview is not null;

    [RelayCommand(CanExecute = nameof(CanImportTablacus))]
    private async Task ImportTablacusAsync()
    {
        if (IsManage && !Confirm(OverwriteConfirmText))
        {
            return;
        }
        var dir = PathNormalizer.TrimPath(TablacusDir);
        var map = BuildDriveMap();
        var policy = Policy;
        await RunAsync("取り込んでいます…", async () =>
        {
            var outcome = await _import.ImportTablacusAsync(dir, map, policy).ConfigureAwait(true);
            LastOutcome = outcome;
            _finishNotice = WithCaveats($"Tablacus Explorer から取り込みました (親タブ {outcome.Groups}、タブ {outcome.Tabs})", outcome);
        }, "取り込みに失敗しました。").ConfigureAwait(true);
    }

    [RelayCommand(CanExecute = nameof(CanAct))]
    private void AddDrive()
    {
        var row = new DriveMapRow();
        Drives.Add(row);
        SelectedDrive = row;
    }

    private bool CanRemoveDrive() => !IsBusy && SelectedDrive is not null;

    [RelayCommand(CanExecute = nameof(CanRemoveDrive))]
    private void RemoveDrive()
    {
        if (SelectedDrive is { } row)
        {
            Drives.Remove(row);
        }
    }

    /// <summary>表の行から対応表を作る (「K:」「k」「K:\」のどれでもよい。UNC が \\ で始まらない行は使わない)。</summary>
    public DriveMap BuildDriveMap()
    {
        var map = new DriveMap();
        foreach (var row in Drives)
        {
            var letter = (row.Letter ?? "").Trim();
            var unc = PathNormalizer.TrimPath(row.Unc);
            if (letter.Length == 0 || !char.IsAsciiLetter(letter[0]) || !unc.StartsWith(@"\\", StringComparison.Ordinal))
            {
                continue;
            }
            map.Add(letter[0], unc);
        }
        return map;
    }

    // ---- zip ----

    [RelayCommand(CanExecute = nameof(CanAct))]
    private void BrowseBundle()
    {
        if (PickBundleToOpen() is { } path)
        {
            BundlePath = path;
        }
    }

    [RelayCommand(CanExecute = nameof(CanAct))]
    private void AddRule()
    {
        var row = new PathRuleRow();
        Rules.Add(row);
        SelectedRule = row;
    }

    private bool CanRemoveRule() => !IsBusy && SelectedRule is not null;

    [RelayCommand(CanExecute = nameof(CanRemoveRule))]
    private void RemoveRule()
    {
        if (SelectedRule is { } row)
        {
            Rules.Remove(row);
        }
    }

    private bool CanImportBundle() => !IsBusy && BundlePath.Trim().Length > 0;

    [RelayCommand(CanExecute = nameof(CanImportBundle))]
    private async Task ImportBundleAsync()
    {
        if (IsManage && !Confirm(OverwriteConfirmText))
        {
            return;
        }
        var path = PathNormalizer.TrimPath(BundlePath);
        var rules = Rules
            .Where(r => !string.IsNullOrWhiteSpace(r.From))
            .Select(r => (PathNormalizer.TrimPath(r.From), PathNormalizer.TrimPath(r.To)))
            .ToList();
        await RunAsync("読み込んでいます…", async () =>
        {
            var outcome = await _import.ImportBundleAsync(path, rules).ConfigureAwait(true);
            LastOutcome = outcome;
            _finishNotice = WithCaveats($"設定とワークスペースを読み込みました (親タブ {outcome.Groups}、タブ {outcome.Tabs})", outcome);
        }, "読み込みに失敗しました。").ConfigureAwait(true);
    }

    /// <summary>成功の知らせに、置き換えのあとでできなかった手順の文を続ける (置き換えは済んでいるので失敗とは言わない)。</summary>
    private static string WithCaveats(string notice, ImportOutcome outcome) =>
        outcome.Caveats.Count == 0 ? notice : notice + "。" + string.Join("。", outcome.Caveats);

    /// <summary>
    /// 処理の間はボタンを止めて経過を出す。失敗は画面に原因とログの場所を出す (PortableBundleException は文言をそのまま)。
    /// </summary>
    private async Task RunAsync(string progress, Func<Task> work, string failure)
    {
        IsBusy = true;
        Progress = progress;
        ErrorText = "";
        try
        {
            await work().ConfigureAwait(true);
            if (Progress == progress)
            {
                Progress = "";
            }
        }
        catch (PortableBundleException ex)
        {
            _import.Log.Warn("import", $"持ち運びのファイルを読めませんでした ({ex.InnerException?.GetType().Name ?? "形式"})");
            Progress = "";
            ErrorText = ex.Message;
        }
        catch (Exception ex)
        {
            _import.Log.Error("import", failure, ex);
            Progress = "";
            ErrorText = $"{failure}詳細はログ ({Path.Combine(_logDir, "app-" + DateTime.Now.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture) + ".log")}) を確認してください。";
        }
        finally
        {
            IsBusy = false;
        }
        // 閉じる知らせは処理中の印を外してから出す (処理中は画面が閉じるのを止めるため)
        if (_finishNotice is { } notice)
        {
            _finishNotice = null;
            Finished?.Invoke(this, notice);
        }
    }
}
