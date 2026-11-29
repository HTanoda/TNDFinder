using System.Collections.Immutable;
using System.Globalization;
using System.Windows.Threading;
using TndFinder.Core.Logging;
using TndFinder.Core.Network;
using TndFinder.Core.Paths;

namespace TndFinder.App.Services;

/// <summary>
/// ドライブ 1 つ。<see cref="Root"/> は正規形の <c>C:\</c>。<see cref="Name"/> は「ボリューム名 (C:)」の形 (読み終えるまでは種類の既定名)。
/// 空き容量は準備のできたローカル ドライブだけ (ネットワーク ドライブは計算しない)。
/// </summary>
public sealed record DriveEntry(string Root, DriveType Type, string Name, string? Unc = null, long? FreeBytes = null, long? TotalBytes = null)
{
    /// <summary>「C:」の形。</summary>
    public string Letter => Root.TrimEnd('\\');

    public bool IsNetwork => Type == DriveType.Network;
}

/// <summary>
/// ドライブの一覧 (ツリーとドライブバーが読む 1 つの一覧)。
/// <para>
/// 読み方: ワーカーで <see cref="Source"/> (既定 = <c>DriveInfo.GetDrives</c> と種類だけ) を呼び、ネットワーク ドライブの root を
/// 監視役に <see cref="DriveHealthMonitor.Track"/> してから仮の一覧を出す。続けて 1 台ずつ <see cref="Labeler"/>
/// (ボリューム名・空き容量・UNC) を呼び、名前を差し替える。UI スレッドは <c>DriveInfo</c> に触れない。
/// </para>
/// <para>
/// 読み直し: <see cref="RequestRefresh"/> (WM_DEVICECHANGE から) は 500 ms まとめてから <see cref="Refresh"/>。読み直しの間に古い回の結果が
/// 届いても世代番号で捨てる。読み直しの仮の一覧では、同じ root・種類の前の名前を残す (名前がちらつかないように)。
/// </para>
/// <see cref="Drives"/> と <see cref="Changed"/> は UI スレッドだけ。
/// </summary>
public sealed class DriveCatalog
{
    private const string Module = "drives";

    private readonly DriveHealthMonitor _monitor;
    private readonly AppLog _log;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _debounce;
    // 不変の配列。差し替えるだけで、中身は誰も書き換えない (UI スレッドの列挙とワーカーが競合しない)。
    private ImmutableArray<DriveEntry> _drives = ImmutableArray<DriveEntry>.Empty;
    private int _generation;
    private bool _started;

    public DriveCatalog(DriveHealthMonitor monitor, AppLog log, Dispatcher dispatcher)
    {
        _monitor = monitor;
        _log = log;
        _dispatcher = dispatcher;
        _debounce = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromMilliseconds(500) };
        _debounce.Tick += (_, _) =>
        {
            _debounce.Stop();
            Refresh();
        };
    }

    /// <summary>ドライブの一覧 (ワーカーで呼ぶ)。名前は種類の既定名。確認用ハーネスが差し替えられるように公開している。</summary>
    public Func<IReadOnlyList<DriveEntry>> Source { get; set; } = ReadSystemDrives;

    /// <summary>ドライブ 1 つの名前・空き容量を引く (ワーカーで呼ぶ)。</summary>
    public Func<DriveEntry, DriveEntry> Labeler { get; set; } = LabelSystemDrive;

    /// <summary>今の一覧 (文字の順)。UI スレッドで読む。</summary>
    public IReadOnlyList<DriveEntry> Drives => _drives;  // ImmutableArray (不変)。差し替わるだけで、取得済みの列挙は壊れない

    /// <summary>一度でも一覧を出したか。</summary>
    public bool IsLoaded { get; private set; }

    /// <summary>読み直しを始めた回数 (確認用)。</summary>
    public int RefreshCount { get; private set; }

    /// <summary>一覧が変わった (仮の一覧・名前の差し替え・読み直し)。UI スレッドで上がる。</summary>
    public event EventHandler? Changed;

    /// <summary>まだ読んでいなければ読む (ツリー・ドライブバーが見えたとき)。</summary>
    public void EnsureLoaded()
    {
        if (!_started)
        {
            Refresh();
        }
    }

    /// <summary>WM_DEVICECHANGE など: 500 ms まとめてから読み直す (一度も読んでいなければ何もしない)。</summary>
    public void RequestRefresh()
    {
        if (!_started)
        {
            return;
        }
        _debounce.Stop();
        _debounce.Start();
    }

    /// <summary>すぐに読み直す (UI スレッド)。</summary>
    public void Refresh()
    {
        _started = true;
        RefreshCount++;
        var gen = ++_generation;
        var source = Source;
        var labeler = Labeler;
        var previous = _drives;
        _ = Task.Run(() => Read(gen, source, labeler, previous));
    }

    private void Read(int gen, Func<IReadOnlyList<DriveEntry>> source, Func<DriveEntry, DriveEntry> labeler, IReadOnlyList<DriveEntry> previous)
    {
        IReadOnlyList<DriveEntry> drives;
        try
        {
            drives = source()
                .Select(d => d with { Root = PathNormalizer.Normalize(d.Root, null) })
                .GroupBy(d => d.Root, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .OrderBy(d => d.Root, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex)
        {
            _log.Warn(Module, $"ドライブの一覧を引けませんでした ({ex.GetType().Name})");
            drives = Array.Empty<DriveEntry>();
        }

        // ネットワーク ドライブの root を監視役に登録してから出す (展開・表示の前から切断が灰色に出るように)。
        // Track は登録だけだが種類の判定 (GetDriveType) を呼ぶので、このワーカーで行う。
        foreach (var d in drives.Where(d => d.IsNetwork))
        {
            try
            {
                _monitor.Track(d.Root);
            }
            catch (Exception ex)
            {
                _log.Warn(Module, $"ドライブを監視に登録できませんでした ({ex.GetType().Name})");
            }
        }

        // 読み直しでは、同じ root・種類の前の名前・容量をいったん引き継ぐ
        var prev = previous.ToDictionary(p => p.Root, StringComparer.OrdinalIgnoreCase);
        var current = drives
            .Select(d => prev.TryGetValue(d.Root, out var p) && p.Type == d.Type ? p : d)
            .ToList();
        // UI スレッドへ渡すのは、ワーカーが二度と書き換えない複製 (不変)。current はこのあとも下で書き換える。
        var first = current.ToImmutableArray();
        _dispatcher.BeginInvoke(() => Apply(gen, first));

        for (var i = 0; i < drives.Count; i++)
        {
            DriveEntry labeled;
            try
            {
                labeled = labeler(drives[i]) with { Root = drives[i].Root };
            }
            catch (Exception ex)
            {
                _log.Warn(Module, $"ドライブの名前を引けませんでした ({ex.GetType().Name})");
                continue;
            }
            if (labeled != current[i])
            {
                current[i] = labeled;
                var snapshot = current.ToImmutableArray();
                _dispatcher.BeginInvoke(() => Apply(gen, snapshot));
            }
        }
    }

    private void Apply(int gen, ImmutableArray<DriveEntry> drives)
    {
        if (gen != _generation)
        {
            // 読み直しが始まった: 古い回の結果は捨てる
            return;
        }
        if (IsLoaded && drives.SequenceEqual(_drives))
        {
            return;
        }
        _drives = drives;
        IsLoaded = true;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>ドライブの一覧 (GetLogicalDrives と GetDriveType だけ。中身・ボリュームには触れない)。ワーカーで呼ぶ。</summary>
    public static IReadOnlyList<DriveEntry> ReadSystemDrives() =>
        DriveInfo.GetDrives().Select(d =>
        {
            var type = d.DriveType;
            return new DriveEntry(d.Name, type, FormatDriveName(DefaultLabel(type), d.Name));
        }).ToList();

    /// <summary>
    /// ドライブの名前と空き容量: ローカルで準備のできたドライブはボリューム名と空き / 全体、ネットワーク ドライブは割り当て先の UNC
    /// (WNetGetConnection。ローカルの接続表を引くだけ。容量は計算しない)。ワーカーで呼ぶ。
    /// </summary>
    public static DriveEntry LabelSystemDrive(DriveEntry d)
    {
        if (d.Type == DriveType.Network)
        {
            var unc = RemoteNameOf(d.Root);
            if (unc is null)
            {
                return d;
            }
            var share = unc.TrimEnd('\\').Split('\\', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? unc;
            return d with { Name = FormatDriveName(share, d.Root), Unc = unc };
        }
        if (d.Type is DriveType.Fixed or DriveType.Removable or DriveType.CDRom or DriveType.Ram)
        {
            try
            {
                var info = new DriveInfo(d.Root);
                if (info.IsReady)
                {
                    var name = string.IsNullOrWhiteSpace(info.VolumeLabel) ? d.Name : FormatDriveName(info.VolumeLabel, d.Root);
                    return d with { Name = name, FreeBytes = info.AvailableFreeSpace, TotalBytes = info.TotalSize };
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // 名前は種類の既定のまま、容量なし
            }
        }
        return d;
    }

    /// <summary>エクスプローラーと同じ「名前 (C:)」の形。</summary>
    public static string FormatDriveName(string label, string root) => $"{label} ({root.TrimEnd('\\')})";

    /// <summary>容量の短い表記 (エクスプローラーと同じ 1024 単位、3 桁まで: 「476 GB」「12.3 GB」「1.81 TB」)。</summary>
    public static string FormatCapacity(long bytes)
    {
        string[] units = { "バイト", "KB", "MB", "GB", "TB", "PB" };
        double v = Math.Max(0, bytes);
        var u = 0;
        while (v >= 1000 && u < units.Length - 1)
        {
            v /= 1024;
            u++;
        }
        if (u == 0)
        {
            return ((long)v).ToString(CultureInfo.InvariantCulture) + " " + units[0];
        }
        var text = v >= 100 ? v.ToString("0", CultureInfo.InvariantCulture)
            : v >= 10 ? v.ToString("0.#", CultureInfo.InvariantCulture)
            : v.ToString("0.##", CultureInfo.InvariantCulture);
        return text + " " + units[u];
    }

    private static string DefaultLabel(DriveType type) => type switch
    {
        DriveType.Fixed => "ローカル ディスク",
        DriveType.Removable => "リムーバブル ディスク",
        DriveType.CDRom => "DVD ドライブ",
        DriveType.Network => "ネットワーク ドライブ",
        DriveType.Ram => "RAM ディスク",
        _ => "ドライブ",
    };

    private static string? RemoteNameOf(string root) => TndFinder.Shell.NetworkDrives.RemoteNameOf(root);
}
