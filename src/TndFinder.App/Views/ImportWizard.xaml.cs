using System.ComponentModel;
using System.Windows;
using Microsoft.Win32;
using TndFinder.App.ViewModels;

namespace TndFinder.App.Views;

/// <summary>
/// 取り込みの画面 (初回起動のウィザードと「取り込みと持ち運び」)。ダイアログ (フォルダー・zip の選択、上書きの確認) を
/// ViewModel に差し込み、取り込みを終えたら閉じる。処理の間は閉じない。
/// </summary>
public partial class ImportWizard : Window
{
    private readonly ImportWizardViewModel _vm;

    public ImportWizard(ImportWizardViewModel vm)
    {
        _vm = vm;
        InitializeComponent();
        DataContext = vm;
        vm.PickFolder = PickFolder;
        vm.PickBundleToOpen = PickBundleToOpen;
        vm.PickBundleToSave = PickBundleToSave;
        vm.Confirm = text => Services.Dialogs.Current.Confirm(new Services.ConfirmRequest(text) { Title = Title, ActionLabel = "上書き", Owner = this });
        vm.Finished += OnFinished;
        Closing += OnClosing;
        Closed += (_, _) => vm.Finished -= OnFinished;
    }

    /// <summary>取り込み・読み込みを終えて閉じたときの知らせの文 (「空で始める」・閉じるは null)。</summary>
    public string? ResultNotice { get; private set; }

    /// <summary>取り込み・読み込みを終えて閉じたか。</summary>
    public bool Completed { get; private set; }

    private void OnFinished(object? sender, string? notice)
    {
        ResultNotice = notice;
        Completed = notice is not null;
        if (IsLoaded)
        {
            Close();
        }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_vm.IsBusy)
        {
            e.Cancel = true; // 置き換えの途中で閉じない
        }
    }

    private string? PickFolder()
    {
        var dialog = new OpenFolderDialog
        {
            Title = ImportWizardViewModel.FolderHint,
            Multiselect = false,
        };
        return dialog.ShowDialog(this) == true ? dialog.FolderName : null;
    }

    private string? PickBundleToOpen()
    {
        var dialog = new OpenFileDialog
        {
            Title = "設定とワークスペースのファイルを選ぶ",
            Filter = "TND Finder の設定とワークスペース (*.zip)|*.zip|すべてのファイル (*.*)|*.*",
            CheckFileExists = true,
        };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    private string? PickBundleToSave()
    {
        var dialog = new SaveFileDialog
        {
            Title = "設定とワークスペースを書き出す",
            Filter = "TND Finder の設定とワークスペース (*.zip)|*.zip",
            FileName = "TndFinder-" + DateTime.Now.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture) + ".zip",
            AddExtension = true,
            DefaultExt = ".zip",
            OverwritePrompt = true,
        };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }
}
