using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TndFinder.Core.Paths;
using Vanara.Windows.Shell;

namespace TndFinder.Shell;

/// <summary>
/// 一覧に出す小さいアイコン (16px) を引いてキャッシュする。
/// <para>
/// 問い合わせは専用の STA スレッド 1 本に直列化する。キーは「拡張子 (小文字)」「フォルダー」で、
/// <c>SHGFI_USEFILEATTRIBUTES</c> により実ファイルには触れない (ネットワーク先を開かない)。
/// 例外として <c>.exe</c> <c>.lnk</c> <c>.ico</c> <c>.url</c> は項目ごとに絵が違うため実パスで引くが、
/// ローカルの固定ディスク (<c>DRIVE_FIXED</c> / <c>DRIVE_RAMDISK</c>) にあるときだけ。UNC・ネットワークドライブでは拡張子の汎用アイコン。
/// ただし .lnk は、そこでもリンクのファイルだけを読み、行き先の種類 (フォルダー / 拡張子) の絵に矢印を重ねる (行き先には触れない)。
/// 特別な場所の項目 (<c>::{CLSID}</c> など) は parsing name の PIDL で引く。
/// フォルダーは phase 1 では常に汎用のフォルダーアイコン (desktop.ini のカスタムアイコンは見ない)。
/// </para>
/// 返す <see cref="ImageSource"/> はすべて <see cref="Freezable.Freeze"/> 済みで、どのスレッドからでも使える。
/// </summary>
public sealed class ShellIconCache : IDisposable
{
    private static readonly HashSet<string> PerFileExtensions = new(StringComparer.OrdinalIgnoreCase) { ".exe", ".lnk", ".ico", ".url" };

    private readonly ConcurrentDictionary<string, ImageSource> _cache = new(StringComparer.Ordinal);
    private readonly BlockingCollection<WorkItem> _queue = new();
    private readonly Thread _worker;
    private readonly ManualResetEventSlim _defaultsReady = new(false);
    private ImageSource? _defaultFolder;
    private ImageSource? _defaultFile;

    private sealed class WorkItem
    {
        public required string Key { get; init; }
        public required Func<ImageSource?> Load { get; init; }
        public required TaskCompletionSource<ImageSource> Completion { get; init; }
        public required CancellationToken Token { get; init; }

        /// <summary>引けなかったら汎用アイコンではなく null で答える (特別な場所のタブ: 汎用のフォルダーを出さないため)。</summary>
        public bool NullIfMissing { get; init; }
    }

    public ShellIconCache()
    {
        _worker = new Thread(WorkerLoop) { IsBackground = true, Name = "TndFinder.ShellIconCache" };
        _worker.SetApartmentState(ApartmentState.STA);
        _worker.Start();
    }

    /// <summary>
    /// 汎用のフォルダー / ファイルのアイコン。ワーカーが起動直後に最初の仕事として引き、以後は同じインスタンスを返す。
    /// 属性指定だけの問い合わせなのでディスク・ネットワークには触れず、待ちは起動直後の一瞬だけ。
    /// </summary>
    public ImageSource Default(bool isDirectory)
    {
        _defaultsReady.Wait();
        return isDirectory ? _defaultFolder! : _defaultFile!;
    }

    public Task<ImageSource> GetAsync(string pathOrParsingName, bool isDirectory, uint attributes, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var path = PathNormalizer.TrimPath(pathOrParsingName);
        var (key, load) = Plan(path, isDirectory, attributes);

        if (_cache.TryGetValue(key, out var hit))
        {
            return Task.FromResult(hit);
        }

        var item = new WorkItem
        {
            Key = key,
            Load = load,
            Completion = new TaskCompletionSource<ImageSource>(TaskCreationOptions.RunContinuationsAsynchronously),
            Token = ct,
        };
        if (ct.CanBeCanceled)
        {
            var registration = ct.Register(static s => ((WorkItem)s!).Completion.TrySetCanceled(((WorkItem)s!).Token), item);
            item.Completion.Task.ContinueWith(_ => registration.Dispose(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        try
        {
            _queue.Add(item, CancellationToken.None);
        }
        catch (InvalidOperationException)
        {
            // Dispose 後。汎用アイコンで答える。
            item.Completion.TrySetResult(Default(isDirectory));
        }
        return item.Completion.Task;
    }

    /// <summary>
    /// 特別な場所 (デスクトップ・ダウンロード・<c>shell:</c> の既知のフォルダー、ごみ箱・コントロールパネル・<c>::{CLSID}</c>) の本当のアイコン
    /// (Task 20d 修正ラウンド 1)。既知のフォルダーは登録 (HKLM の FolderDescriptions の Icon。例: imageres.dll,-183) から引き、
    /// フォルダーそのもの (リダイレクト先がネットワークでも) には触れない。仮想フォルダーは CLSID の PIDL で引く (ディスクに触れない)。
    /// 引けなければ null (汎用のフォルダーアイコンでは答えない)。問い合わせはこのクラスの STA スレッドで行う。
    /// </summary>
    public async Task<ImageSource?> GetSpecialAsync(string special, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var name = (special ?? string.Empty).Trim();
        // デスクトップとダウンロードは、既知フォルダーの取得と同じ物 (同じインスタンス) に行き着かせる。
        if (name == "デスクトップ")
        {
            return await GetKnownFolderAsync(KnownFolderKind.Desktop, ct).ConfigureAwait(false);
        }
        if (name == "ダウンロード")
        {
            return await GetKnownFolderAsync(KnownFolderKind.Downloads, ct).ConfigureAwait(false);
        }
        var key = "\0known:" + name.ToUpperInvariant();
        if (_cache.TryGetValue(key, out var hit))
        {
            return hit;
        }
        var item = new WorkItem
        {
            Key = key,
            Load = () => LoadSpecial(name),
            Completion = new TaskCompletionSource<ImageSource>(TaskCreationOptions.RunContinuationsAsynchronously),
            Token = ct,
            NullIfMissing = true,
        };
        try
        {
            _queue.Add(item, CancellationToken.None);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
        return await item.Completion.Task.ConfigureAwait(false);
    }

    /// <summary>
    /// 既知フォルダーの登録 (HKLM の FolderDescriptions\{ID}) の Icon の値を読む関数。値が無ければ null (控えの表を使う)。
    /// 読めなかった (権限など) ときは例外のまま上げ、ワーカーが「引けなかった」(null・キャッシュしない) として扱う。
    /// テストだけが差し替える。製品のコードは触らない。
    /// </summary>
    internal Func<Guid, string?> FolderIconResourceReader { get; set; } = ReadFolderIconFromRegistry;

    /// <summary>
    /// 登録に値が無い PC のための控え。どれも imageres.dll のリソース番号 (2026-11-16 に開発機の登録で確かめた値)。
    /// </summary>
    private static string FallbackIconResource(KnownFolderKind kind) => kind switch
    {
        KnownFolderKind.Desktop => @"%SystemRoot%\system32\imageres.dll,-183",
        KnownFolderKind.Downloads => @"%SystemRoot%\system32\imageres.dll,-184",
        KnownFolderKind.Documents => @"%SystemRoot%\system32\imageres.dll,-112",
        KnownFolderKind.Pictures => @"%SystemRoot%\system32\imageres.dll,-113",
        KnownFolderKind.Music => @"%SystemRoot%\system32\imageres.dll,-108",
        KnownFolderKind.Videos => @"%SystemRoot%\system32\imageres.dll,-189",
        _ => "",
    };

    /// <summary>
    /// 既知フォルダーの本当のアイコン。絵は種類だけで決まり (登録の Icon の値、無ければ控えの表)、
    /// フォルダーそのもの (リダイレクト先が届かない共有でも) には触れない。引けなければ null。
    /// 問い合わせはこのクラスの STA スレッドで行う。キーは <c>"\0known:" + 種類</c>。
    /// </summary>
    public async Task<ImageSource?> GetKnownFolderAsync(KnownFolderKind kind, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var key = "\0known:" + kind;
        if (_cache.TryGetValue(key, out var hit))
        {
            return hit;
        }
        var item = new WorkItem
        {
            Key = key,
            Load = () => LoadKnownFolder(kind),
            Completion = new TaskCompletionSource<ImageSource>(TaskCreationOptions.RunContinuationsAsynchronously),
            Token = ct,
            NullIfMissing = true,
        };
        try
        {
            _queue.Add(item, CancellationToken.None);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
        return await item.Completion.Task.ConfigureAwait(false);
    }

    private ImageSource? LoadKnownFolder(KnownFolderKind kind)
    {
        var registered = FolderIconResourceReader(KnownPaths.FolderIdOf(kind));
        if (registered is { Length: > 0 } && LoadIconResource(Environment.ExpandEnvironmentVariables(registered)) is { } image)
        {
            return image;
        }
        return LoadIconResource(Environment.ExpandEnvironmentVariables(FallbackIconResource(kind)));
    }

    private static string? ReadFolderIconFromRegistry(Guid id)
    {
        using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\FolderDescriptions\{" + id.ToString("D").ToUpperInvariant() + "}");
        return key?.GetValue("Icon") as string;
    }

    /// <summary>特別な場所の名前・parsing name から 16 px のアイコン (ワーカー)。</summary>
    private static ImageSource? LoadSpecial(string name)
    {
        if (name.StartsWith("::{", StringComparison.Ordinal))
        {
            return LoadByParsingName(name);
        }
        if (KnownPaths.TryResolve(name, out var parsing) && parsing.StartsWith("::{", StringComparison.Ordinal))
        {
            return LoadByParsingName(parsing);
        }
        var canonical = name switch
        {
            _ when name.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) => name["shell:".Length..].Split('\\', 2)[0].Trim(),
            _ => "",
        };
        return canonical.Length == 0 || KnownFolderIconResource(canonical) is not { } resource ? null : LoadIconResource(resource);
    }

    /// <summary>既知のフォルダーの登録 (Name が <paramref name="canonical"/>) の Icon の値 (環境変数は展開済み)。無ければ null。</summary>
    private static string? KnownFolderIconResource(string canonical)
    {
        using var root = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\FolderDescriptions");
        if (root is null)
        {
            return null;
        }
        foreach (var id in root.GetSubKeyNames())
        {
            using var k = root.OpenSubKey(id);
            if (k?.GetValue("Name") is string n && string.Equals(n, canonical, StringComparison.OrdinalIgnoreCase))
            {
                return k.GetValue("Icon") is string icon && icon.Length > 0 ? Environment.ExpandEnvironmentVariables(icon) : null;
            }
        }
        return null;
    }

    /// <summary>"ファイル,番号" (番号が負ならリソース ID) の小さいアイコン。システムの DLL を読むだけ。</summary>
    private static ImageSource? LoadIconResource(string resource)
    {
        var comma = resource.LastIndexOf(',');
        if (comma <= 0 || !int.TryParse(resource[(comma + 1)..].Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var index))
        {
            return null;
        }
        var file = resource[..comma].Trim().Trim('"');
        var small = new IntPtr[1];
        return NativeMethods.ExtractIconEx(file, index, null, small, 1) == 0 ? null : FromHIcon(small[0]);
    }

    public void Dispose()
    {
        _queue.CompleteAdding();
        _worker.Join(TimeSpan.FromSeconds(2));
    }

    private (string Key, Func<ImageSource?> Load) Plan(string path, bool isDirectory, uint attributes)
    {
        if (isDirectory)
        {
            return ("\0dir", () => LoadByAttributes("folder", NativeMethods.FILE_ATTRIBUTE_DIRECTORY));
        }

        var kind = PathNormalizer.Classify(path);
        if (kind == PathKind.Special)
        {
            return ("\0special:" + path.ToUpperInvariant(), () => LoadByParsingName(path));
        }

        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (PerFileExtensions.Contains(ext) && kind == PathKind.Absolute && LocalFixedDriveCheck(path))
        {
            return ("\0file:" + path.ToUpperInvariant(), () => LoadByRealPath(path) ?? LoadByAttributes("file" + ext, NativeMethods.FILE_ATTRIBUTE_NORMAL));
        }
        if (ext == ".lnk" && kind is PathKind.Absolute or PathKind.Unc)
        {
            // 共有・USB の .lnk: 行き先には触れず、リンクのファイルだけを読む (開くときの W02 と同じ読み方)。
            // 行き先の種類 (フォルダー / 行き先の拡張子) の汎用の絵に矢印を重ねる。読めないリンクは今までどおり .lnk の汎用の絵。
            // shortcut: 行き先が .exe / .ico でも、その本当の絵ではなく種類の汎用の絵。行き先を開かないための割り切り。
            return ("\0lnk:" + path.ToUpperInvariant(), () => ShellLaunch.LinkTargetOf(path) switch
            {
                { IsDirectory: true } => Shared("\0dirlink", () => LoadByAttributes("folder", NativeMethods.FILE_ATTRIBUTE_DIRECTORY, NativeMethods.SHGFI_LINKOVERLAY)),
                { } target when Path.GetExtension(target.Path).ToLowerInvariant() is var targetExt =>
                    Shared("\0lnkext:" + targetExt, () => LoadByAttributes("file" + targetExt, NativeMethods.FILE_ATTRIBUTE_NORMAL, NativeMethods.SHGFI_LINKOVERLAY)),
                _ => Shared("ext:.lnk", () => LoadByAttributes("file.lnk", NativeMethods.FILE_ATTRIBUTE_NORMAL)),
            });
        }

        var fileAttributes = attributes == 0 ? NativeMethods.FILE_ATTRIBUTE_NORMAL : attributes & ~NativeMethods.FILE_ATTRIBUTE_DIRECTORY;
        return ("ext:" + ext, () => LoadByAttributes("file" + ext, fileAttributes == 0 ? NativeMethods.FILE_ATTRIBUTE_NORMAL : fileAttributes));
    }

    /// <summary>キャッシュに在ればそれを、無ければ引いて入れた物を返す (ワーカー)。引けなければ null (入れない)。</summary>
    private ImageSource? Shared(string key, Func<ImageSource?> load) =>
        _cache.TryGetValue(key, out var hit) ? hit : load() is { } image ? _cache.GetOrAdd(key, image) : null;

    /// <summary>ローカルの固定ディスクかを見る関数。テストだけが差し替える (共有に在る .lnk の形を作るため)。製品のコードは触らない。</summary>
    internal Func<string, bool> LocalFixedDriveCheck { get; set; } = IsLocalFixedDrive;

    private static bool IsLocalFixedDrive(string path)
    {
        var root = PathNormalizer.RootOf(path);
        if (root == null)
        {
            return false;
        }
        var type = NativeMethods.GetDriveType(root);
        return type is NativeMethods.DRIVE_FIXED or NativeMethods.DRIVE_RAMDISK;
    }

    private static ImageSource LoadDefaultSafe(string fakeName, uint attributes)
    {
        try
        {
            return LoadByAttributes(fakeName, attributes) ?? Blank();
        }
        catch (Exception)
        {
            return Blank();
        }
    }

    private void WorkerLoop()
    {
        // 最初の仕事: 汎用アイコン。以後ワーカー上で Default() を呼んでも待たない。
        _defaultFolder = LoadDefaultSafe("folder", NativeMethods.FILE_ATTRIBUTE_DIRECTORY);
        _defaultFile = LoadDefaultSafe("file", NativeMethods.FILE_ATTRIBUTE_NORMAL);
        _defaultsReady.Set();

        foreach (var item in _queue.GetConsumingEnumerable())
        {
            if (item.Completion.Task.IsCompleted)
            {
                continue;
            }
            if (item.Token.IsCancellationRequested)
            {
                item.Completion.TrySetCanceled(item.Token);
                continue;
            }
            if (_cache.TryGetValue(item.Key, out var hit))
            {
                item.Completion.TrySetResult(hit);
                continue;
            }

            ImageSource? image = null;
            try
            {
                image = item.Load();
            }
            catch (Exception)
            {
                // ワーカーを落とさない (落ちるとプロセスごと終わる)。引けなかった扱いにする。
                image = null;
            }

            if (image == null && item.NullIfMissing)
            {
                item.Completion.TrySetResult(null!);
                continue;
            }
            if (image == null)
            {
                // 引けなかったものはキャッシュせず (次回また試す)、汎用アイコンを返す。
                image = item.Key == "\0dir" ? _defaultFolder! : _defaultFile!;
                item.Completion.TrySetResult(image);
                continue;
            }

            image = _cache.GetOrAdd(item.Key, image);
            item.Completion.TrySetResult(image);
        }
    }

    private static ImageSource? LoadByAttributes(string fakeName, uint attributes, uint extraFlags = 0)
    {
        var info = new NativeMethods.SHFILEINFOW();
        var ok = NativeMethods.SHGetFileInfo(
            fakeName,
            attributes,
            ref info,
            (uint)Marshal.SizeOf<NativeMethods.SHFILEINFOW>(),
            NativeMethods.SHGFI_ICON | NativeMethods.SHGFI_SMALLICON | NativeMethods.SHGFI_USEFILEATTRIBUTES | extraFlags);
        return ok == IntPtr.Zero ? null : FromHIcon(info.hIcon);
    }

    private static ImageSource? LoadByRealPath(string path)
    {
        var info = new NativeMethods.SHFILEINFOW();
        var ok = NativeMethods.SHGetFileInfo(
            path,
            0,
            ref info,
            (uint)Marshal.SizeOf<NativeMethods.SHFILEINFOW>(),
            NativeMethods.SHGFI_ICON | NativeMethods.SHGFI_SMALLICON);
        return ok == IntPtr.Zero ? null : FromHIcon(info.hIcon);
    }

    private static ImageSource? LoadByParsingName(string parsingName)
    {
        using var item = new ShellItem(parsingName);
        var info = new NativeMethods.SHFILEINFOW();
        var ok = NativeMethods.SHGetFileInfo(
            item.PIDL.DangerousGetHandle(),
            0,
            ref info,
            (uint)Marshal.SizeOf<NativeMethods.SHFILEINFOW>(),
            NativeMethods.SHGFI_PIDL | NativeMethods.SHGFI_ICON | NativeMethods.SHGFI_SMALLICON);
        return ok == IntPtr.Zero ? null : FromHIcon(info.hIcon);
    }

    private static ImageSource? FromHIcon(IntPtr hIcon)
    {
        if (hIcon == IntPtr.Zero)
        {
            return null;
        }
        try
        {
            var source = Imaging.CreateBitmapSourceFromHIcon(hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        finally
        {
            NativeMethods.DestroyIcon(hIcon);
        }
    }

    private static ImageSource Blank()
    {
        var pixels = new byte[16 * 16 * 4];
        var bitmap = BitmapSource.Create(16, 16, 96, 96, PixelFormats.Bgra32, null, pixels, 16 * 4);
        bitmap.Freeze();
        return bitmap;
    }
}
