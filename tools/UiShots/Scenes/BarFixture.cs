using TndFinder.App;
using TndFinder.App.Services;
using TndFinder.App.ViewModels;
using TndFinder.Core.Network;

namespace UiShots.Scenes;

/// <summary>
/// toolbar / statusbar 系の場面が共有する、架空のドライブと接続の状態。
/// 状態は ViewModel に直接入れる (<see cref="DriveBarViewModel.HarnessItems"/>、<see cref="StatusBarViewModel.HarnessChips"/>)。
/// 監視役 (<see cref="DriveHealthMonitor"/>) には何も足さないので、本物の共有にも、TEST-NET の宛先にも触れない。
/// </summary>
internal static class BarFixture
{
    /// <summary>ドライブ文字に割り当てていない UNC の根 (192.0.2.0/24 は文書用の宛先で、どこにも届かない)。</summary>
    public const string UncOnlyRoot = @"\\192.0.2.10\共有_サンプル課";

    /// <summary>ローカル 2 つ + ネットワーク 4 つ (接続・再接続中・切断・未確認) + UNC だけの根 1 つ (接続)。</summary>
    public static List<DriveButtonViewModel> DriveButtons(IconProvider icons)
    {
        var list = new List<DriveButtonViewModel>
        {
            Button(icons, new DriveEntry(@"C:\", DriveType.Fixed, "ローカル ディスク (C:)", FreeBytes: 100L << 30, TotalBytes: 476L << 30), DriveState.Connected),
            Button(icons, new DriveEntry(@"D:\", DriveType.Fixed, "データ (D:)", FreeBytes: 300L << 30, TotalBytes: 931L << 30), DriveState.Connected),
            Button(icons, new DriveEntry(@"K:\", DriveType.Network, "共有 (K:)", Unc: @"\\192.0.2.11\共有_営業"), DriveState.Connected),
            Button(icons, new DriveEntry(@"L:\", DriveType.Network, "共有 (L:)", Unc: @"\\192.0.2.12\共有_経理"), DriveState.Reconnecting),
            Button(icons, new DriveEntry(@"M:\", DriveType.Network, "共有 (M:)", Unc: @"\\192.0.2.13\共有_総務"), DriveState.Disconnected),
            Button(icons, new DriveEntry(@"N:\", DriveType.Network, "共有 (N:)", Unc: @"\\192.0.2.14\共有_資料"), DriveState.Unknown),
            Unc(UncOnlyRoot, DriveState.Connected),
        };
        return list;
    }

    public static DriveButtonViewModel Button(IconProvider icons, DriveEntry entry, DriveState state)
    {
        var vm = new DriveButtonViewModel(entry) { Icon = icons.DriveIcon(entry.Type) };
        Apply(vm, state);
        return vm;
    }

    public static DriveButtonViewModel Unc(string root, DriveState state)
    {
        var vm = new DriveButtonViewModel(new DriveEntry(root, DriveType.Network, DriveBarViewModel.ShareNameOf(root), root), isUncRoot: true);
        Apply(vm, state);
        return vm;
    }

    public static void Apply(DriveButtonViewModel vm, DriveState state)
    {
        vm.IsDown = vm.IsNetwork && state is DriveState.Disconnected or DriveState.Reconnecting;
        vm.IsDisconnected = vm.IsNetwork && state is DriveState.Disconnected;
        vm.DotKind = DriveDot.Of(vm.IsNetwork, state);
        vm.ToolTipText = DriveBarViewModel.ToolTipFor(vm.Entry, state);
    }

    /// <summary>ステータスバーの印: ドライブ文字 4 つ (接続・再接続中・切断・未確認) と UNC だけの根 1 つ (接続)。</summary>
    public static List<DriveChipViewModel> Chips()
    {
        DriveChipViewModel Chip(string root, DriveState state)
        {
            var chip = new DriveChipViewModel(root, StatusBarViewModel.LabelFor(root)) { State = state };
            chip.ToolTipText = $"{chip.Label}: {StatusBarViewModel.StateText(state)}";
            return chip;
        }
        return new List<DriveChipViewModel>
        {
            Chip(@"K:\", DriveState.Connected),
            Chip(@"L:\", DriveState.Reconnecting),
            Chip(@"M:\", DriveState.Disconnected),
            Chip(@"N:\", DriveState.Unknown),
            Chip(UncOnlyRoot, DriveState.Connected),
        };
    }
}
