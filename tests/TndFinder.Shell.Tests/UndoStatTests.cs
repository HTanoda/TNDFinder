using TndFinder.Core.Undo;

namespace TndFinder.Shell.Tests;

/// <summary>
/// <see cref="UndoStat"/> (「元に戻す」用の読み取り、設計書 6.1) を、テストの一時フォルダーの中だけで確かめる。
/// <see cref="UndoStat.ReadOverrideForTest"/> は静的なので、ほかのテスト クラスと並んで走らせない (<see cref="TimingCollection"/>)。
/// 設定したテストは finally で必ず null に戻す。
/// </summary>
[Collection(nameof(TimingCollection))]
public sealed class UndoStatTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tndfinder-tests-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _junctions = new();

    public UndoStatTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        UndoStat.ReadOverrideForTest = null;
        // ジャンクションは先をたどらずに、それ自体を先に消す
        foreach (var j in _junctions)
        {
            try
            {
                if (Directory.Exists(j))
                {
                    Directory.Delete(j, recursive: false);
                }
            }
            catch (IOException)
            {
            }
        }
        Directory.Delete(_dir, recursive: true);
    }

    private string MakeFile(string name, int size = 0)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, new byte[size]);
        return path;
    }

    private string MakeFolder(params string[] parts)
    {
        var path = Path.Combine(new[] { _dir }.Concat(parts).ToArray());
        Directory.CreateDirectory(path);
        return path;
    }

    // ---- Read ----

    [Fact]
    public void Read_File_ReturnsSizeTimeAndId()
    {
        var path = MakeFile("報告書.txt", 1234);
        var stamp = new DateTime(2026, 11, 6, 9, 30, 15, 123, DateTimeKind.Utc).AddTicks(4567);
        File.SetLastWriteTimeUtc(path, stamp);
        var created = File.GetCreationTimeUtc(path);

        var read = UndoStat.Read(path);

        Assert.Equal(UndoReadKind.Present, read.Kind);
        Assert.False(read.IsDirectory);
        Assert.False(read.IsReparse);
        Assert.Equal(1234, read.Size);
        Assert.Equal(stamp.Ticks, read.Modified.UtcTicks);
        Assert.NotNull(read.Id);
        Assert.NotEqual(0UL, read.Id!.Value.Volume);
        Assert.NotEqual(UInt128.Zero, read.Id.Value.File);
        Assert.Equal(created.Ticks, read.Id.Value.Created.UtcTicks);
        Assert.Equal("報告書.txt", read.StoredName);
        Assert.Equal(0, read.Error);
    }

    [Fact]
    public void Read_Folder_IsDirectory()
    {
        var path = MakeFolder("案件A");
        File.WriteAllBytes(Path.Combine(path, "見積.xlsx"), new byte[10]);

        var read = UndoStat.Read(path + "\\");

        Assert.Equal(UndoReadKind.Present, read.Kind);
        Assert.True(read.IsDirectory);
        Assert.False(read.IsReparse);
        Assert.Equal(0, read.Size);
        Assert.NotNull(read.Id);
        Assert.Equal("案件A", read.StoredName);
    }

    [Fact]
    public void Read_Missing_IsMissing()
    {
        var read = UndoStat.Read(Path.Combine(_dir, "無い.txt"));

        Assert.Equal(UndoReadKind.Missing, read.Kind);
        Assert.Null(read.Id);
        Assert.Equal(0, read.Error);
    }

    [Fact]
    public void Read_ParentMissing_IsPathMissing()
    {
        var read = UndoStat.Read(Path.Combine(_dir, "無いフォルダー", "報告書.txt"));

        Assert.Equal(UndoReadKind.PathMissing, read.Kind);
        Assert.Equal(0, read.Error);
    }

    /// <summary>「見つからない」以外の失敗 (不正な名前、ERROR_INVALID_NAME = 123) は、番号つきで「見に行けなかった」。</summary>
    [Theory]
    [InlineData("a|b.txt")]
    [InlineData("*.txt")]
    public void Read_InvalidName_IsUnreachableWithError(string name)
    {
        MakeFile("ab.txt");

        var read = UndoStat.Read(Path.Combine(_dir, name));

        Assert.Equal(UndoReadKind.Unreachable, read.Kind);
        Assert.Equal(123, read.Error);
    }

    [Fact]
    public void Read_SameItemAfterRename_SameId()
    {
        var path = MakeFile("報告書.txt", 5);
        var before = UndoStat.Read(path);
        var renamed = Path.Combine(_dir, "報告書-改.txt");
        File.Move(path, renamed);

        var after = UndoStat.Read(renamed);

        Assert.NotNull(before.Id);
        Assert.Equal(before.Id, after.Id);
        Assert.Equal("報告書-改.txt", after.StoredName);
    }

    [Fact]
    public void Read_ReplacedFile_DifferentId()
    {
        var path = MakeFile("見積.xlsx", 5);
        var before = UndoStat.Read(path);
        File.Delete(path);
        File.WriteAllBytes(path, new byte[5]);

        var after = UndoStat.Read(path);

        Assert.Equal(UndoReadKind.Present, after.Kind);
        Assert.NotNull(before.Id);
        Assert.NotNull(after.Id);
        Assert.NotEqual(before.Id!.Value.File, after.Id!.Value.File);
        Assert.NotEqual(before.Id, after.Id);
    }

    /// <summary>NTFS は作り直した物に前の作成日時を引き継がせる (設計書 6.1) ので、ファイルの番号が違うことで見分ける。</summary>
    [Fact]
    public void Read_RecreatedFolderAtSamePath_DifferentId()
    {
        var path = MakeFolder("下書き");
        var before = UndoStat.Read(path);
        Directory.Delete(path);
        Directory.CreateDirectory(path);

        var after = UndoStat.Read(path);

        Assert.Equal(UndoReadKind.Present, after.Kind);
        Assert.True(after.IsDirectory);
        Assert.NotNull(before.Id);
        Assert.NotNull(after.Id);
        Assert.NotEqual(before.Id!.Value.File, after.Id!.Value.File);
    }

    [Fact]
    public void Read_CaseOnlyRename_StoredNameIsNewSpelling()
    {
        var path = MakeFile("report.txt", 3);
        var before = UndoStat.Read(path);
        File.Move(path, Path.Combine(_dir, "REPORT.txt"));

        // 前の綴りで読んでも、親フォルダーに記されている綴りは新しい方
        var read = UndoStat.Read(path);

        Assert.Equal(UndoReadKind.Present, read.Kind);
        Assert.Equal("REPORT.txt", read.StoredName);
        Assert.Equal(before.Id, read.Id);
    }

    /// <summary>
    /// ジャンクションを作れないときは、飛ばさずに理由つきで落とす (このテスト プロジェクトには、走らせてから飛ばす仕組みが無い。
    /// 新しい依存は足さない)。作り方は管理者の権利が要らない。
    /// </summary>
    [Fact]
    public void Read_Junction_IsReparse_NotFollowed()
    {
        var target = MakeFolder("本物");
        File.WriteAllBytes(Path.Combine(target, "a.txt"), new byte[7]);
        var link = Path.Combine(_dir, "近道");
        Assert.True(TryMakeJunction(link, target, out var why), "ジャンクションを作れない: " + why);

        var read = UndoStat.Read(link);
        var real = UndoStat.Read(target);

        Assert.Equal(UndoReadKind.Present, read.Kind);
        Assert.True(read.IsReparse);
        Assert.True(read.IsDirectory);
        Assert.False(real.IsReparse);
        Assert.NotNull(read.Id);
        Assert.NotEqual(real.Id, read.Id);
        Assert.Equal("近道", read.StoredName);
    }

    // ---- ReadBatch ----

    [Fact]
    public void ReadBatch_ReturnsInPathOrder()
    {
        var file = MakeFile("報告書.txt", 9);
        var folder = MakeFolder("案件A");
        var paths = new[] { Path.Combine(_dir, "無い.txt"), file, folder, Path.Combine(_dir, "無い", "a.txt") };

        var reads = UndoStat.ReadBatch(paths, TimeSpan.FromSeconds(10));

        Assert.Equal(
            new[] { UndoReadKind.Missing, UndoReadKind.Present, UndoReadKind.Present, UndoReadKind.PathMissing },
            reads.Select(r => r.Kind).ToArray());
        Assert.Equal(9, reads[1].Size);
        Assert.True(reads[2].IsDirectory);
    }

    /// <summary>
    /// 上限を過ぎたら、読めていない項目は「時間切れ」、まだ始めていない読みは始めない。時計との競争にしない (Codex 3 回目 S5): 最初に入った 2 つの読みはすぐ答え、
    /// 3 つ目からは、テストが門を開けるまで返らない (待ちの上限 30 秒は安全のためだけ)。だから、答えた物と時間切れの物の両方が、走るたびに必ず出る。
    /// </summary>
    [Fact]
    public void ReadBatch_TimeLimit_MarksTimedOut()
    {
        var paths = Enumerable.Range(0, 64).Select(i => Path.Combine(_dir, $"確認用_{i:00}.txt")).ToArray();
        var reads = 0;
        var finished = 0;
        UndoRead[] result;
        int atReturn;
        using var release = new ManualResetEventSlim();
        try
        {
            UndoStat.ReadOverrideForTest = _ =>
            {
                if (Interlocked.Increment(ref reads) > 2)
                {
                    release.Wait(TimeSpan.FromSeconds(30));
                }
                Interlocked.Increment(ref finished);
                return UndoRead.Missing;
            };
            result = UndoStat.ReadBatch(paths, TimeSpan.FromSeconds(2));
            atReturn = Volatile.Read(ref reads);
            release.Set();
            // 止めていた読みが返り、走っていた仕事が止まるまで待つ (読みの数が、返ったときに入っていた数を超えないことを見るため。時間で主張はしない)
            SpinWait.SpinUntil(() => Volatile.Read(ref finished) == Volatile.Read(ref reads), TimeSpan.FromSeconds(10));
            Thread.Sleep(200);
        }
        finally
        {
            UndoStat.ReadOverrideForTest = null;
        }

        Assert.Equal(paths.Length, result.Length);
        Assert.Contains(result, r => r.Kind == UndoReadKind.TimedOut);
        Assert.Contains(result, r => r.Kind == UndoReadKind.Missing);
        Assert.True(Volatile.Read(ref reads) - atReturn <= 8, $"返ったとき {atReturn}、そのあと {Volatile.Read(ref reads) - atReturn}");
        Assert.True(Volatile.Read(ref reads) < paths.Length);
    }

    [Fact]
    public void ReadBatch_ReadThatThrows_IsUnreachable()
    {
        UndoRead[] result;
        try
        {
            UndoStat.ReadOverrideForTest = p => p.EndsWith("b.txt", StringComparison.Ordinal) ? throw new IOException("試験") : UndoRead.Missing;
            result = UndoStat.ReadBatch(new[] { Path.Combine(_dir, "a.txt"), Path.Combine(_dir, "b.txt") }, TimeSpan.FromSeconds(10));
        }
        finally
        {
            UndoStat.ReadOverrideForTest = null;
        }

        Assert.Equal(new[] { UndoReadKind.Missing, UndoReadKind.Unreachable }, result.Select(r => r.Kind).ToArray());
    }

    // ---- ChildNames ----

    [Fact]
    public void ChildNames_SameSet_SameHash_OrderIndependent()
    {
        var a = MakeFolder("一");
        var b = MakeFolder("二");
        File.WriteAllBytes(Path.Combine(a, "報告書.txt"), Array.Empty<byte>());
        Directory.CreateDirectory(Path.Combine(a, "案件A"));
        File.WriteAllBytes(Path.Combine(a, "見積.xlsx"), new byte[3]);
        // 作る順を変える (中身の大きさも変える: 名前だけを見る)
        File.WriteAllBytes(Path.Combine(b, "見積.xlsx"), new byte[99]);
        File.WriteAllBytes(Path.Combine(b, "報告書.txt"), new byte[1]);
        Directory.CreateDirectory(Path.Combine(b, "案件A"));

        var ha = UndoStat.ChildNames(a);
        var hb = UndoStat.ChildNames(b);

        Assert.NotNull(ha);
        Assert.Equal(ha, hb);
        Assert.Matches("^3:[0-9A-F]{64}$", ha);
    }

    [Fact]
    public void ChildNames_AddOne_Differs()
    {
        var a = MakeFolder("一");
        File.WriteAllBytes(Path.Combine(a, "報告書.txt"), Array.Empty<byte>());
        var before = UndoStat.ChildNames(a);
        File.WriteAllBytes(Path.Combine(a, "見積.xlsx"), Array.Empty<byte>());

        var after = UndoStat.ChildNames(a);

        Assert.NotNull(before);
        Assert.NotNull(after);
        Assert.NotEqual(before, after);
        Assert.StartsWith("2:", after);
    }

    [Fact]
    public void ChildNames_CaseOnlyRename_Differs()
    {
        var a = MakeFolder("一");
        File.WriteAllBytes(Path.Combine(a, "report.txt"), Array.Empty<byte>());
        var before = UndoStat.ChildNames(a);
        File.Move(Path.Combine(a, "report.txt"), Path.Combine(a, "Report.txt"));

        var after = UndoStat.ChildNames(a);

        Assert.NotNull(before);
        Assert.NotNull(after);
        Assert.NotEqual(before, after);
    }

    [Fact]
    public void ChildNames_Empty_IsEmptyConstant()
    {
        var a = MakeFolder("空");

        Assert.Equal(UndoStamp.EmptyChildNames, UndoStat.EmptyChildNames);
        Assert.Equal(UndoStamp.EmptyChildNames, UndoStat.ChildNames(a));
    }

    [Fact]
    public void ChildNames_Missing_Null()
    {
        Assert.Null(UndoStat.ChildNames(Path.Combine(_dir, "無い")));
    }

    [Fact]
    public void ChildNames_Over5000_Null()
    {
        var a = MakeFolder("多い");
        for (var i = 0; i < 5000; i++)
        {
            File.WriteAllBytes(Path.Combine(a, $"f{i:0000}.txt"), Array.Empty<byte>());
        }
        var at5000 = UndoStat.ChildNames(a);
        File.WriteAllBytes(Path.Combine(a, "f5000.txt"), Array.Empty<byte>());

        var at5001 = UndoStat.ChildNames(a);

        Assert.NotNull(at5000);
        Assert.StartsWith("5000:", at5000);
        Assert.Null(at5001);
    }

    // ---- AncestorReachable ----

    [Fact]
    public void AncestorReachable_MissingParent_True()
    {
        Assert.True(UndoStat.AncestorReachable(Path.Combine(_dir, "無い", "さらに無い", "報告書.txt")));
    }

    [Fact]
    public void AncestorReachable_UnknownDrive_False()
    {
        var used = DriveInfo.GetDrives().Select(d => char.ToUpperInvariant(d.Name[0])).ToHashSet();
        var free = "QRSTUVWXYZJKLMNOP".FirstOrDefault(c => !used.Contains(c));
        Assert.True(free != default, "使われていないドライブ文字が無い");

        Assert.False(UndoStat.AncestorReachable($@"{free}:\共有\案件A\報告書.txt"));
    }

    [Fact]
    public void AncestorReachable_UnreachableOnTheWay_False()
    {
        var path = Path.Combine(_dir, "無い", "さらに無い", "報告書.txt");
        var parent = Path.Combine(_dir, "無い", "さらに無い");
        var seen = new List<string>();
        bool reachable;
        try
        {
            // 親は「途中が無い」、その上は「見に行けなかった」: 在るかどうか分からないので false (上の在るフォルダーまで行かない)
            UndoStat.ReadOverrideForTest = p =>
            {
                lock (seen)
                {
                    seen.Add(p);
                }
                return string.Equals(p, parent, StringComparison.OrdinalIgnoreCase) ? UndoRead.PathMissing : UndoRead.UnreachableWith(53);
            };
            reachable = UndoStat.AncestorReachable(path);
        }
        finally
        {
            UndoStat.ReadOverrideForTest = null;
        }

        Assert.False(reachable);
        Assert.Equal(2, seen.Count);
    }

    // ---- FinalPath ----

    [Fact]
    public void FinalPath_PlainFolder_SamePath()
    {
        var path = MakeFolder("案件A");

        Assert.Equal(path, UndoStat.FinalPath(path), ignoreCase: true);
    }

    [Fact]
    public void FinalPath_ThroughJunction_IsTheTargetPath()
    {
        var target = MakeFolder("本物");
        var draft = MakeFolder("本物", "下書き");
        var link = Path.Combine(_dir, "近道");
        Assert.True(TryMakeJunction(link, target, out var why), "ジャンクションを作れない: " + why);

        Assert.Equal(draft, UndoStat.FinalPath(Path.Combine(link, "下書き")), ignoreCase: true);
        Assert.Equal(target, UndoStat.FinalPath(link), ignoreCase: true);
    }

    [Fact]
    public void FinalPath_Missing_Null()
    {
        Assert.Null(UndoStat.FinalPath(Path.Combine(_dir, "無い")));
    }

    // ---- ジャンクションを作る (作り方は TestJunction。ShellUndoTests と共通) ----

    private bool TryMakeJunction(string link, string target, out string why)
    {
        _junctions.Add(link);
        return TestJunction.TryMake(link, target, out why);
    }

    /// <summary>
    /// Codex 1 回目 D: 最初の列挙が「何も当たらない」を返したときに空と読んでよいのは、根 (ドライブ・共有) だけ。
    /// 根でないフォルダーでこの枝を通す手段が無いので、根の見分けを表で固定する (<see cref="UndoStat.ChildNames"/> はこれを通す)。
    /// </summary>
    [Theory]
    [InlineData(@"C:\", true)]
    [InlineData(@"C:", true)]
    [InlineData(@"\\192.0.2.10\共有", true)]
    [InlineData(@"\\192.0.2.10\共有\", true)]
    [InlineData(@"C:\案件A", false)]
    [InlineData(@"C:\案件A\", false)]
    [InlineData(@"\\192.0.2.10\共有\案件A", false)]
    [InlineData(@"案件A", false)]
    [InlineData(@"\", false)]
    public void IsRoot_Table(string folder, bool expected)
    {
        Assert.Equal(expected, UndoStat.IsRoot(folder));
    }
}
