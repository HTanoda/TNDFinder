using System.Runtime.InteropServices;

namespace TndFinder.Shell.Tests;

/// <summary>
/// 自分の項目の印の形 (0.2.4 Task 2 の修正 1)。メニューは作るだけで表示しない (<c>CreatePopupMenu</c> → <see cref="ShellContextMenuHost.AppendCustom"/> →
/// <c>GetMenuItemInfo</c> で種類と状態を読む → <c>DestroyMenu</c>)。
/// </summary>
public sealed class ShellContextMenuHostMarkTests
{
    private const uint MiimState = 0x00000001;
    private const uint MiimFtype = 0x00000100;
    private const uint MftRadioCheck = 0x00000200;
    private const uint MfsChecked = 0x00000008;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MenuItemInfo
    {
        public uint cbSize;
        public uint fMask;
        public uint fType;
        public uint fState;
        public uint wID;
        public IntPtr hSubMenu;
        public IntPtr hbmpChecked;
        public IntPtr hbmpUnchecked;
        public IntPtr dwItemData;
        public IntPtr dwTypeData;
        public uint cch;
        public IntPtr hbmpItem;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyMenu(IntPtr hMenu);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "GetMenuItemInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMenuItemInfo(IntPtr hMenu, uint item, [MarshalAs(UnmanagedType.Bool)] bool byPosition, ref MenuItemInfo info);

    /// <summary>項目を足したメニューの、位置 0.. の (ラジオの種類か、印が付いているか) を返す。</summary>
    private static List<(bool Radio, bool Checked)> Marks(params CustomMenuItem[] items)
    {
        var hmenu = CreatePopupMenu();
        Assert.NotEqual(IntPtr.Zero, hmenu);
        try
        {
            ShellContextMenuHost.AppendCustom(hmenu, items, new List<Action>());
            var result = new List<(bool, bool)>();
            for (uint i = 0; i < items.Length; i++)
            {
                var info = new MenuItemInfo { cbSize = (uint)Marshal.SizeOf<MenuItemInfo>(), fMask = MiimFtype | MiimState };
                Assert.True(GetMenuItemInfo(hmenu, i, true, ref info), $"GetMenuItemInfo {i} (Win32 {Marshal.GetLastPInvokeError()})");
                result.Add(((info.fType & MftRadioCheck) != 0, (info.fState & MfsChecked) != 0));
            }
            return result;
        }
        finally
        {
            DestroyMenu(hmenu);
        }
    }

    [Fact]
    public void CheckKind_Check_DrawsCheckMark_NotRadio()
    {
        var marks = Marks(new CustomMenuItem("隠しファイルを表示", () => { }) { Checked = true, CheckKind = MenuCheckKind.Check });
        Assert.Equal((false, true), marks[0]);
    }

    [Fact]
    public void Default_Checked_StaysRadio()
    {
        var item = new CustomMenuItem("詳細", () => { }) { Checked = true };
        Assert.Equal(MenuCheckKind.Radio, item.CheckKind);
        Assert.Equal((true, true), Marks(item)[0]);
    }

    [Fact]
    public void Unchecked_HasNoMark_EitherKind()
    {
        var marks = Marks(
            new CustomMenuItem("一覧", () => { }),
            new CustomMenuItem("隠しファイルを表示", () => { }) { CheckKind = MenuCheckKind.Check });
        Assert.Equal((false, false), marks[0]);
        Assert.Equal((false, false), marks[1]);
    }

    /// <summary>無効の親の行 (「PC」での「グループ化」。0.2.4 Task 5) は灰色。有効の親の行は灰色でない。</summary>
    [Fact]
    public void DisabledSubmenuParent_IsGrayed()
    {
        // MF_GRAYED (0x1)。ほかの無効の行 (MF_STRING) と同じ印。MFS_DISABLED (0x2) は付けない
        const uint MfsGrayed = 0x00000001;
        var children = new[] { new CustomMenuItem("(なし)", () => { }) { Checked = true } };
        var hmenu = CreatePopupMenu();
        Assert.NotEqual(IntPtr.Zero, hmenu);
        try
        {
            ShellContextMenuHost.AppendCustom(hmenu, new[]
            {
                CustomMenuItem.Submenu("グループ化", children) with { Enabled = false },
                CustomMenuItem.Submenu("並べ替え", children),
            }, new List<Action>());
            var states = new List<uint>();
            for (uint i = 0; i < 2; i++)
            {
                var info = new MenuItemInfo { cbSize = (uint)Marshal.SizeOf<MenuItemInfo>(), fMask = MiimState };
                Assert.True(GetMenuItemInfo(hmenu, i, true, ref info), $"GetMenuItemInfo {i} (Win32 {Marshal.GetLastPInvokeError()})");
                states.Add(info.fState & MfsGrayed);
            }
            Assert.Equal(MfsGrayed, states[0]);
            Assert.Equal(0u, states[1]);
        }
        finally
        {
            DestroyMenu(hmenu);
        }
    }
}
