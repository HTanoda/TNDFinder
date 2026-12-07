using System.Net;
using TndFinder.Core.Startup;
using TndFinder.Core.Undo;

namespace TndFinder.Core.Tests.Undo;

/// <summary>R08 Task 1: 2 つのファイル操作の関わりの判定 (設計書 5.3・5.4)。パスは架空の物。</summary>
public class FileOpRelationTests
{
    private static readonly IReadOnlySet<string> SelfNames =
        new HashSet<string>(new[] { "localhost", "OFFICE01", "office01.example.org", "192.0.2.10" }, StringComparer.OrdinalIgnoreCase);

    private static TouchPath L(string path, bool created = false) => new(path, RootKind.Local, created);

    private static TouchPath N(string path, bool created = false) => new(path, RootKind.Network, created);

    private static FileOpFootprint Fp(FileOpKind kind, params TouchPath[] paths) => new(kind, paths, false);

    private static bool Related(FileOpFootprint a, FileOpFootprint b) => FileOpRelation.Related(a, b, SelfNames);

    private static bool Mutates(FileOpFootprint a, FileOpFootprint b) => FileOpRelation.MutatesRouteOf(a, b, SelfNames);

    // ---- Resolve ----

    [Fact]
    public void Local_plain_route_resolves()
    {
        var t = FileOpRelation.Resolve(@"D:\作業\資料", "メモ.txt", false, @"D:\作業\資料", DriveKind.Local);
        Assert.Equal(new TouchPath(@"D:\作業\資料\メモ.txt", RootKind.Local, false), t);
    }

    [Fact]
    public void Case_only_difference_is_plain() =>
        Assert.NotNull(FileOpRelation.Resolve(@"d:\作業", "a", false, @"D:\作業", DriveKind.Local));

    [Fact]
    public void Junction_in_the_route_is_not_plain() =>
        Assert.Null(FileOpRelation.Resolve(@"C:\受信\案件", "下書き", true, @"D:\実体", DriveKind.Local));

    [Fact]
    public void Subst_root_is_not_plain() =>
        Assert.Null(FileOpRelation.Resolve(@"S:\a", "b", false, @"C:\元\a", DriveKind.Local));

    [Fact]
    public void Short_name_in_the_route_is_not_plain() =>
        Assert.Null(FileOpRelation.Resolve(@"C:\LONGFO~1", "x", false, @"C:\LongFolderName", DriveKind.Local));

    [Fact]
    public void Mapped_drive_with_a_subfolder_prefix_is_a_plain_route()
    {
        var t = FileOpRelation.Resolve(@"K:\業務", "報告", true, @"\\?\UNC\fs01\共有\課\業務", DriveKind.Network);
        Assert.Equal(new TouchPath(@"\\fs01\共有\課\業務\報告", RootKind.Network, true), t);
    }

    [Fact]
    public void Mapped_drive_whose_tail_differs_is_not_plain() =>
        Assert.Null(FileOpRelation.Resolve(@"K:\業務", "報告", true, @"\\?\UNC\fs01\共有\課\別", DriveKind.Network));

    [Fact]
    public void Unc_plain_route_resolves()
    {
        var t = FileOpRelation.Resolve(@"\\fs01\共有\業務", "報告", true, @"\\?\UNC\fs01\共有\業務", null);
        Assert.Equal(new TouchPath(@"\\fs01\共有\業務\報告", RootKind.Network, true), t);
    }

    [Fact]
    public void Unc_resolving_to_another_root_is_not_plain() =>
        Assert.Null(FileOpRelation.Resolve(@"\\dfs\名前空間\業務", "a", false, @"\\?\UNC\fs02\共有\業務", null));

    [Fact]
    public void Unknown_drive_kind_is_not_resolved() =>
        Assert.Null(FileOpRelation.Resolve(@"K:\業務", "a", false, @"K:\業務", DriveKind.Unknown));

    [Fact]
    public void Unreadable_parent_is_not_resolved() =>
        Assert.Null(FileOpRelation.Resolve(@"D:\作業", "a", false, null, DriveKind.Local));

    [Fact]
    public void Volume_guid_final_path_is_not_resolved() =>
        Assert.Null(FileOpRelation.Resolve(@"D:\作業", "a", false, @"\\?\Volume{0f0e0d0c-0000-0000-0000-000000000000}\作業", DriveKind.Local));

    [Fact]
    public void Created_name_with_a_tilde_is_not_resolved() =>
        Assert.Null(FileOpRelation.Resolve(@"D:\作業", "LONGFO~1", true, @"D:\作業", DriveKind.Local));

    [Fact]
    public void Existing_name_with_a_tilde_resolves() =>
        Assert.NotNull(FileOpRelation.Resolve(@"D:\作業", "~$報告.docx", false, @"D:\作業", DriveKind.Local));

    [Fact]
    public void Name_ending_with_a_dot_is_not_resolved() =>
        Assert.Null(FileOpRelation.Resolve(@"D:\作業", "報告.", true, @"D:\作業", DriveKind.Local));

    // ---- Related ----

    [Fact]
    public void Sibling_of_a_delete_target_is_unrelated() =>
        Assert.False(Related(Fp(FileOpKind.Delete, N(@"K:\業務\古い資料")), Fp(FileOpKind.Create, N(@"K:\業務\新しいフォルダー", true))));

    [Fact]
    public void Inside_a_delete_target_is_related() =>
        Assert.True(Related(Fp(FileOpKind.Delete, N(@"K:\業務\古い資料")),
            Fp(FileOpKind.Rename, N(@"K:\業務\古い資料\a.txt"), N(@"K:\業務\古い資料\b.txt", true))));

    [Fact]
    public void Parent_of_a_delete_target_is_related() =>
        Assert.True(Related(Fp(FileOpKind.Delete, N(@"K:\業務\古い資料")),
            Fp(FileOpKind.Rename, N(@"K:\業務"), N(@"K:\仕事", true))));

    [Fact]
    public void Same_path_differs_only_in_case_is_related() =>
        Assert.True(Related(Fp(FileOpKind.Delete, N(@"K:\業務\A")), Fp(FileOpKind.Create, N(@"K:\業務\a", true))));

    [Fact]
    public void Prefix_but_not_a_child_is_unrelated() =>
        Assert.False(Related(Fp(FileOpKind.Delete, N(@"K:\業務\古い")),
            Fp(FileOpKind.Rename, N(@"K:\業務\古い資料"), N(@"K:\業務\名簿", true))));

    [Fact]
    public void Same_created_name_is_related() =>
        Assert.True(Related(Fp(FileOpKind.Create, L(@"D:\作業\新しいフォルダー", true)), Fp(FileOpKind.Create, L(@"D:\作業\新しいフォルダー", true))));

    [Fact]
    public void Created_stem_reserves_numbered_names() =>
        Assert.True(Related(Fp(FileOpKind.Create, L(@"D:\作業\報告", true)),
            Fp(FileOpKind.Rename, L(@"D:\作業\下書き"), L(@"D:\作業\報告 (2)", true))));

    [Fact]
    public void Created_stem_ignores_the_extension() =>
        Assert.True(Related(Fp(FileOpKind.Create, L(@"D:\作業\メモ.txt", true)), Fp(FileOpKind.Delete, L(@"D:\作業\メモ (2).txt"))));

    [Fact]
    public void Created_stem_in_another_parent_is_unrelated() =>
        Assert.False(Related(Fp(FileOpKind.Create, L(@"D:\作業\報告", true)), Fp(FileOpKind.Delete, L(@"D:\別\報告 (2)"))));

    [Fact]
    public void Two_deletes_are_always_related() =>
        Assert.True(Related(Fp(FileOpKind.Delete, L(@"C:\a")), Fp(FileOpKind.Delete, L(@"D:\b"))));

    [Fact]
    public void Different_local_drives_are_unrelated() =>
        Assert.False(Related(Fp(FileOpKind.Delete, L(@"C:\a")), Fp(FileOpKind.Create, L(@"D:\b", true))));

    [Fact]
    public void Local_and_remote_server_are_unrelated() =>
        Assert.False(Related(Fp(FileOpKind.Delete, N(@"\\fs01\共有\a")), Fp(FileOpKind.Create, L(@"D:\b", true))));

    [Theory]
    [InlineData("localhost")]
    [InlineData("OFFICE01")]
    [InlineData("office01.example.org")]
    [InlineData("192.0.2.10")]
    [InlineData("127.0.0.1")]
    [InlineData("::1")]
    [InlineData("wsl.localhost")]
    [InlineData("wsl$")]
    public void Local_and_self_named_server_are_related(string server) =>
        Assert.True(Related(Fp(FileOpKind.Delete, N($@"\\{server}\共有\a")), Fp(FileOpKind.Create, L(@"D:\b", true))));

    [Fact]
    public void Self_names_not_in_the_set_are_still_self_for_loopback()
    {
        var empty = new HashSet<string>();
        foreach (var server in new[] { "127.0.0.1", "::1", "wsl.localhost", "wsl$", "localhost" })
        {
            Assert.True(FileOpRelation.Related(Fp(FileOpKind.Delete, N($@"\\{server}\共有\a")), Fp(FileOpKind.Create, L(@"D:\b", true)), empty), server);
        }
    }

    [Fact]
    public void Local_and_mapped_drive_form_are_related() =>
        Assert.True(Related(Fp(FileOpKind.Delete, N(@"K:\a")), Fp(FileOpKind.Create, L(@"D:\b", true))));

    [Fact]
    public void Different_network_roots_are_related() =>
        Assert.True(Related(Fp(FileOpKind.Delete, N(@"\\fs01\共有\a")), Fp(FileOpKind.Create, N(@"\\fs01\別の共有\b", true))));

    [Fact]
    public void Same_network_root_siblings_are_unrelated() =>
        Assert.False(Related(Fp(FileOpKind.Delete, N(@"\\fs01\共有\a")), Fp(FileOpKind.Create, N(@"\\fs01\共有\b", true))));

    [Fact]
    public void Unknown_is_related_to_everything()
    {
        var unknown = FileOpFootprint.UnknownOf(FileOpKind.Delete);
        var create = Fp(FileOpKind.Create, L(@"D:\b", true));
        Assert.True(Related(unknown, create));
        Assert.True(Related(create, unknown));
    }

    [Fact]
    public void Too_many_pairs_is_related()
    {
        static TouchPath[] Many(string prefix, int count) =>
            Enumerable.Range(0, count).Select(i => L($@"{prefix}{i:0000}")).ToArray();

        Assert.True(Related(Fp(FileOpKind.Move, Many(@"C:\元\資料_", 2001)), Fp(FileOpKind.Rename, Many(@"D:\先\名簿_", 1000))));
        Assert.False(Related(Fp(FileOpKind.Move, Many(@"C:\元\資料_", 2000)), Fp(FileOpKind.Rename, Many(@"D:\先\名簿_", 1000))));
    }

    // ---- MutatesRouteOf ----

    [Fact]
    public void A_rename_above_the_later_path_mutates_its_route() =>
        Assert.True(Mutates(Fp(FileOpKind.Rename, L(@"C:\J"), L(@"C:\J2", true)), Fp(FileOpKind.Create, L(@"C:\J\下書き", true))));

    [Fact]
    public void A_delete_above_does_not_mutate_the_route() =>
        Assert.False(Mutates(Fp(FileOpKind.Delete, L(@"C:\J")), Fp(FileOpKind.Create, L(@"C:\J\下書き", true))));

    [Fact]
    public void A_rename_of_a_sibling_does_not_mutate_the_route() =>
        Assert.False(Mutates(Fp(FileOpKind.Rename, L(@"C:\A"), L(@"C:\B", true)), Fp(FileOpKind.Create, L(@"C:\J\下書き", true))));

    [Theory]
    [InlineData(FileOpKind.Move)]
    [InlineData(FileOpKind.Undo)]
    public void A_move_or_an_undo_above_mutates_the_route(FileOpKind kind) =>
        Assert.True(Mutates(Fp(kind, L(@"C:\J")), Fp(FileOpKind.Delete, L(@"C:\J\x"))));

    // ---- 外部の点検 (実装、2026-12-03) の指摘 ----

    /// <summary>
    /// B1: 先の名前の変更が、別の根の綴り (この PC 自身の共有) から、後の操作の通る道を差し替えうる。根が違っても、別の場所と言い切れない組は、道を触ると見る。
    /// 言い切れる組 (別のローカルのドライブ、ローカルと別のサーバー) は、触らない。
    /// </summary>
    [Fact]
    public void A_rename_on_a_root_that_may_be_the_same_place_mutates_the_route()
    {
        var later = Fp(FileOpKind.Create, L(@"C:\作業\J\x", true));

        Assert.True(Mutates(Fp(FileOpKind.Rename, N(@"\\OFFICE01\共有\候補"), N(@"\\OFFICE01\共有\J", true)), later));
        Assert.True(Mutates(Fp(FileOpKind.Rename, N(@"K:\候補"), N(@"K:\J", true)), later));
        Assert.True(Mutates(Fp(FileOpKind.Rename, N(@"\\fs01\共有\候補"), N(@"\\fs01\共有\J", true)), Fp(FileOpKind.Create, N(@"\\fs02\別\J\x", true))));
        Assert.False(Mutates(Fp(FileOpKind.Rename, N(@"\\fs01\共有\候補"), N(@"\\fs01\共有\J", true)), later));
        Assert.False(Mutates(Fp(FileOpKind.Rename, L(@"D:\候補"), L(@"D:\J", true)), later));
    }

    /// <summary>B6: 道を触るかの比べも、組の数の上限を通る (超えたら、触ると見る。比べで帳簿を止めない)。</summary>
    [Fact]
    public void Too_many_pairs_mutates_the_route()
    {
        static TouchPath[] Many(string prefix, int count) =>
            Enumerable.Range(0, count).Select(i => L($@"{prefix}{i:0000}")).ToArray();

        Assert.True(Mutates(Fp(FileOpKind.Move, Many(@"C:\元\資料_", 2001)), Fp(FileOpKind.Delete, Many(@"D:\先\名簿_", 1000))));
        Assert.False(Mutates(Fp(FileOpKind.Move, Many(@"C:\元\資料_", 2000)), Fp(FileOpKind.Delete, Many(@"D:\先\名簿_", 1000))));
    }

    /// <summary>
    /// B5: アドレスで書いたサーバーは、この PC を指す名前の集まりに無くても、別の PC と言い切らない (起動のあとに付いたアドレス、集められなかったアドレス)。
    /// </summary>
    [Theory]
    [InlineData("198.51.100.7")]
    [InlineData("2001:db8::7")]
    [InlineData("2001-db8--7.ipv6-literal.net")]
    public void Local_and_a_server_written_as_an_address_are_related(string server) =>
        Assert.True(FileOpRelation.Related(Fp(FileOpKind.Delete, N($@"\\{server}\共有\a")), Fp(FileOpKind.Create, L(@"D:\b", true)), new HashSet<string>()));

    // ---- U01 (0.8.0 の試用): アドレスで書いたサーバーは、判定の時に聞いた、この PC の口のアドレスと比べる ----

    private static readonly IPAddress[] MyAddresses =
        new[] { "192.0.2.20", "2001:db8::20", "fe80::20%7", "127.0.0.1", "::1" }.Select(IPAddress.Parse).ToArray();

    private static readonly IReadOnlySet<string> NoNames = new HashSet<string>();

    private static bool RelatedVia(string server, IReadOnlyCollection<IPAddress>? mine) =>
        FileOpRelation.Related(Fp(FileOpKind.Delete, N($@"\\{server}\共有\a")), Fp(FileOpKind.Create, L(@"D:\b", true)), NoNames, mine);

    private static bool MutatesVia(string server, IReadOnlyCollection<IPAddress>? mine) =>
        FileOpRelation.MutatesRouteOf(Fp(FileOpKind.Rename, N($@"\\{server}\共有\候補"), N($@"\\{server}\共有\J", true)),
            Fp(FileOpKind.Create, L(@"C:\作業\J\x", true)), NoNames, mine);

    /// <summary>(a) この PC の口に無いアドレスのサーバーとローカルは、別の場所 (並ぶ)。直す前は、アドレスなら、いつも待った。</summary>
    [Theory]
    [InlineData("198.51.100.7")]
    [InlineData("192.0.2.21")]
    [InlineData("2001:db8::7")]
    public void Local_and_a_server_at_an_address_not_on_this_pc_are_unrelated(string server)
    {
        Assert.False(RelatedVia(server, MyAddresses));
        Assert.False(MutatesVia(server, MyAddresses));
    }

    /// <summary>(b) この PC の口に在るアドレスは、この PC (待つ)。スコープの番号は比べない。</summary>
    [Theory]
    [InlineData("192.0.2.20")]
    [InlineData("2001:db8::20")]
    [InlineData("2001:DB8::20")]
    [InlineData("fe80::20%3")]
    public void Local_and_a_server_at_an_address_on_this_pc_are_related(string server)
    {
        Assert.True(RelatedVia(server, MyAddresses));
        Assert.True(MutatesVia(server, MyAddresses));
    }

    /// <summary>(c) ループバック・未指定・IPv4 に写した IPv6・ふつうでない綴り・ipv6-literal.net は、口のアドレスに無くても、この PC かもしれない (待つ)。</summary>
    [Theory]
    [InlineData("127.0.0.2")]
    [InlineData("127.1")]
    [InlineData("::1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("::ffff:198.51.100.7")]
    [InlineData("::198.51.100.7")]
    [InlineData("0.0.0.0")]
    [InlineData("::")]
    [InlineData("3325256711")]
    [InlineData("198.051.100.007")]
    [InlineData("2001-db8--7.ipv6-literal.net")]
    public void Loopback_unspecified_mapped_and_odd_spellings_stay_related(string server)
    {
        // 空でない、ループバックを含まない集まり (空の集まりは、聞けなかったと見るので、綴りの決まりを通らない。外部の点検 (U01) の 3)
        var notIt = new[] { IPAddress.Parse("192.0.2.20") };
        Assert.True(RelatedVia(server, notIt));
        Assert.True(MutatesVia(server, notIt));
    }

    /// <summary>(d) 聞けなかった (null) は、今までどおり、アドレスなら、この PC かもしれない (待つ)。</summary>
    [Theory]
    [InlineData("198.51.100.7")]
    [InlineData("2001:db8::7")]
    public void An_address_server_is_related_when_this_pcs_addresses_are_unknown(string server)
    {
        Assert.True(RelatedVia(server, null));
        Assert.True(MutatesVia(server, null));
        Assert.True(RelatedVia(server, Array.Empty<IPAddress>()));
        Assert.True(MutatesVia(server, Array.Empty<IPAddress>()));
    }

    /// <summary>外部の点検 (U01) の 4: WebDAV の形 (サーバー@ポート、サーバー@SSL@443) は、@ の前をサーバーとして見る (直す前は、いつも別のサーバーだった)。</summary>
    [Theory]
    [InlineData("127.0.0.1@8080", true)]
    [InlineData("localhost@SSL@443", true)]
    [InlineData("OFFICE01@8080", true)]
    [InlineData("192.0.2.20@SSL", true)]
    [InlineData("office01.example.org.@SSL@443", true)]
    [InlineData("198.51.100.7@8080", false)]
    [InlineData("fs01@SSL@443", false)]
    public void A_webdav_server_is_judged_by_the_host_before_the_at_sign(string server, bool related) =>
        Assert.Equal(related, FileOpRelation.Related(Fp(FileOpKind.Delete, N($@"\\{server}\DavWWWRoot\a")), Fp(FileOpKind.Create, L(@"D:\b", true)), SelfNames, MyAddresses));

    /// <summary>名前で書いたサーバーは、アドレスの集まりでは決まらない (名前の集まりだけで決まる。今までどおり)。</summary>
    [Fact]
    public void A_server_name_is_not_judged_by_addresses()
    {
        Assert.False(RelatedVia("fs01", MyAddresses));
        Assert.True(FileOpRelation.Related(Fp(FileOpKind.Delete, N(@"\\OFFICE01\共有\a")), Fp(FileOpKind.Create, L(@"D:\b", true)), SelfNames, MyAddresses));
    }
}
