using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TndFinder.App.Services;
using TndFinder.App.Views;
using static UiShots.Scenes.PaneChecks;
using static UiShots.Scenes.Probe;

namespace UiShots.Scenes;

/// <summary>
/// 確認のダイアログ (<see cref="ConfirmDialog"/>、ui-refresh Task 9、設計 5.12) の場面が共有する、作り方と測り方。
/// <para>
/// ダイアログは出さない (<c>Show</c> / <c>ShowDialog</c> はモーダルのループに入り、窓をアクティブにして利用者の入力のフォーカスを奪う)。
/// 窓 (<see cref="ConfirmDialog"/>) は作るだけで HWND を持たせず、中身の根 (<c>Root</c>) を窓から外して、どこにも表示しないまま
/// 測って並べて (<see cref="UIElement.Measure"/> / <see cref="UIElement.Arrange"/>) 画像にする。根の Resources にスタイルがあるので、外しても見た目は同じ。
/// 窓の枠とタイトルバー (OS が描く) は写らない。中身の幅は 420 (窓の幅) から OS の枠の分を引いた約 404 で並べる (実際の枠の幅は要手動確認)。
/// </para>
/// </summary>
internal static class ConfirmChecks
{
    /// <summary>見えているペインの一覧から、名前が <paramref name="name"/> の項目を持つ一覧 (一覧が持っているアイコン・種類・サイズ・更新日時を使う)。</summary>
    public static TndFinder.App.ViewModels.FileListViewModel ListWith(SceneContext context, string name) =>
        context.Main.ActiveGroup!.Panes.Select(p => p.ActiveTab?.List).First(l => l is not null && l.Items.Any(i => i.Name == name))!;

    public static TndFinder.Core.Dialogs.DeleteTarget TargetOf(TndFinder.App.ViewModels.FileItemViewModel item) =>
        new(item.Name, item.IsDirectory, item.Attributes);

    /// <summary>
    /// 本物の削除の前に必ず通す (final F13): <paramref name="path"/> が、このハーネスの今回の作業フォルダー (<c>%TEMP%\TndFinder-UiShots-&lt;12 桁&gt;</c>。
    /// データの置き場所 <see cref="AppPaths.DataDir"/> をその下の data へ向けたフォルダー) の中にあり、確認用のフォルダー (一覧が見ている) の外で、
    /// ネットワークのパス・<c>\\?\</c> でないこと。%TEMP% の下というだけでは通さない。
    /// </summary>
    public static bool IsInHarnessWorkFolder(SceneContext context, string path, out string detail)
    {
        var temp = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
        var work = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetDirectoryName(context.Fixture.Root)!));
        var full = Path.GetFullPath(path);
        var workName = Path.GetFileName(work);
        var workShape = System.Text.RegularExpressions.Regex.IsMatch(workName, "^TndFinder-UiShots-[0-9a-f]{12}$");
        var workInTemp = string.Equals(Path.GetDirectoryName(work), temp, StringComparison.OrdinalIgnoreCase);
        var dataInWork = AppPaths.IsOverridden
                         && string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppPaths.DataDir)), Path.Combine(work, "data"), StringComparison.OrdinalIgnoreCase);
        var local = !full.StartsWith(@"\\", StringComparison.Ordinal);
        var underWork = full.StartsWith(work + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        var outsideFixture = !full.StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(context.Fixture.Root)) + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);
        detail = $"作業フォルダー {workName} (形 {workShape}、%TEMP% の直下 {workInTemp}、データの置き場所はその下 {dataInWork})、ローカル {local}、その中 {underWork}、確認用のフォルダーの外 {outsideFixture}";
        return workShape && workInTemp && dataInWork && local && underWork && outsideFixture;
    }

    /// <summary>窓の幅 420 から OS の固定の枠 (左右 8 ずつ) を引いた、中身の幅の目安 (DIP)。</summary>
    public const double ContentWidth = 404;

    /// <summary>
    /// ダイアログを作り、宣言を確かめてから中身を外して並べ、画像にして書く。主張 (宣言・色・大きさ) はここでまとめて行う。
    /// <paramref name="extra"/> は場面ごとの主張 (中身の根と画像を受け取る)。
    /// </summary>
    public static void Shoot(SceneContext context, ConfirmRequest request, string? part, Action<ConfirmDialog, FrameworkElement, BitmapSource>? extra = null)
    {
        var callsBefore = HarnessDialogs.Instance.ConfirmCalls;
        var dialog = new ConfirmDialog(request);
        try
        {
            // 宣言の確認 (本物のフォーカスは動かさない。実際に最初にフォーカスが来るかは要手動確認)
            Isolation.Check(ReferenceEquals(dialog.InitialFocusTarget, dialog.ActionButton),
                "最初のフォーカスの宣言は実行する側 (FocusManager.FocusedElement = ActionButton)");
            Isolation.Check(dialog.ActionButton.IsDefault && (request.CancelLabel is null || dialog.CancelButton.IsCancel),
                $"Enter = 実行する側 (IsDefault {dialog.ActionButton.IsDefault}) / Esc = キャンセル (IsCancel {dialog.CancelButton.IsCancel})");
            Isolation.Check(dialog.ShowInTaskbar == false && dialog.ResizeMode == ResizeMode.NoResize && dialog.SizeToContent == SizeToContent.Height
                    && dialog.Width == 420 && dialog.WindowStartupLocation == WindowStartupLocation.CenterOwner,
                $"窓: タスクバーに出さない / 大きさは変えられない / 高さは中身に合わせる / 幅 {dialog.Width} / 親の中央 ({dialog.WindowStartupLocation})");
            Isolation.Check(new System.Windows.Interop.WindowInteropHelper(dialog).Handle == IntPtr.Zero && !dialog.IsVisible,
                "ダイアログは HWND を持たず、表示していない (モーダルのループに入っていない)");

            var root = dialog.Root;
            dialog.Content = null;
            root.Measure(new Size(ContentWidth, double.PositiveInfinity));
            root.Arrange(new Rect(0, 0, ContentWidth, root.DesiredSize.Height));
            root.UpdateLayout();
            // 画素の主張は窓の DPI のデバイス px で (UseLayoutRounding が線をデバイス px に合わせるので、1 px の線を厳密に読める)。PNG は 96 DPI
            var scale = VisualTreeHelper.GetDpi(root).DpiScaleY;
            var bmp = Render(root, scale);

            CheckLook(dialog, root, bmp, scale, request, context.HighContrast);
            extra?.Invoke(dialog, root, bmp);
            context.WriteImage(Render(root, 1), part);
        }
        finally
        {
            dialog.Close();
        }
        Isolation.Check(HarnessDialogs.Instance.ConfirmCalls == callsBefore && HarnessDialogs.IsInstalled,
            "場面の間に確認の口は呼ばれず、差し替えのまま");
        // 窓 (メインの窓) が画面外で、前面に出ていないことも確かめ直す
        Isolation.CheckOffScreen(context.Window, "確認のダイアログの場面の後");
    }

    private static RenderTargetBitmap Render(FrameworkElement root, double scale)
    {
        var w = (int)Math.Round(root.ActualWidth * scale);
        var h = (int)Math.Round(root.ActualHeight * scale);
        var bmp = new RenderTargetBitmap(Math.Max(1, w), Math.Max(1, h), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bmp.Render(root);
        return bmp;
    }

    /// <summary>面と帯の色、帯の上の線、ボタンの順・大きさ・角丸・色。画素は <paramref name="scale"/> 倍のデバイス px で読む。</summary>
    private static void CheckLook(ConfirmDialog dialog, FrameworkElement root, BitmapSource bmp, double scale, ConfirmRequest request, bool highContrast)
    {
        Point D(double x, double y) => new(x * scale, y * scale);
        // 名前の付いた要素は窓のフィールドから引く (根を窓から外したので、根の FindName は窓の名前の範囲に届かない)
        var band = dialog.ButtonBand;
        var content = dialog.ContentArea;
        var bandTop = Offset(band, root).Y;
        var lineRow = Math.Round(bandTop * scale);

        // 面 (Surface): 中身の左上の余白の中 / 帯 (Base): 帯の左端の余白の中 / 線 (Stroke): 帯の上端の 1 デバイス px
        CheckPixel(bmp, D(6, 6), ColorOf("Tnd.Surface"), "面は Surface");
        CheckPixel(bmp, D(6, bandTop + band.ActualHeight / 2), ColorOf("Tnd.Base"), "下の帯は Base");
        // 帯の線は帯の地 (枠の内側だけ) の外なので、根の Surface の上に 1 回重なる
        CheckPixel(bmp, new Point(6 * scale, lineRow), ColorOn("Tnd.Stroke", "Tnd.Surface"), "帯の上の線は Surface の上の Stroke");
        CheckPixel(bmp, new Point(6 * scale, lineRow + 1), ColorOf("Tnd.Base"), "線の下は Base (線は 1 デバイス px)");
        CheckPixel(bmp, new Point(6 * scale, lineRow - 1), ColorOf("Tnd.Surface"), "線の上は Surface");
        Isolation.Check(Is(band.Background, "Tnd.Base") && Is(band.BorderBrush, "Tnd.Stroke") && band.BorderThickness == new Thickness(0, 1, 0, 0)
                && Is(root is Panel p ? p.Background : null, "Tnd.Surface") && content.ActualHeight > 0,
            $"要素: 帯 {Describe(band.Background)} / 線 {Describe(band.BorderBrush)} {band.BorderThickness} / 面 {Describe((root as Panel)?.Background)}");

        var action = dialog.ActionButton;
        var cancel = dialog.CancelButton;
        CheckButton(action, "実行する側");
        CheckFocusRing(action, "Tnd.OnAccent", "Tnd.Accent", "実行する側");
        if (request.CancelLabel is not null)
        {
            CheckFocusRing(cancel, "Tnd.AccentRing", "Tnd.Base", "キャンセル");
        }
        var actionLeft = Offset(action, root).X;
        var actionRight = actionLeft + action.ActualWidth;
        if (request.CancelLabel is not null)
        {
            CheckButton(cancel, "キャンセル");
            var cancelLeft = Offset(cancel, root).X;
            var cancelRight = cancelLeft + cancel.ActualWidth;
            var bandPadding = band.Padding.Right;
            Isolation.Check(actionRight <= cancelLeft && Math.Abs(cancelRight - (ContentWidth - bandPadding)) < 0.5,
                $"ボタンは右寄せで「{action.Content}」「{cancel.Content}」の順 (実行 {actionLeft:0.#}-{actionRight:0.#}、キャンセル {cancelLeft:0.#}-{cancelRight:0.#}、右端 {ContentWidth - bandPadding})");
            Isolation.Check(Equals(cancel.Content, request.CancelLabel) && IsTransparent(cancel.Background) && Is(cancel.Foreground, "Tnd.Text1"),
                $"キャンセル: 「{cancel.Content}」、地なし (帯の Base が見える。ホバーは半透明の Hover が Base に重なる)、文字 {Describe(cancel.Foreground)}");
            CheckPixel(bmp, D(cancelLeft + 6, Offset(cancel, root).Y + cancel.ActualHeight / 2), ColorOf("Tnd.Base"), "キャンセルの中は帯の Base");
            CheckPixel(bmp, new Point((cancelLeft + cancel.ActualWidth / 2) * scale, Math.Round(Offset(cancel, root).Y * scale)), ColorOn("Tnd.Stroke", "Tnd.Base"),
                "キャンセルの枠 (上端の 1 デバイス px) は帯の Base の上の Stroke");
        }
        else
        {
            Isolation.Check(cancel.Visibility == Visibility.Collapsed && dialog.IsNotice && !action.IsCancel,
                "知らせ: ボタンは 1 つ (押しても Esc でも閉じるだけ。IsCancel と DialogResult を組み合わせない)");
        }
        Isolation.Check(Equals(action.Content, request.ActionLabel) && Is(action.Background, "Tnd.Accent") && Is(action.Foreground, "Tnd.OnAccent"),
            $"実行する側: 「{action.Content}」、地 {Describe(action.Background)} (Accent)、文字 {Describe(action.Foreground)} (OnAccent)");
        CheckPixel(bmp, D(actionLeft + 6, Offset(action, root).Y + action.ActualHeight / 2), ColorOf("Tnd.Accent"), "実行する側の塗りは Accent");

        Isolation.Check(dialog.Title == request.Title, $"タイトル「{dialog.Title}」");
        var message = dialog.MessageText;
        var warning = dialog.WarningMark;
        Isolation.Check(message.Text == request.Message && Is(message.Foreground, "Tnd.Text1"), $"本文「{message.Text.Replace('\n', ' ')}」(Text1)");
        Isolation.Check((warning.Visibility == Visibility.Visible) == request.IsWarning,
            $"警告の印は {(request.IsWarning ? "出る" : "出ない")} (Visibility {warning.Visibility}、色 {Describe(warning.Foreground)})");
        CheckFolder(dialog, root, request);

        if (IsDarkSurface(root) && !highContrast)
        {
            CheckNoWhite(dialog, root, bmp, scale);
        }
    }

    /// <summary>
    /// final F8: キーボードのフォーカスの輪。ボタンの FocusVisualStyle (WPF がキーボードでフォーカスが来たときだけ描く) に、ボタンの縁の 2 内側・
    /// 太さ 2・角丸 4 の輪があり、色が <paramref name="ringKey"/> であること。輪だけを、ボタンの地 (<paramref name="fillKey"/>) の上に
    /// ボタンと同じ大きさで並べて画像にし、左の縁から 3 の画素が輪の色であることも見る (本物のフォーカスは動かさない。実際に出るかは要手動確認)。
    /// </summary>
    private static void CheckFocusRing(Button button, string ringKey, string fillKey, string label)
    {
        if (!Isolation.Check(button.FocusVisualStyle is not null, $"{label}: キーボードのフォーカスの輪 (FocusVisualStyle) がある"))
        {
            return;
        }
        var visual = new Control { Style = button.FocusVisualStyle };
        var host = new Grid { Background = (Brush)Application.Current.Resources[fillKey], Width = button.ActualWidth, Height = button.ActualHeight };
        host.Children.Add(visual);
        host.Measure(new Size(host.Width, host.Height));
        host.Arrange(new Rect(0, 0, host.Width, host.Height));
        host.UpdateLayout();
        var ring = visual.Template?.FindName("Ring", visual) as Border;
        Isolation.Check(ring is not null && Is(ring.BorderBrush, ringKey) && ring.BorderThickness == new Thickness(2) && ring.Margin == new Thickness(2)
                && ring.CornerRadius == new CornerRadius(4),
            $"{label}: 輪は {ringKey}・太さ 2・縁の 2 内側・角丸 4 ({Describe(ring?.BorderBrush)}、{ring?.BorderThickness}、{ring?.Margin}、{ring?.CornerRadius})");
        var bmp = new RenderTargetBitmap((int)Math.Round(host.Width), (int)Math.Round(host.Height), 96, 96, PixelFormats.Pbgra32);
        bmp.Render(host);
        CheckPixel(bmp, new Point(3, host.Height / 2), ColorOn(ringKey, fillKey), $"{label}: 輪の画素 (左の縁から 3) は {fillKey} の上の {ringKey}");
        CheckPixel(bmp, new Point(host.Width / 2, host.Height / 2), ColorOf(fillKey), $"{label}: 輪の内側はボタンの地 ({fillKey}) のまま");
    }

    /// <summary>
    /// Task 5 F2: 対象の入っているフォルダーの行。削除の確認では本文のすぐ下に 1 行 (Text2・末尾を「…」で省略・切れたらホバーで全文)、
    /// 項目 (1 個の 4 行 / 複数の名前) より上、中身の左右の余白 (24) の内側。ほかの確認・知らせでは出ない。
    /// </summary>
    private static void CheckFolder(ConfirmDialog dialog, FrameworkElement root, ConfirmRequest request)
    {
        var folder = dialog.FolderText;
        if (request.Folder is null)
        {
            Isolation.Check(folder.Visibility == Visibility.Collapsed, "フォルダーの行は出ない (削除の確認ではない)");
            return;
        }
        // 本文の段 (警告の印と本文の DockPanel) の下端から測る (警告の印があると段は本文より高い)
        var message = (FrameworkElement)dialog.MessageText.Parent;
        var top = Offset(folder, root).Y;
        var messageBottom = Offset(message, root).Y + message.ActualHeight;
        FrameworkElement below = dialog.ItemPanel.Visibility == Visibility.Visible ? dialog.ItemPanel : dialog.NamesPanel;
        var belowTop = Offset(below, root).Y;
        var left = Offset(folder, root).X;
        var right = left + folder.ActualWidth;
        var lineHeight = folder.FontFamily.LineSpacing * folder.FontSize;
        // 修正 T8: 収まらないパスは頭を「…\」にして、いちばん下のフォルダーまで見える形に省く (省いたときだけツールチップに全文)
        var lastFolder = request.Folder.TrimEnd('\\').Split('\\')[^1];
        var full = folder.Text == ConfirmDialog.FolderPrefix + request.Folder;
        var shortened = folder.Text.StartsWith(ConfirmDialog.FolderPrefix + "…\\", StringComparison.Ordinal) && folder.Text.EndsWith("\\" + lastFolder, StringComparison.Ordinal)
                        && request.Folder.EndsWith(folder.Text[(ConfirmDialog.FolderPrefix.Length + 1)..], StringComparison.Ordinal);
        Isolation.Check(folder.Visibility == Visibility.Visible && (full ? folder.ToolTip is null : shortened && Equals(folder.ToolTip, request.Folder))
                && Is(folder.Foreground, "Tnd.Text2") && folder.TextWrapping == TextWrapping.NoWrap,
            $"フォルダーの行「{folder.Text}」: Text2・1 行・{(full ? "そのまま (ツールチップなし)" : "頭を省いていちばん下のフォルダー「" + lastFolder + "」まで見える・ツールチップに全文")}");
        Isolation.Check(top >= messageBottom && top - messageBottom <= 8.5 && top + folder.ActualHeight <= belowTop
                && folder.ActualHeight < lineHeight * 1.5 && Math.Abs(left - 24) < 0.5 && right <= ContentWidth - 24 + 0.5,
            $"フォルダーの行の位置: 本文の下 {top - messageBottom:0.#}、項目の上 ({top + folder.ActualHeight:0.#} ≦ {belowTop:0.#})、高さ {folder.ActualHeight:0.#} (1 行)、左 {left:0.#}〜右 {right:0.#}");
        var needed = Measure(folder);
        Isolation.Check(!TndFinder.Core.Layout.TextFit.IsClipped(needed, folder.ActualWidth),
            $"フォルダーの行: 文字の幅 {needed:0.#} / 欄の幅 {folder.ActualWidth:0.#} (末尾の「…」で切れていない)");
    }

    private static double Measure(TextBlock block)
    {
        var copy = new TextBlock { Text = block.Text, FontFamily = block.FontFamily, FontSize = block.FontSize, FontWeight = block.FontWeight };
        copy.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return copy.DesiredSize.Width;
    }

    private static bool IsDarkSurface(FrameworkElement root) =>
        ((root as Panel)?.Background as SolidColorBrush)?.Color is { } c && c.R + c.G + c.B < 3 * 128;

    /// <summary>ダークで白い所が無い (各チャンネル 0xF8 以上の画素が 0。項目のアイコンの中は数えない: シェルのアイコンは白を含む)。</summary>
    private static void CheckNoWhite(ConfirmDialog dialog, FrameworkElement root, BitmapSource bmp, double scale)
    {
        var icon = dialog.ItemIcon;
        var iconAt = icon.ActualWidth > 0 ? Offset(icon, root) : default;
        var iconRect = icon.ActualWidth > 0
            ? new Rect(iconAt.X * scale, iconAt.Y * scale, icon.ActualWidth * scale, icon.ActualHeight * scale)
            : Rect.Empty;
        var stride = bmp.PixelWidth * 4;
        var px = new byte[stride * bmp.PixelHeight];
        bmp.CopyPixels(px, stride, 0);
        var white = 0;
        for (var y = 0; y < bmp.PixelHeight; y++)
        {
            for (var x = 0; x < bmp.PixelWidth; x++)
            {
                if (!iconRect.IsEmpty && iconRect.Contains(new Point(x + 0.5, y + 0.5)))
                {
                    continue;
                }
                var i = y * stride + x * 4;
                // Text1 (ダーク #F2F3F5) の文字より明るい画素 = 白い地や白い文字
                if (px[i] >= 0xF8 && px[i + 1] >= 0xF8 && px[i + 2] >= 0xF8)
                {
                    white++;
                }
            }
        }
        Isolation.Check(white == 0, $"ダーク: 白い画素 (#F8F8F8 以上。Text1 の #F2F3F5 より明るい) が無い ({white} 画素、アイコンの中は除く)");
    }

    private static void CheckButton(Button button, string label)
    {
        var chrome = (Border)button.Template.FindName("Chrome", button);
        Isolation.Check(Math.Abs(button.ActualHeight - 32) < 0.01 && button.MinWidth == 96 && button.ActualWidth >= 96 && chrome.CornerRadius == new CornerRadius(6),
            $"{label}: 高さ {button.ActualHeight} / 最小の幅 {button.MinWidth} (幅 {button.ActualWidth:0.#}) / 角丸 {chrome.CornerRadius.TopLeft}");
    }

    /// <summary>1 個のとき: アイコン (32)・名前 (Text1、SemiBold、末尾を省略 + ツールチップ)・種類・サイズ・更新日時 (Text2) の 4 行。</summary>
    public static void CheckSingleItem(ConfirmDialog dialog, FrameworkElement root, ConfirmItemDetail item)
    {
        var panel = dialog.ItemPanel;
        var names = dialog.NamesPanel;
        var icon = dialog.ItemIcon;
        var name = dialog.ItemName;
        var rows = new[] { dialog.ItemName, dialog.ItemType, dialog.ItemSize, dialog.ItemModified };
        var shown = rows.Where(r => r.Visibility == Visibility.Visible).ToArray();
        var tops = shown.Select(r => Offset(r, root).Y).ToArray();
        Isolation.Check(panel.Visibility == Visibility.Visible && names.Visibility == Visibility.Collapsed && shown.Length == 4
                && tops.Zip(tops.Skip(1), (a, b) => b > a).All(x => x),
            $"1 個: 4 行 ({string.Join(" / ", shown.Select(r => r.Text))})、上から順");
        Isolation.Check(icon.Source is not null && icon.Width == 32 && icon.Height == 32, $"1 個: アイコン 32 ({icon.Width}x{icon.Height}、{(icon.Source is null ? "無い" : "有る")})");
        Isolation.Check(name.Text == item.Name && Equals(name.ToolTip, item.Name) && name.FontWeight == FontWeights.SemiBold
                && name.TextTrimming == TextTrimming.CharacterEllipsis && Is(name.Foreground, "Tnd.Text1"),
            $"1 個: 名前「{name.Text}」SemiBold・Text1・末尾を省略・ツールチップ");
        Isolation.Check(rows.Skip(1).All(r => Is(r.Foreground, "Tnd.Text2")), "1 個: 種類・サイズ・更新日時は Text2");
    }

    /// <summary>複数のとき: 先頭から 3 個の名前、「ほか N 個」、注意の 1 行。</summary>
    public static void CheckSeveral(ConfirmDialog dialog, IReadOnlyList<string> expectedNames, int more, string? note)
    {
        var panel = dialog.NamesPanel;
        var list = dialog.NamesList;
        var moreText = dialog.MoreText;
        var noteText = dialog.NoteText;
        var shownNames = Descendants<TextBlock>(list).Select(t => t.Text).ToArray();
        Isolation.Check(panel.Visibility == Visibility.Visible && shownNames.SequenceEqual(expectedNames),
            $"複数: 名前 {shownNames.Length} 個 ({string.Join(" / ", shownNames)})");
        Isolation.Check(moreText.Visibility == Visibility.Visible && moreText.Text == $"ほか {more} 個" && Is(moreText.Foreground, "Tnd.Text2"),
            $"複数: 「{moreText.Text}」(Text2)");
        Isolation.Check(note is null ? noteText.Visibility == Visibility.Collapsed : noteText.Visibility == Visibility.Visible && noteText.Text == note,
            $"注意の 1 行: 「{(noteText.Visibility == Visibility.Visible ? noteText.Text : "なし")}」");
    }
}
