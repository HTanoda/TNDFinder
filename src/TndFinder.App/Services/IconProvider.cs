using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TndFinder.Core.Paths;
using TndFinder.Core.Workspaces;
using TndFinder.Shell;

namespace TndFinder.App.Services;

/// <summary>
/// タブ・一覧のアイコンの入口。<see cref="ShellIconCache"/> は STA スレッドを 1 本起こすので、
/// 最初に使われるまで作らない (起動時間に入れない)。
/// </summary>
public sealed class IconProvider : IDisposable
{
    private const uint SiidFolder = 3;
    private const uint SiidDriveFixed = 8;
    private const uint SiidDriveNet = 9;
    private const uint SiidDriveRemovable = 7;
    private const uint SiidDriveCd = 11;
    private const uint SiidDesktopPc = 94;
    private const uint SiidFind = 22;
    private const uint ShgsiIcon = 0x000000100;
    private const uint ShgsiSmallIcon = 0x000000001;

    private readonly Lazy<ShellIconCache> _cache = new(() => new ShellIconCache());
    private readonly Dictionary<uint, ImageSource?> _stock = new();

    /// <summary>汎用のフォルダーアイコン (実ファイルに触れない)。</summary>
    public ImageSource FolderIcon => _cache.Value.Default(isDirectory: true);

    /// <summary>汎用のファイルアイコン (実ファイルに触れない)。</summary>
    public ImageSource FileIcon => _cache.Value.Default(isDirectory: false);

    /// <summary>Task 17 以降で一覧が使う本体。</summary>
    public ShellIconCache Cache => _cache.Value;

    /// <summary>
    /// タブのアイコン。PC はコンピューター、ドライブのルートはドライブ、UNC の共有のルートはネットワーク ドライブ、
    /// それ以外は汎用のフォルダー。どれも在庫アイコン (SHGetStockIconInfo、失敗時だけ属性による問い合わせ) で、
    /// ディスクやネットワークには触れない (切断中のドライブでも待たない)。UI スレッドで呼ぶ。
    /// </summary>
    public ImageSource TabIcon(string path) => KindOf(path) switch
    {
        TabIconKind.Pc => Stock(SiidDesktopPc) ?? FolderIcon,
        TabIconKind.Drive => Stock(SiidDriveFixed) ?? FolderIcon,
        TabIconKind.Share => Stock(SiidDriveNet) ?? FolderIcon,
        TabIconKind.Search => Stock(SiidFind) ?? StockFolderIcon,
        // 在庫のフォルダーアイコンなら ShellIconCache (STA スレッド) を起こさずに済む (起動時間に入れない)
        _ => Stock(SiidFolder) ?? FolderIcon,
    };

    /// <summary>
    /// タブにすぐ出すアイコン (Task 20d 修正ラウンド 1)。<see cref="TabIcon"/> と同じだが、特別な場所 (デスクトップ・ダウンロード・shell: など) は
    /// null: 本当のアイコンは <see cref="SpecialIconAsync"/> で後から引く (汎用のフォルダーアイコンは出さない)。UI スレッドで呼ぶ。
    /// </summary>
    public ImageSource? ImmediateTabIcon(string path) => KindOf(path) == TabIconKind.Special ? null : TabIcon(path);

    /// <summary>
    /// 特別な場所の本当のアイコン (<see cref="ShellIconCache.GetSpecialAsync"/>、STA スレッド)。引けなければ null。
    /// 完了はスレッドプールで返るので、呼び出し側が UI スレッドへ戻す。
    /// </summary>
    public Task<ImageSource?> SpecialIconAsync(string path) => _cache.Value.GetSpecialAsync(path, CancellationToken.None);

    // 既知フォルダーの種類ごとの絵 (SetKnownFolders が取り終えてから UI スレッドで入れ替える)。UI スレッドだけが触る。
    private IReadOnlyDictionary<KnownFolderKind, ImageSource> _knownIcons = new Dictionary<KnownFolderKind, ImageSource>();
    private int _knownVersion;

    /// <summary>既知フォルダー 6 つの実パスの表 (J06、設計書 4.3)。起動のあとに 1 回 <see cref="SetKnownFolders"/> で入る。それまでは空。UI スレッドで読む。</summary>
    public KnownFolderTable KnownFolders { get; private set; } = KnownFolderTable.Empty;

    /// <summary><see cref="SetKnownFolders"/> の絵を取り終えた (UI スレッド。1 回の差し込みに 1 回)。開いている行のアイコンを引き直す合図。</summary>
    public event Action? KnownFoldersChanged;

    /// <summary>取り終えた既知フォルダーの絵の数 (0〜6。起動のログに数だけを書く。UI スレッドで読む)。</summary>
    internal int KnownIconCount => _knownIcons.Count;

    /// <summary>
    /// 既知フォルダーの表を入れる (UI スレッドで呼ぶ)。6 つの絵をアイコンの STA スレッドで取り (登録と imageres だけを見て、フォルダーには触れない)、
    /// 取り終えたら UI スレッドで絵を入れ替えて <see cref="KnownFoldersChanged"/> を 1 回上げる。続けて呼んだら、最後の 1 回だけが上がる。
    /// </summary>
    public void SetKnownFolders(KnownFolderTable table)
    {
        ArgumentNullException.ThrowIfNull(table);
        KnownFolders = table;
        var version = ++_knownVersion;
        _ = LoadKnownIconsAsync(version, System.Windows.Threading.Dispatcher.CurrentDispatcher);
    }

    private async Task LoadKnownIconsAsync(int version, System.Windows.Threading.Dispatcher dispatcher)
    {
        var loaded = new Dictionary<KnownFolderKind, ImageSource>();
        foreach (var kind in Enum.GetValues<KnownFolderKind>())
        {
            try
            {
                if (await _cache.Value.GetKnownFolderAsync(kind, CancellationToken.None).ConfigureAwait(false) is { } image)
                {
                    loaded[kind] = image;
                }
            }
            catch (Exception)
            {
                // 引けなかった種類は、ふつうのフォルダーの絵のまま (後からの取得 UpgradeAsync がもう一度試す)
            }
        }
        _ = dispatcher.BeginInvoke(() =>
        {
            if (version != _knownVersion)
            {
                return;
            }
            _knownIcons = loaded;
            KnownFoldersChanged?.Invoke();
        });
    }

    /// <summary>
    /// <paramref name="path"/> が表の既知フォルダーで、その絵を取り終えていれば、その絵 (どこから引いても同じインスタンス)。それ以外は null。
    /// 文字列の比較と辞書を引くだけ (フォルダーに触れない)。UI スレッドで呼ぶ。
    /// </summary>
    public ImageSource? KnownFolderIcon(string? path) =>
        KnownFolders.Find(path) is { } kind && _knownIcons.TryGetValue(kind, out var image) ? image : null;

    /// <summary>
    /// 後から取る本当の絵: 特別な名前 (デスクトップ・ダウンロード・shell: など) なら <see cref="SpecialIconAsync"/>、表の既知フォルダーなら
    /// <see cref="ShellIconCache.GetKnownFolderAsync"/>、どちらでもなければ null。UI スレッドで呼ぶ (表を読む)。完了はスレッドプールで返る。
    /// </summary>
    public Task<ImageSource?> UpgradeAsync(string path)
    {
        if (IsSpecialLocation(path))
        {
            return SpecialIconAsync(path);
        }
        if (KnownFolders.Find(path) is { } kind)
        {
            return _cache.Value.GetKnownFolderAsync(kind, CancellationToken.None);
        }
        return Task.FromResult<ImageSource?>(null);
    }

    /// <summary>タブのアイコンが情報を持つか: <see cref="IsInformativeTabIcon"/> か、表の既知フォルダー。UI スレッドで呼ぶ。</summary>
    public bool IsInformative(string? path) => IsInformativeTabIcon(path) || KnownFolders.Find(path) is not null;

    /// <summary>
    /// タブ・お気に入り・ツリー・一覧に共通の流れ (設計書 4.3): 表の既知フォルダーの絵があれば、それを返す。無ければ <paramref name="immediate"/> を返し、
    /// 特別な名前か表の既知フォルダーのときだけ <see cref="UpgradeAsync"/> を取りに行く。取れたら UI スレッドで、<paramref name="stillShowing"/> が
    /// true (その行がまだ同じパスを出している) のときだけ <paramref name="apply"/> を呼ぶ。ふつうのフォルダーではアイコンの STA スレッドを起こさない。UI スレッドで呼ぶ。
    /// </summary>
    internal ImageSource? Resolve(string path, ImageSource? immediate, Func<bool> stillShowing, Action<ImageSource> apply)
    {
        if (KnownFolderIcon(path) is { } known)
        {
            return known;
        }
        if (IsSpecialLocation(path) || KnownFolders.Find(path) is not null)
        {
            _ = UpgradeIntoAsync(path, stillShowing, apply);
        }
        return immediate;
    }

    private async Task UpgradeIntoAsync(string path, Func<bool> stillShowing, Action<ImageSource> apply)
    {
        var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        ImageSource? image;
        try
        {
            image = await UpgradeAsync(path).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 引けなかった: 即時の絵のまま
            return;
        }
        if (image is null)
        {
            return;
        }
        _ = dispatcher.BeginInvoke(() =>
        {
            if (stillShowing())
            {
                apply(image);
            }
        });
    }

    /// <summary>
    /// <see cref="KnownFoldersChanged"/> での引き直し: 表の既知フォルダーならその絵。表から外れた既知フォルダーの絵 (特別な名前を除く) は
    /// <paramref name="immediate"/> に戻す。それ以外は <paramref name="current"/> のまま。UI スレッドで呼ぶ。
    /// </summary>
    internal ImageSource? Relookup(string path, ImageSource? current, Func<ImageSource?> immediate)
    {
        if (KnownFolderIcon(path) is { } known)
        {
            return known;
        }
        if (current is not null && !IsSpecialLocation(path) && _knownIcons.Values.Contains(current))
        {
            return immediate();
        }
        return current;
    }

    /// <summary>アプリの <see cref="IconProvider"/> (App の外 = デザイナーや確認用のハーネスでは、代わりの 1 つ)。</summary>
    internal static IconProvider Current => (Application.Current as App)?.Icons ?? Fallback.Value;

    private static readonly Lazy<IconProvider> Fallback = new(() => new IconProvider());

    /// <summary>
    /// タブのアイコンが情報を持つか (Task 20d): PC・ドライブのルート・UNC の共有のルート・特別な場所 (デスクトップ・ダウンロード・
    /// shell: など)・検索。普通のフォルダー (汎用のフォルダーアイコン) だけが false。パスの文字列だけで決める (ディスクに触れない)。
    /// </summary>
    public static bool IsInformativeTabIcon(string? path) => KindOf(path) != TabIconKind.Folder;

    /// <summary>在庫のフォルダーアイコン (ShellIconCache の STA スレッドを起こさない)。UI スレッドで呼ぶ。</summary>
    public ImageSource StockFolderIcon => Stock(SiidFolder) ?? FolderIcon;

    /// <summary>ドライブの種類ごとの在庫アイコン (ドライブには触れない)。UI スレッドで呼ぶ。</summary>
    public ImageSource DriveIcon(DriveType type) => type switch
    {
        DriveType.Network => Stock(SiidDriveNet),
        DriveType.Removable => Stock(SiidDriveRemovable),
        DriveType.CDRom => Stock(SiidDriveCd),
        _ => Stock(SiidDriveFixed),
    } ?? StockFolderIcon;

    internal enum TabIconKind
    {
        Folder,
        Pc,
        Drive,
        Share,

        /// <summary>特別な場所 (デスクトップ・ダウンロード・shell:・CLSID など。PC と検索を除く)。</summary>
        Special,

        /// <summary>検索結果 (search: / search-ms:)。</summary>
        Search,
    }

    /// <summary>特別な場所 (PC・検索を除く) のパスか。</summary>
    internal static bool IsSpecialLocation(string? path) => KindOf(path) == TabIconKind.Special;

    internal static TabIconKind KindOf(string? path)
    {
        var p = PathNormalizer.TrimPath(path);
        if (string.Equals(p, WorkspaceService.PcPath, StringComparison.OrdinalIgnoreCase))
        {
            return TabIconKind.Pc;
        }
        if (TndFinder.Core.Paths.PathNormalizer.Classify(p) == TndFinder.Core.Paths.PathKind.Special)
        {
            return p.StartsWith("search:", StringComparison.OrdinalIgnoreCase) || p.StartsWith("search-ms:", StringComparison.OrdinalIgnoreCase)
                ? TabIconKind.Search
                : TabIconKind.Special;
        }
        var t = p.TrimEnd('\\', '/');
        if (t.Length == 2 && char.IsAsciiLetter(t[0]) && t[1] == ':')
        {
            return TabIconKind.Drive;
        }
        if (t.StartsWith(@"\\", StringComparison.Ordinal))
        {
            var parts = t.Split('\\', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2)
            {
                return TabIconKind.Share;
            }
        }
        return TabIconKind.Folder;
    }

    public void Dispose()
    {
        if (_cache.IsValueCreated)
        {
            _cache.Value.Dispose();
        }
    }

    private ImageSource? Stock(uint siid)
    {
        if (_stock.TryGetValue(siid, out var hit))
        {
            return hit;
        }
        ImageSource? image = null;
        var info = new StockIconInfo { Size = (uint)Marshal.SizeOf<StockIconInfo>() };
        if (SHGetStockIconInfo(siid, ShgsiIcon | ShgsiSmallIcon, ref info) == 0 && info.Icon != IntPtr.Zero)
        {
            try
            {
                var bmp = Imaging.CreateBitmapSourceFromHIcon(info.Icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                bmp.Freeze();
                image = bmp;
            }
            catch (Exception)
            {
                // 引けなければ汎用のフォルダーで代える (呼び出し側)
                image = null;
            }
            finally
            {
                DestroyIcon(info.Icon);
            }
        }
        _stock[siid] = image;
        return image;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StockIconInfo
    {
        public uint Size;
        public IntPtr Icon;
        public int SysImageIndex;
        public int IconIndex;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string Path;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetStockIconInfo(uint siid, uint flags, ref StockIconInfo info);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr icon);
}
