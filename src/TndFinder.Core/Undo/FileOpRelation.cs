using System.Net;
using TndFinder.Core.Startup;

namespace TndFinder.Core.Undo;

public enum RootKind { Local, Network }

/// <summary>書いてある根がドライブのときの、ドライブの種類 (GetDriveType を畳んだ物)。固定・取り外し・RAM・CD = Local、リモート = Network、それ以外 = Unknown。</summary>
public enum DriveKind { Local, Network, Unknown }

/// <summary>比べる形にした、触る場所 1 つ (設計書 5.3)。Path = 本当のパスの根 + 段 + \ + 名前。Created = できる物。</summary>
public readonly record struct TouchPath(string Path, RootKind Kind, bool Created);

/// <summary>1 つの操作の触る場所。Unknown = 分からない (どの操作とも関わりが在る)。</summary>
public sealed record FileOpFootprint(FileOpKind Kind, IReadOnlyList<TouchPath> Paths, bool Unknown)
{
    public static FileOpFootprint UnknownOf(FileOpKind kind) => new(kind, Array.Empty<TouchPath>(), true);
}

/// <summary>2 つのファイル操作が、フォルダーの中の名前として重なるかの判定 (設計書 5.3・5.4。純粋な関数。ファイルにも OS にも触れない)。</summary>
public static class FileOpRelation
{
    public const long MaxPairs = 2_000_000;

    /// <summary>設計書 5.3 の 1・3・4・5。素直な道でない・解析できない・名前が決まりに合わない → null。</summary>
    /// <param name="spelledDriveKind">書いてある根がドライブのときの種類。UNC のときは null。</param>
    public static TouchPath? Resolve(string spelledParent, string name, bool created, string? parentFinalPath, DriveKind? spelledDriveKind)
    {
        if (!ValidName(name) || (created && name.Contains('~')))
            return null;
        if (!PasteRouting.TryCanonical(spelledParent, out var spelled, out _, out _))
            return null;
        if (parentFinalPath is null
            || !PasteRouting.TryCanonical(PasteRouting.WithoutDevicePrefix(parentFinalPath), out var final, out _, out _))
            return null;

        RootKind kind;
        if (spelled[1] == ':')
        {
            switch (spelledDriveKind)
            {
                case DriveKind.Local:
                    if (!string.Equals(spelled, final, StringComparison.OrdinalIgnoreCase))
                        return null;
                    kind = RootKind.Local;
                    break;
                case DriveKind.Network:
                    // 割り当てたドライブ: 本当のパスがドライブの形のまま (段が全部同じ) か、UNC で、段の末尾が書いてある段と同じ
                    if (!string.Equals(spelled, final, StringComparison.OrdinalIgnoreCase) && !TailMatches(spelled, final))
                        return null;
                    kind = RootKind.Network;
                    break;
                default:
                    return null;
            }
        }
        else
        {
            if (!string.Equals(spelled, final, StringComparison.OrdinalIgnoreCase))
                return null;
            kind = RootKind.Network;
        }

        return new TouchPath(final.EndsWith('\\') ? final + name : final + @"\" + name, kind, created);
    }

    /// <summary>設計書 5.4。selfNames = この PC を指す名前 (大文字と小文字を畳む集まり。PC の名前・DNS の名前を、呼ぶ側が集める)。
    /// selfAddresses = この PC の口に今付いているアドレス (呼ぶ側が、判定の時に OS に聞く。null = 聞けなかった)。アドレスで書いたサーバーは、その中に在るときだけ、この PC (U01)。
    /// <c>ipv6-literal.net</c>・ループバック・<c>localhost</c>・<c>wsl.localhost</c>・<c>wsl$</c> は、いつも、この PC かもしれないと見る。</summary>
    public static bool Related(FileOpFootprint earlier, FileOpFootprint later, IReadOnlySet<string> selfNames, IReadOnlyCollection<IPAddress>? selfAddresses = null)
    {
        if (earlier.Unknown || later.Unknown)
            return true;
        if (earlier.Kind == FileOpKind.Delete && later.Kind == FileOpKind.Delete)
            return true;
        if ((long)earlier.Paths.Count * later.Paths.Count > MaxPairs)
            return true;

        foreach (var a in earlier.Paths)
        {
            foreach (var b in later.Paths)
            {
                if (PairRelated(a, b, selfNames, selfAddresses))
                    return true;
            }
        }
        return false;
    }

    /// <summary>
    /// 設計書 5.2 の 2: earlier が名前の変更・移動・元に戻すで、その触る場所のどれかが、later の触る場所のどれかと同じか、その上。
    /// 根が違っても、別の場所と言い切れない組 (この PC 自身の共有とローカル、ネットワークどうし) は、触ると見る
    /// (別の綴りから、同じフォルダーを差し替えうる。外部の点検 (実装) の B1)。組の数が上限を超えたら、比べずに、触ると見る (同 B6)。
    /// </summary>
    public static bool MutatesRouteOf(FileOpFootprint earlier, FileOpFootprint later, IReadOnlySet<string> selfNames, IReadOnlyCollection<IPAddress>? selfAddresses = null)
    {
        if (earlier.Kind is not (FileOpKind.Rename or FileOpKind.Move or FileOpKind.Undo))
            return false;
        if ((long)earlier.Paths.Count * later.Paths.Count > MaxPairs)
            return true;
        foreach (var p in earlier.Paths)
        {
            foreach (var q in later.Paths)
            {
                if (SameRoot(p.Path, q.Path) ? SameOrUnder(q.Path, p.Path) : !DistinctPlaces(p, q, selfNames, selfAddresses))
                    return true;
            }
        }
        return false;
    }

    private static bool PairRelated(TouchPath a, TouchPath b, IReadOnlySet<string> selfNames, IReadOnlyCollection<IPAddress>? selfAddresses)
    {
        if (SameOrUnder(a.Path, b.Path) || SameOrUnder(b.Path, a.Path))
            return true;

        if (SameRoot(a.Path, b.Path))
            return (a.Created && StemReserved(a.Path, b.Path)) || (b.Created && StemReserved(b.Path, a.Path));

        return !DistinctPlaces(a, b, selfNames, selfAddresses);
    }

    /// <summary>根の違う 2 つが、別の場所と言い切れるか (設計書 5.4 の表の、違う根の 3 行)。</summary>
    private static bool DistinctPlaces(TouchPath a, TouchPath b, IReadOnlySet<string> selfNames, IReadOnlyCollection<IPAddress>? selfAddresses)
    {
        if (a.Kind == RootKind.Local && b.Kind == RootKind.Local)
            return true;
        if (a.Kind == RootKind.Network && b.Kind == RootKind.Network)
            return false;

        // 片方がローカル、片方がネットワーク: 別のサーバーの UNC だけが、別の場所。ドライブの形・この PC 自身の名前は、言い切れない
        var net = a.Kind == RootKind.Network ? a.Path : b.Path;
        return net.StartsWith(@"\\", StringComparison.Ordinal) && !IsSelf(ServerOf(net), selfNames, selfAddresses);
    }

    /// <summary>できる物 created の名前の頭 (拡張子の前まで) で、同じ親の直下の名前が始まるか (シェルが「(2)」を付けて、その名前を取りうる)。</summary>
    private static bool StemReserved(string created, string other)
    {
        var at = created.LastIndexOf('\\');
        var name = created.AsSpan(at + 1);
        var dot = name.LastIndexOf('.');
        var stem = dot > 0 ? name[..dot] : name;
        var parent = created.AsSpan(0, at);
        if (other.Length <= parent.Length + 1 || other[parent.Length] != '\\' || !other.AsSpan().StartsWith(parent, StringComparison.OrdinalIgnoreCase))
            return false;
        return other.AsSpan(parent.Length + 1).StartsWith(stem, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// アドレスで書いたサーバーは、selfAddresses (判定の時に聞いた、この PC の口に今付いているアドレス。外部の点検 (実装) の B5、U01) に在るときだけ、この PC。
    /// 聞けなかった (null)・ループバック・未指定・IPv4 を埋めた IPv6 (::ffff:a.b.c.d、::a.b.c.d)・ふつうの綴りでない物 (127.1、10 進の 1 つの数など)・
    /// ipv6-literal.net の形は、言い切らない (この PC かもしれない = 待つ向き)。空の集まりも、聞けなかったと見る (ループバックの口すら無いのは、ふつうでない)。
    /// WebDAV の形 (<c>サーバー@SSL@443</c>) は、<c>@</c> の前を、サーバーとして見る (外部の点検 (U01) の 4。直す前は、いつも別のサーバーと見ていた)。
    /// </summary>
    private static bool IsSelf(string server, IReadOnlySet<string> selfNames, IReadOnlyCollection<IPAddress>? selfAddresses)
    {
        var at = server.IndexOf('@');
        if (at >= 0)
            server = server[..at].TrimEnd('.'); // DNS の根のドット (fs01.example.@SSL) は落として比べる (外部の点検 (U01) の 2 回目の 1)
        if (selfNames.Contains(server)
            || server.EndsWith(".ipv6-literal.net", StringComparison.OrdinalIgnoreCase)
            || server.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || server.Equals("wsl.localhost", StringComparison.OrdinalIgnoreCase)
            || server.Equals("wsl$", StringComparison.OrdinalIgnoreCase))
            return true;
        if (!IPAddress.TryParse(server, out var ip))
            return false;
        if (selfAddresses is null or { Count: 0 } || !server.Equals(ip.ToString(), StringComparison.OrdinalIgnoreCase))
            return true;
        var bytes = ip.GetAddressBytes();
        if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork
                ? bytes[0] == 127 || ip.Equals(IPAddress.Any)
                : ip.IsIPv4MappedToIPv6 || bytes.AsSpan(0, 12).IndexOfAnyExcept((byte)0) < 0) // ::・::1・::a.b.c.d も、ここに入る
            return true;
        // スコープの番号 (fe80::1%3) は比べない
        return selfAddresses.Any(a => a.GetAddressBytes().AsSpan().SequenceEqual(bytes));
    }

    private static string ServerOf(string unc)
    {
        var end = unc.IndexOf('\\', 2);
        return end < 0 ? unc[2..] : unc[2..end];
    }

    // 根 (C: / \\サーバー\共有) の長さ。パスは TryCanonical を通った形
    private static int RootLen(ReadOnlySpan<char> p)
    {
        if (p.Length >= 2 && p[1] == ':')
            return 2;
        var i = p[2..].IndexOf('\\');
        if (i < 0)
            return p.Length;
        i += 2;
        var j = p[(i + 1)..].IndexOf('\\');
        return j < 0 ? p.Length : i + 1 + j;
    }

    private static bool SameRoot(string a, string b)
    {
        var la = RootLen(a);
        return la == RootLen(b) && a.AsSpan(0, la).Equals(b.AsSpan(0, la), StringComparison.OrdinalIgnoreCase);
    }

    // 割り当てたドライブ (K:\業務) の本当のパスが UNC のとき: 段の末尾が書いてある段と同じ
    private static bool TailMatches(string spelled, string final)
    {
        if (!final.StartsWith(@"\\", StringComparison.Ordinal))
            return false;
        var spelledRest = spelled[3..];
        if (spelledRest.Length == 0)
            return true;
        var finalRest = final.AsSpan(RootLen(final)).TrimStart('\\');
        return finalRest.Equals(spelledRest, StringComparison.OrdinalIgnoreCase)
            || (finalRest.Length > spelledRest.Length
                && finalRest[^(spelledRest.Length + 1)] == '\\'
                && finalRest.EndsWith(spelledRest, StringComparison.OrdinalIgnoreCase));
    }

    private static bool ValidName(string name) =>
        name.Length > 0 && name.IndexOfAny(['\\', '/']) < 0 && name is not ("." or "..") && !name.EndsWith('.') && !name.EndsWith(' ');

    private static bool SameOrUnder(string path, string parent) => PasteRouting.SameOrUnder(path, parent);
}
