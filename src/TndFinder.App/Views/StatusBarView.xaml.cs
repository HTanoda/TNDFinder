using System.Windows.Controls;

namespace TndFinder.App.Views;

/// <summary>ステータスバー (表示だけ。中身は <see cref="ViewModels.StatusBarViewModel"/>)。</summary>
public partial class StatusBarView : UserControl
{
    public StatusBarView()
    {
        InitializeComponent();
    }
}
