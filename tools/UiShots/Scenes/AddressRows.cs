using System.Windows;
using TndFinder.App;
using TndFinder.App.Controls;
using TndFinder.App.Services;
using TndFinder.App.ViewModels;
using TndFinder.App.Views;

namespace UiShots.Scenes;

/// <summary>
/// アドレスの行の、場面の共通の口 (R09)。窓の上の行 (アクティブなペインのアクティブなタブ。ViewModel は <see cref="TabViewModel.Breadcrumb"/>) と、
/// ペインの中の行 (ViewModel は <see cref="TabViewModel.PaneBreadcrumb"/>) を、口ごとに分ける (1 つの口の返す先を黙って替えない。設計書 2026-12-03 の 7.2)。
/// </summary>
internal static class AddressRows
{
    public static FrameworkElement TopRow(Window window) => (FrameworkElement)window.FindName("TopAddressRow")!;

    public static BreadcrumbBar TopBar(Window window) => (BreadcrumbBar)window.FindName("TopBreadcrumb")!;

    public static FilterField TopFilter(Window window) => (FilterField)window.FindName("TopFilter")!;

    public static FrameworkElement PaneRow(PaneView view) => (FrameworkElement)view.FindName("AddressRow")!;

    public static BreadcrumbBar PaneBar(PaneView view) => (BreadcrumbBar)view.FindName("Breadcrumb")!;

    public static FilterField PaneFilter(PaneView view) => (FilterField)view.FindName("Filter")!;

    public static BreadcrumbViewModel TopVm(TabViewModel tab) => tab.Breadcrumb;

    public static BreadcrumbViewModel PaneVm(TabViewModel tab) => tab.PaneBreadcrumb;

    /// <summary>
    /// 設定「ペインごとのアドレス欄も出す」を <paramref name="on"/> にして、設定画面と同じ道 (<see cref="SettingsScope.Bars"/>) で全部のペインへ反映する。
    /// 戻り値は前の値。共有の窓で使う場面は、終わりに <c>finally</c> でこの値へ戻す (戻し忘れると、後の場面が残りで結果を変える)。
    /// </summary>
    public static bool SetPaneRows(MainViewModel main, MainWindow window, bool on)
    {
        var before = main.Settings.Features.PaneAddressRows;
        main.Settings.Features.PaneAddressRows = on;
        new SettingsApplier(main.Settings, main, window, null, null).Apply(SettingsScope.Bars);
        Ui.Pump();
        return before;
    }
}
