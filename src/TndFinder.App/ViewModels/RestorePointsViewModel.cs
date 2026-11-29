using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TndFinder.App.Services;

namespace TndFinder.App.ViewModels;

/// <summary>復元ポイントの一覧の 1 行 (「yyyy/MM/dd HH:mm  理由」)。</summary>
public sealed class RestorePointItem
{
    public RestorePointItem(RestorePoint point)
    {
        Point = point;
        Text = $"{point.TakenAt.ToLocalTime().ToString("yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture)}  {ReasonLabel(point.Reason)}";
    }

    public RestorePoint Point { get; }

    public string Text { get; }

    /// <summary>理由の表示名。知らない理由はそのまま出す。</summary>
    public static string ReasonLabel(string reason) => reason switch
    {
        AutosaveService.ReasonPeriodic => "定期",
        AutosaveService.ReasonExit => "終了時",
        AutosaveService.ReasonBeforeRestore => "復元前",
        AutosaveService.ReasonBeforeImport => "取り込み前",
        AutosaveService.ReasonBeforeImportBundle => "持ち運びの読み込み前",
        AutosaveService.ReasonImport => "取り込み",
        _ => reason,
    };
}

/// <summary>
/// 「復元ポイントから戻す」の画面 (<see cref="Views.RestorePointsWindow"/>)。一覧の読み込みと戻す処理は
/// <see cref="AutosaveService"/> (SQLite はワーカー、置き換えは UI スレッド)。新しい順に並べ、最新を選んでおく。
/// </summary>
public sealed partial class RestorePointsViewModel : ObservableObject
{
    public const string ConfirmText = "選んだ時点の作業場 (親タブ・タブ・お気に入り) に戻します。今の作業場は「復元前」の復元ポイントとして残るので、あとから戻せます。";

    private readonly AutosaveService _autosave;
    private readonly MainViewModel _main;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RestoreCommand))]
    private RestorePointItem? _selected;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RestoreCommand))]
    private bool _isBusy = true;

    [ObservableProperty]
    private string _message = "読み込んでいます…";

    public RestorePointsViewModel(AutosaveService autosave, MainViewModel main)
    {
        _autosave = autosave;
        _main = main;
    }

    public ObservableCollection<RestorePointItem> Items { get; } = new();

    /// <summary>戻し終えた (引数は true)。View が閉じる (キャンセルは View の IsCancel で閉じる)。</summary>
    public event EventHandler<bool>? Finished;

    /// <summary>一覧を読む (画面を開いたときに 1 回)。</summary>
    public async Task LoadAsync()
    {
        IsBusy = true;
        try
        {
            var points = await _autosave.ListAsync().ConfigureAwait(true);
            Items.Clear();
            foreach (var p in points)
            {
                Items.Add(new RestorePointItem(p));
            }
            Selected = Items.FirstOrDefault();
            Message = Items.Count == 0 ? "復元ポイントはまだありません。" : ConfirmText;
        }
        catch (Exception ex)
        {
            _main.Log.Error("restore", "復元ポイントの一覧を読めませんでした", ex);
            Message = "復元ポイントの一覧を読めませんでした。詳細はログを確認してください。";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanRestore() => !IsBusy && Selected is not null;

    [RelayCommand(CanExecute = nameof(CanRestore))]
    private async Task RestoreAsync()
    {
        if (Selected is not { } item)
        {
            return;
        }
        IsBusy = true;
        Message = "戻しています…";
        var ok = await _autosave.RestoreAsync(item.Point.Id, _main).ConfigureAwait(true);
        IsBusy = false;
        if (ok)
        {
            _main.StatusBar.ShowTransient($"{item.Text} の復元ポイントから戻しました", 10);
            Finished?.Invoke(this, true);
            return;
        }
        Message = "戻せませんでした。詳細はログを確認してください。";
    }
}
