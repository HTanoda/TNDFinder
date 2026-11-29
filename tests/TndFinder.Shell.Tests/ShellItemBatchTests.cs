using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using TndFinder.Core.Logging;
using TndFinder.Core.Time;
using Vanara.Windows.Shell;
using Xunit.Abstractions;
using ComIDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;
using DragDropEffects = System.Windows.DragDropEffects;

namespace TndFinder.Shell.Tests;

/// <summary>
/// L08 (0.2.5 設計 5.3): 同じ親の項目を、親を 1 回だけ開いて子を相対の名前で直す作り (<see cref="ShellItemBatch.Create"/>)。
/// 触るのは、このテストが <c>%TEMP%</c> の下に作った一時フォルダーの中の、架空の名前の空ファイル・空フォルダーだけ
/// (<c>DoDragDrop</c>・クリップボード・シェルの verb は呼ばない。データの入れ物を作って CF_HDROP を読むところまで)。
/// シェルの項目は STA のスレッドで作り、主張はスレッドの外で行う。
/// </summary>
public sealed class ShellItemBatchTests : IDisposable
{
    private readonly string _root;
    private readonly string _logDir;
    private readonly AppLog _log;
    private readonly ITestOutputHelper _output;

    /// <summary>時間内に終わらなかった STA のスレッドがまだ動いている (その入力を消さないため、後片付けをしない)。</summary>
    private bool _workerStillRunning;

    public ShellItemBatchTests(ITestOutputHelper output)
    {
        _output = output;
        // 新しく作ったフォルダーだけを使う (既にあるフォルダーを取り込んで、後片付けで消さない)
        _root = Directory.CreateTempSubdirectory("tndfinder-batch-").FullName;
        _logDir = Path.Combine(_root, "logs");
        _log = new AppLog(_logDir, new SystemClock());
    }

    public void Dispose()
    {
        _log.Dispose();
        if (_workerStillRunning)
        {
            // 動いているスレッドの入力を消さない。フォルダーは %TEMP% に残る (テストは既に落ちている)
            return;
        }

        try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public void Create_SameParent_ReturnsItemsInOrder_SameAsPerItem()
    {
        var names = MakeMixed(Path.Combine(_root, "見積"), files: 5, folders: 3);

        var (paths, missing, route) = OnSta(() =>
        {
            var items = ShellItemBatch.Create(names, out var m, _log);
            try
            {
                return (items.Select(i => i.FileSystemPath).ToArray(), m, ShellItemBatch.LastRoute);
            }
            finally
            {
                DisposeAll(items);
            }
        });
        var perItem = OnSta(() => names.Select(n => { using var i = new ShellItem(n); return i.FileSystemPath; }).ToArray());

        Assert.Equal(0, missing);
        Assert.Equal(ShellItemBatch.Route.SameParent, route);
        Assert.Equal(names, paths);
        Assert.Equal(perItem, paths);
    }

    [Fact]
    public void Create_SameParent_DataObjectListsTheSamePaths()
    {
        var names = MakeMixed(Path.Combine(_root, "企画_01"), files: 5, folders: 3);

        var (batch, route) = OnSta(() =>
        {
            var items = ShellItemBatch.Create(names, out _, _log);
            try
            {
                return (ReadPayload(items), ShellItemBatch.LastRoute);
            }
            finally
            {
                DisposeAll(items);
            }
        });
        var perItem = OnSta(() =>
        {
            var items = names.Select(n => new ShellItem(n)).ToList();
            try
            {
                return ReadPayload(items);
            }
            finally
            {
                DisposeAll(items);
            }
        });

        Assert.Equal(ShellItemBatch.Route.SameParent, route);
        Assert.Equal(names.Length, batch.HDrop.Length);
        Assert.Equal(perItem.HDrop, batch.HDrop);
        // 今の作りのデータの入れ物が出す形式は、新しい作りも全部出す
        Assert.NotEmpty(perItem.Formats);
        Assert.All(perItem.Formats, f => Assert.True(Covers(batch.Formats, f), $"新しい作りが出していない形式: {f}"));
        // Shell IDList Array (CIDA): 個数と、各項目の (親 + 子の) パスと順
        Assert.Equal(names, batch.IdList);
        Assert.Equal(perItem.IdList, batch.IdList);
    }

    /// <summary>F1: 親の綴りは大文字と小文字まで同じときだけ同じ親とする (大文字と小文字を区別するフォルダーでは別の親になりうる)。</summary>
    [Fact]
    public void Create_ParentsDifferOnlyByCase_UsesPerItemPath()
    {
        var dir = Path.Combine(_root, "Case");
        var names = MakeMixed(dir, files: 2, folders: 0);
        // 2 つ目だけ大文字の綴りの親で渡す。その綴りでファイルを作り直す (一時フォルダーが大文字と小文字を区別しても、渡す名前が在るように。
        // 区別しない一時フォルダーでは、同じファイルを書き直すだけ)
        var upperDir = Path.Combine(_root, "CASE");
        Directory.CreateDirectory(upperDir);
        var upper = Path.Combine(upperDir, Path.GetFileName(names[1]));
        File.WriteAllBytes(upper, Array.Empty<byte>());
        var input = new[] { names[0], upper };
        names = new[] { names[0], upper };

        var (paths, missing, route) = OnSta(() =>
        {
            var items = ShellItemBatch.Create(input, out var m, _log);
            try
            {
                return (items.Select(i => i.FileSystemPath).ToArray(), m, ShellItemBatch.LastRoute);
            }
            finally
            {
                DisposeAll(items);
            }
        });

        Assert.Equal(ShellItemBatch.Route.PerItem, route);
        Assert.Equal(0, missing);
        Assert.Equal(2, paths.Length);
        Assert.Equal(names, paths, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>F2: 「見つからない」以外の失敗 (拒否) は「無い」と数えず、今の作りで全部を作り直す。</summary>
    [Fact]
    public void Create_ChildParseAccessDenied_RedoesPerItem_NotCountedAsGone()
    {
        AssertForcedChildParseRedoes(unchecked((int)0x80070005));
    }

    /// <summary>F2: 成功なのに PIDL が無い返りは「無い」と数えず、今の作りで全部を作り直す。</summary>
    [Fact]
    public void Create_ChildParseSuccessWithoutPidl_RedoesPerItem_NotCountedAsGone()
    {
        AssertForcedChildParseRedoes(0);
    }

    /// <summary>F2: ERROR_PATH_NOT_FOUND (0x80070003) は「無い」と数える (ERROR_FILE_NOT_FOUND と同じ)。</summary>
    [Fact]
    public void Create_ChildParsePathNotFound_CountsAsGone()
    {
        var names = MakeMixed(Path.Combine(_root, "道なし"), files: 4, folders: 0);

        var (paths, missing, route) = OnSta(() =>
        {
            ShellItemBatch.ChildParseHResultForTest = i => i == 1 ? unchecked((int)0x80070003) : null;
            try
            {
                var items = ShellItemBatch.Create(names, out var m, _log);
                try
                {
                    return (items.Select(i => i.FileSystemPath).ToArray(), m, ShellItemBatch.LastRoute);
                }
                finally
                {
                    DisposeAll(items);
                }
            }
            finally
            {
                ShellItemBatch.ChildParseHResultForTest = null;
            }
        });

        Assert.Equal(ShellItemBatch.Route.SameParent, route);
        Assert.Equal(1, missing);
        Assert.Equal(names.Where((_, i) => i != 1).ToArray(), paths);
    }

    private void AssertForcedChildParseRedoes(int hresult)
    {
        var names = MakeMixed(Path.Combine(_root, "見に行けない"), files: 4, folders: 1);

        var (paths, missing, route) = OnSta(() =>
        {
            ShellItemBatch.ChildParseHResultForTest = i => i == 2 ? hresult : null;
            try
            {
                var items = ShellItemBatch.Create(names, out var m, _log);
                try
                {
                    return (items.Select(i => i.FileSystemPath).ToArray(), m, ShellItemBatch.LastRoute);
                }
                finally
                {
                    DisposeAll(items);
                }
            }
            finally
            {
                ShellItemBatch.ChildParseHResultForTest = null;
            }
        });

        Assert.Equal(ShellItemBatch.Route.FallbackAfterError, route);
        Assert.Equal(0, missing);
        Assert.Equal(names, paths);
        var line = Assert.Single(Directory.GetFiles(_logDir, "app-*.log").SelectMany(File.ReadAllLines));
        Assert.Contains($"0x{(uint)hresult:X8}", line, StringComparison.Ordinal);
        Assert.Contains("子の解析", line, StringComparison.Ordinal);
        Assert.DoesNotContain(_root, line, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>F4: 子の名前の末尾が点の物は、相対の解析に渡さず、元の綴りのまま今の作りへ (結果は今の作りと同じ)。ファイルは作らない。</summary>
    [Fact]
    public void Create_NameWithTrailingDot_UsesPerItemPath_SameOutcomeAsBefore()
    {
        var names = MakeMixed(Path.Combine(_root, "末尾"), files: 3, folders: 0);
        var input = new[] { names[0], names[1] + ".", names[2] };

        var (batch, route) = OnSta(() => (Outcome(() => ShellItemBatch.Create(input, out _, _log)), ShellItemBatch.LastRoute));
        var before = OnSta(() => Outcome(() => input.Select(n => new ShellItem(n)).ToList()));
        _output.WriteLine($"末尾が点の名前: 今の作りの結果 = {before}");

        Assert.Equal(ShellItemBatch.Route.PerItem, route);
        Assert.Equal(before, batch);
    }

    /// <summary>F4: 「.」「..」の段・末尾が空白の名前・装置の接頭辞は今の作りへ (判定だけを見る。作れたかどうかは問わない)。</summary>
    [Theory]
    [InlineData(@"\..")]
    [InlineData(@"\.")]
    [InlineData(@"\末尾空白 ")]
    public void Create_UnusualChildName_UsesPerItemPath(string suffix)
    {
        // 3 つとも親が同じ綴り (…\変わった名前\sub) になるようにする: 親が違えば、それだけで今の作りになり、判定を見られない
        var sub = Path.Combine(_root, "変わった名前", "sub");
        var names = MakeMixed(sub, files: 2, folders: 0);
        var input = new[] { names[0], sub + suffix, names[1] };
        Assert.All(input, n => Assert.Equal(sub, Path.GetDirectoryName(n)));

        AssertRoutedPerItem(input);
    }

    [Fact]
    public void Create_DevicePrefixedName_UsesPerItemPath()
    {
        var names = MakeMixed(Path.Combine(_root, "装置"), files: 2, folders: 0);
        AssertRoutedPerItem(names.Select(n => @"\\.\" + n).ToArray());
    }

    /// <summary>N2: 長いパスの接頭辞 (<c>\\?\</c>) は今の作りへ。</summary>
    [Fact]
    public void Create_LongPathPrefixedName_UsesPerItemPath()
    {
        var names = MakeMixed(Path.Combine(_root, "長い"), files: 2, folders: 1);
        AssertRoutedPerItem(names.Select(n => @"\\?\" + n).ToArray());
    }

    /// <summary>N2: 親の綴りの途中に「.」か「..」の段がある名前は今の作りへ (3 つとも同じ綴りの親にして、親の違いで落ちないようにする)。</summary>
    [Theory]
    [InlineData(".")]
    [InlineData(@"x\..")]
    public void Create_InteriorDotSegment_UsesPerItemPath(string segment)
    {
        var dir = Path.Combine(_root, "途中の点");
        var names = MakeMixed(dir, files: 3, folders: 0);
        Directory.CreateDirectory(Path.Combine(dir, "x"));
        var input = names.Select(n => Path.Combine(dir, segment, Path.GetFileName(n))).ToArray();
        Assert.Single(input.Select(Path.GetDirectoryName).Distinct(StringComparer.Ordinal));

        AssertRoutedPerItem(input);
    }

    /// <summary>
    /// N1: 「/」を含む名前は、元の綴りのまま今の作りへ (<c>Path.GetDirectoryName</c> が区切りを直すので、元の綴りでの判定とずれる)。
    /// 作れたかどうかは問わない。
    /// </summary>
    [Theory]
    [InlineData("mixed")]
    [InlineData("device")]
    public void Create_NameWithForwardSlash_UsesPerItemPath(string kind)
    {
        var dir = Path.Combine(_root, "斜線");
        var names = MakeMixed(dir, files: 3, folders: 0);
        var input = kind == "mixed"
            // 1 つだけ、最後の区切りを「/」で書く (区切りを直せば、3 つとも親が同じになる)
            ? new[] { names[0], dir + "/" + Path.GetFileName(names[1]), names[2] }
            // 全部を「//?/C:/…」の形で書く (「\\?\」の判定をすり抜ける形)
            : names.Select(n => "//?/" + n.Replace('\\', '/')).ToArray();

        AssertRoutedPerItem(input);
    }

    /// <summary>
    /// 道の判定だけを見る: 選んだ道が今の作り (<see cref="ShellItemBatch.Route.PerItem"/>) で、速い道を試していない
    /// (速い道を試して親を開けなかった・失敗したなら、ShellItems のログが 1 行残る)。作れたかどうか (例外) は問わない。
    /// </summary>
    private void AssertRoutedPerItem(string[] input)
    {
        var route = OnSta(() =>
        {
            _ = Outcome(() => ShellItemBatch.Create(input, out _, _log));
            return ShellItemBatch.LastRoute;
        });

        Assert.Equal(ShellItemBatch.Route.PerItem, route);
        var batchLines = (Directory.Exists(_logDir) ? Directory.GetFiles(_logDir, "app-*.log").SelectMany(File.ReadAllLines) : [])
            .Where(l => l.Contains("ShellItems:", StringComparison.Ordinal));
        Assert.Empty(batchLines);
    }

    /// <summary>F5: ドラッグの呼び出し側。一部が無い → 外した数を知らせ、ログに 1 行、残りでドラッグへ進む (本物の OLE のドラッグの手前で止める)。</summary>
    [Fact]
    public void DoDragDrop_SomeGone_ReportsSkipped_AndDragsTheRest()
    {
        var names = MakeMixed(Path.Combine(_root, "ドラッグ"), files: 4, folders: 1);
        DeleteEntry(names[3]);

        var (effect, skipped, dragged) = OnSta(() =>
        {
            var skips = new List<int>();
            string[]? payload = null;
            ShellDragSource.NativeDragOverrideForTest = (data, count) =>
            {
                payload = TryReadHDrop(data);
                return new DragOutcome(DragDropEffects.Copy, Dropped: true, Unknown: false);
            };
            try
            {
                var e = ShellDragSource.DoDragDrop(names, DragDropEffects.Copy | DragDropEffects.Move, _log, skips.Add).Effect;
                return (e, skips.ToArray(), payload);
            }
            finally
            {
                ShellDragSource.NativeDragOverrideForTest = null;
            }
        });

        Assert.Equal(DragDropEffects.Copy, effect);
        Assert.Equal(new[] { 1 }, skipped);
        Assert.Equal(names.Where((_, i) => i != 3).ToArray(), dragged);
        var lines = Directory.GetFiles(_logDir, "app-*.log").SelectMany(File.ReadAllLines).ToArray();
        Assert.Single(lines, l => l.EndsWith("DragDrop: ドラッグから外しました: 見つからない項目 1 個", StringComparison.Ordinal));
    }

    /// <summary>F5: ドラッグの呼び出し側。全部が無い → None、ログに決まりの 1 行、ドラッグへは進まない。</summary>
    [Fact]
    public void DoDragDrop_AllGone_ReturnsNone_AndDoesNotReachTheDrag()
    {
        var names = MakeMixed(Path.Combine(_root, "全部なし"), files: 2, folders: 1);
        foreach (var n in names)
        {
            DeleteEntry(n);
        }

        var (effect, skipped, reached) = OnSta(() =>
        {
            var skips = new List<int>();
            var calls = 0;
            ShellDragSource.NativeDragOverrideForTest = (_, _) =>
            {
                calls++;
                return new DragOutcome(DragDropEffects.Copy, Dropped: true, Unknown: false);
            };
            try
            {
                var o = ShellDragSource.DoDragDrop(names, DragDropEffects.Copy, _log, skips.Add);
                return (o, skips.ToArray(), calls);
            }
            finally
            {
                ShellDragSource.NativeDragOverrideForTest = null;
            }
        });

        // 始めなかった: 効果は None、落とされていない・分からなくない (取りやめと同じ。「元に戻す」の印を入れない)
        Assert.Equal(new DragOutcome(DragDropEffects.None, Dropped: false, Unknown: false), effect);
        Assert.Equal(0, reached);
        Assert.Equal(new[] { 3 }, skipped);
        var lines = Directory.GetFiles(_logDir, "app-*.log").SelectMany(File.ReadAllLines).ToArray();
        Assert.Single(lines, l => l.EndsWith("DragDrop: ドラッグを始められませんでした: 項目が見つかりません", StringComparison.Ordinal));
    }

    /// <summary>
    /// 「元に戻す」(0.3.0) Task 11 のレビューの直し 3: OLE のドラッグ (の差し替え) が投げた → 落とされたか分からない (<see cref="DragOutcome.Unknown"/>)。
    /// 呼び出し側は印「ドラッグ」を入れる。投げた例外は外へ出さず、ログに WARN を 1 行。
    /// </summary>
    [Fact]
    public void DoDragDrop_DragThrows_ReturnsUnknown()
    {
        var names = MakeMixed(Path.Combine(_root, "投げるドラッグ"), files: 2, folders: 0);

        var outcome = OnSta(() =>
        {
            ShellDragSource.NativeDragOverrideForTest = (_, _) => throw new COMException("テストが作ったドラッグの失敗", unchecked((int)0x80004005));
            try
            {
                return ShellDragSource.DoDragDrop(names, DragDropEffects.Copy | DragDropEffects.Move, _log);
            }
            finally
            {
                ShellDragSource.NativeDragOverrideForTest = null;
            }
        });

        Assert.Equal(new DragOutcome(DragDropEffects.None, Dropped: false, Unknown: true), outcome);
        var lines = Directory.GetFiles(_logDir, "app-*.log").SelectMany(File.ReadAllLines).ToArray();
        Assert.Single(lines, l => l.Contains("DragDrop: ドラッグに失敗しました", StringComparison.Ordinal));
    }

    /// <summary>F3: 右クリックのメニューは、無い項目が 1 つでもあれば、今の「作れませんでした」と同じく出さない (残りだけのメニューにしない)。</summary>
    [Fact]
    public void ShowForItems_OneGone_DoesNotBuildAMenuForTheRest()
    {
        var names = MakeMixed(Path.Combine(_root, "メニュー"), files: 3, folders: 0);
        DeleteEntry(names[1]);

        var built = OnSta(() =>
        {
            var host = new ShellContextMenuHost(_log);
            var counts = new List<int>();
            host.ItemsMenuOverrideForTest = counts.Add;
            host.ShowForItemsAsync(new IntPtr(1), default, names, Array.Empty<CustomMenuItem>()).GetAwaiter().GetResult();
            return counts.ToArray();
        });

        Assert.Empty(built);
        var lines = Directory.GetFiles(_logDir, "app-*.log").SelectMany(File.ReadAllLines).ToArray();
        var line = Assert.Single(lines, l => l.Contains("ShellMenu: 右クリックメニューを作れませんでした", StringComparison.Ordinal));
        Assert.Contains("見つからない項目 1 個", line, StringComparison.Ordinal);
    }

    /// <summary>見張り: 全部があれば、全部の項目でメニューを作る (差し替え口に届く)。</summary>
    [Fact]
    public void ShowForItems_AllPresent_BuildsTheMenuForAll()
    {
        var names = MakeMixed(Path.Combine(_root, "メニュー全部"), files: 3, folders: 1);

        var built = OnSta(() =>
        {
            var host = new ShellContextMenuHost(_log);
            var counts = new List<int>();
            host.ItemsMenuOverrideForTest = counts.Add;
            host.ShowForItemsAsync(new IntPtr(1), default, names, Array.Empty<CustomMenuItem>()).GetAwaiter().GetResult();
            return counts.ToArray();
        });

        Assert.Equal(new[] { names.Length }, built);
    }

    /// <summary>設計書 5.3 の「計画で確かめる」: 無い名前に対して、子を直す呼び出しが失敗を返す (外して数える)。</summary>
    [Fact]
    public void Create_OneNameGone_SkipsItAndCountsIt()
    {
        var dir = Path.Combine(_root, "02_文書");
        var names = MakeMixed(dir, files: 6, folders: 4);
        var gone = names[5];
        DeleteEntry(gone);
        var expected = names.Where(n => n != gone).ToArray();

        var (paths, missing, route) = OnSta(() =>
        {
            var items = ShellItemBatch.Create(names, out var m, _log);
            try
            {
                return (items.Select(i => i.FileSystemPath).ToArray(), m, ShellItemBatch.LastRoute);
            }
            finally
            {
                DisposeAll(items);
            }
        });

        Assert.Equal(1, missing);
        Assert.Equal(ShellItemBatch.Route.SameParent, route);
        Assert.Equal(expected, paths);
    }

    [Fact]
    public void Create_AllGone_ReturnsEmpty_CountsAll()
    {
        var dir = Path.Combine(_root, "空");
        var names = MakeMixed(dir, files: 3, folders: 2);
        foreach (var n in names)
        {
            DeleteEntry(n);
        }

        var (count, missing) = OnSta(() =>
        {
            var items = ShellItemBatch.Create(names, out var m, _log);
            var c = items.Count;
            DisposeAll(items);
            return (c, m);
        });

        Assert.Equal(0, count);
        Assert.Equal(names.Length, missing);
    }

    [Fact]
    public void Create_MixedParents_UsesPerItemPath()
    {
        var a = MakeMixed(Path.Combine(_root, "A"), files: 3, folders: 1);
        var b = MakeMixed(Path.Combine(_root, "B"), files: 2, folders: 1);
        var names = new[] { a[0], b[0], a[1], b[1], a[2], b[2], a[3] };

        var (paths, missing, route) = OnSta(() =>
        {
            var items = ShellItemBatch.Create(names, out var m, _log);
            try
            {
                return (items.Select(i => i.FileSystemPath).ToArray(), m, ShellItemBatch.LastRoute);
            }
            finally
            {
                DisposeAll(items);
            }
        });

        Assert.Equal(0, missing);
        Assert.Equal(ShellItemBatch.Route.PerItem, route);
        Assert.Equal(names, paths);
    }

    /// <summary>見張り: 親が混ざる選択は今の作りのまま (無い項目があれば、今までどおり例外)。</summary>
    [Fact]
    public void Create_MixedParents_OneGone_ThrowsAsBefore()
    {
        var a = MakeMixed(Path.Combine(_root, "A"), files: 2, folders: 0);
        var b = MakeMixed(Path.Combine(_root, "B"), files: 2, folders: 0);
        DeleteEntry(b[1]);
        var names = new[] { a[0], b[0], a[1], b[1] };

        var error = OnSta<Exception?>(() =>
        {
            try
            {
                var items = ShellItemBatch.Create(names, out _, _log);
                DisposeAll(items);
                return null;
            }
            catch (Exception ex)
            {
                return ex;
            }
        });

        Assert.IsType<FileNotFoundException>(error);
    }

    [Fact]
    public void Create_NameWithSpecialCharacters()
    {
        var dir = Path.Combine(_root, "特殊 #名前");
        Directory.CreateDirectory(dir);
        var names = new[]
        {
            Path.Combine(dir, "見積 #1 100% & 予算.v2.txt"),
            Path.Combine(dir, "企画　０１ (改).txt"),
            Path.Combine(dir, "a&b%20c#d.e.f.dat"),
            Path.Combine(dir, "資料 #2&3% 第１版"),
        };
        File.WriteAllBytes(names[0], Array.Empty<byte>());
        File.WriteAllBytes(names[1], Array.Empty<byte>());
        File.WriteAllBytes(names[2], Array.Empty<byte>());
        Directory.CreateDirectory(names[3]);

        var (paths, missing, route, hdrop) = OnSta(() =>
        {
            var items = ShellItemBatch.Create(names, out var m, _log);
            try
            {
                return (items.Select(i => i.FileSystemPath).ToArray(), m, ShellItemBatch.LastRoute, ReadHDrop(items));
            }
            finally
            {
                DisposeAll(items);
            }
        });

        Assert.Equal(0, missing);
        Assert.Equal(ShellItemBatch.Route.SameParent, route);
        Assert.Equal(names, paths);
        Assert.Equal(names, hdrop);
    }

    /// <summary>速い道の中で想定外の例外が出たら、作りかけを捨てて今の作りでやり直し、ログに 1 行 (例外の型だけ) を書く。</summary>
    [Fact]
    public void Create_FastPathThrows_RedoesPerItem_AndLogsOnce()
    {
        var names = MakeMixed(Path.Combine(_root, "やり直し"), files: 4, folders: 0);

        var (paths, missing, route, faults) = OnSta(() =>
        {
            var faultCalls = 0;
            ShellItemBatch.FaultForTest = index =>
            {
                faultCalls++;
                if (index == 2)
                {
                    throw new InvalidComObjectException("架空の失敗");
                }
            };
            try
            {
                var items = ShellItemBatch.Create(names, out var m, _log);
                try
                {
                    return (items.Select(i => i.FileSystemPath).ToArray(), m, ShellItemBatch.LastRoute, faultCalls);
                }
                finally
                {
                    DisposeAll(items);
                }
            }
            finally
            {
                ShellItemBatch.FaultForTest = null;
            }
        });

        Assert.Equal(3, faults); // 0, 1, 2 番目で呼ばれ、2 番目で投げた
        Assert.Equal(0, missing);
        Assert.Equal(ShellItemBatch.Route.FallbackAfterError, route);
        Assert.Equal(names, paths);
        var lines = Directory.GetFiles(_logDir, "app-*.log").SelectMany(File.ReadAllLines).ToArray();
        var line = Assert.Single(lines);
        Assert.Contains("InvalidComObjectException", line, StringComparison.Ordinal);
        Assert.DoesNotContain(_root, line, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("やり直し", line, StringComparison.Ordinal);
    }

    /// <summary>
    /// 1500 個を同じ親から作る時間。ふつうの走り (<c>dotnet test</c>) では上限を 1000 ms にする: ビルドの直後など重い負荷の中でも落ちず、
    /// 今までの作り方 (1 つずつ、約 4500 ms) へ戻ったことは捕まえる。200 ms の目標は、環境変数 <c>TND_PERF_STRICT</c> が在るときだけ主張する。
    /// 厳しい形は、手の空いた PC で次のように走らせる (PowerShell): <c>$env:TND_PERF_STRICT = '1'; dotnet test tests/TndFinder.Shell.Tests --filter Category=Perf</c>。
    /// 時間に依らない主張 (速い道・個数・見つからない数・データの入れ物) は、どちらの形でも主張する。
    /// </summary>
    [Fact]
    [Trait("Category", "Perf")]
    public void Create_1500Items_IsFast()
    {
        var dir = Path.Combine(_root, "多い");
        Directory.CreateDirectory(dir);
        var names = new string[1500];
        var making = Stopwatch.StartNew();
        for (var i = 0; i < names.Length; i++)
        {
            names[i] = Path.Combine(dir, $"item-{i + 1:0000}.dat");
            File.WriteAllBytes(names[i], Array.Empty<byte>());
            if (making.Elapsed > TimeSpan.FromSeconds(60))
            {
                Assert.Fail($"1500 個の空ファイルを作るのに 60 秒を超えました ({i + 1} 個目)。計測をやめます。");
            }
        }

        var (runs, observed) = OnSta(() =>
        {
            var times = new double[3];
            var seen = new List<(ShellItemBatch.Route Route, int Missing, int Count, bool HasData)>();
            for (var r = 0; r < times.Length; r++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                List<ShellItem>? items = null;
                ShellItemArray? array = null;
                ComIDataObject? data = null;
                try
                {
                    var sw = Stopwatch.StartNew();
                    items = ShellItemBatch.Create(names, out var missing, _log);
                    array = new ShellItemArray(items);
                    data = array.ToDataObject();
                    sw.Stop();
                    times[r] = sw.Elapsed.TotalMilliseconds;
                    seen.Add((ShellItemBatch.LastRoute, missing, items.Count, data is not null));
                }
                finally
                {
                    if (data is not null && Marshal.IsComObject(data))
                    {
                        Marshal.ReleaseComObject(data);
                    }

                    ((IDisposable?)array)?.Dispose();
                    if (items is not null)
                    {
                        DisposeAll(items);
                    }
                }
            }

            return (times, seen.ToArray());
        }, TimeSpan.FromMinutes(3));

        Assert.All(observed, o =>
        {
            Assert.Equal(ShellItemBatch.Route.SameParent, o.Route);
            Assert.Equal(0, o.Missing);
            Assert.Equal(1500, o.Count);
            Assert.True(o.HasData);
        });
        var sorted = runs.OrderBy(t => t).ToArray();
        _output.WriteLine($"1500 個: 最小 {sorted[0]:F1} ms / 中央 {sorted[1]:F1} ms (3 回: {string.Join(", ", runs.Select(t => t.ToString("F1")))})");
        var strict = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("TND_PERF_STRICT"));
        var limit = strict ? 200 : 1000;
        Assert.True(sorted[0] < limit, $"最小 {sorted[0]:F1} ms (中央 {sorted[1]:F1} ms) が {limit} ms 以上 ({(strict ? "TND_PERF_STRICT あり" : "ふつうの走り")})");
    }

    private static string[] MakeMixed(string dir, int files, int folders)
    {
        Directory.CreateDirectory(dir);
        var names = new List<string>();
        // 入力の順を、名前の並び順と違えておく (返りの順が入力の順であることを見るため)
        for (var i = files; i >= 1; i--)
        {
            var p = Path.Combine(dir, $"見積_{i:00}.txt");
            File.WriteAllBytes(p, Array.Empty<byte>());
            names.Add(p);
        }

        for (var i = 1; i <= folders; i++)
        {
            var p = Path.Combine(dir, $"資料_{i:00}");
            Directory.CreateDirectory(p);
            names.Insert(Math.Min(names.Count, i * 2 - 1), p);
        }

        return names.ToArray();
    }

    private static void DeleteEntry(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path);
        }
        else
        {
            File.Delete(path);
        }
    }

    private static void DisposeAll(List<ShellItem> items)
    {
        foreach (var i in items)
        {
            i.Dispose();
        }
    }

    /// <summary>項目から <c>ShellItemArray.ToDataObject</c> を作り、CF_HDROP (<c>cfFormat = 15</c>、<c>TYMED_HGLOBAL</c>) のパスを順に読む。</summary>
    private static string[] ReadHDrop(List<ShellItem> items) => ReadPayload(items).HDrop;

    private sealed record Payload(string[] HDrop, Offer[] Formats, string[] IdList);

    /// <summary>データの入れ物の中身: CF_HDROP のパス、出す形式 (DATADIR_GET)、Shell IDList Array の各項目のパス (順のまま)。</summary>
    private static Payload ReadPayload(List<ShellItem> items)
    {
        var array = new ShellItemArray(items);
        ComIDataObject? data = null;
        try
        {
            data = array.ToDataObject() ?? throw new InvalidOperationException("データの入れ物がありません");
            return new Payload(TryReadHDrop(data) ?? throw new InvalidOperationException("CF_HDROP がありません"), ReadFormats(data), ReadIdList(data));
        }
        finally
        {
            if (data is not null && Marshal.IsComObject(data))
            {
                Marshal.ReleaseComObject(data);
            }

            ((IDisposable)array).Dispose();
        }
    }

    /// <summary>出す形式 (DATADIR_GET) を全部読む: 形式・見え方・番号・渡し方 (tymed)。列挙の失敗 (S_OK でも S_FALSE でもない返り) は例外にする。</summary>
    private static Offer[] ReadFormats(ComIDataObject data)
    {
        const int S_OK = 0;
        const int S_FALSE = 1;
        var e = data.EnumFormatEtc(DATADIR.DATADIR_GET) ?? throw new InvalidOperationException("形式の列挙子がありません");
        try
        {
            var list = new List<Offer>();
            var one = new FORMATETC[1];
            var fetched = new int[1];
            while (true)
            {
                var hr = e.Next(1, one, fetched);
                if (hr == S_FALSE || (hr == S_OK && fetched[0] == 0))
                {
                    break; // ふつうの終わり
                }

                if (hr != S_OK)
                {
                    throw new InvalidOperationException($"形式の列挙に失敗しました (HRESULT 0x{hr:X8})");
                }

                list.Add(new Offer(one[0].cfFormat, one[0].dwAspect, one[0].lindex, one[0].tymed));
            }

            return list.ToArray();
        }
        finally
        {
            Marshal.ReleaseComObject(e);
        }
    }

    private sealed record Offer(short Format, DVASPECT Aspect, int Index, TYMED Media);

    /// <summary>新しい形式の一覧が、古い 1 件 (形式・見え方・番号が同じで、渡し方を全部含む) を出しているか。</summary>
    private static bool Covers(IEnumerable<Offer> offers, Offer old) =>
        offers.Any(o => o.Format == old.Format && o.Aspect == old.Aspect && o.Index == old.Index && (o.Media & old.Media) == old.Media);

    /// <summary>Shell IDList Array (CIDA): <c>cidl</c>、<c>aoffset[cidl + 1]</c>。0 番が親、1 番から子。親と子をつないでパスに直す。</summary>
    private static string[] ReadIdList(ComIDataObject data)
    {
        var format = new FORMATETC { cfFormat = (short)RegisterClipboardFormat("Shell IDList Array"), ptd = IntPtr.Zero, dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = -1, tymed = TYMED.TYMED_HGLOBAL };
        data.GetData(ref format, out var medium);
        try
        {
            var p = GlobalLock(medium.unionmember);
            try
            {
                var cidl = Marshal.ReadInt32(p);
                var parent = p + Marshal.ReadInt32(p, 4);
                var paths = new string[cidl];
                for (var i = 0; i < cidl; i++)
                {
                    var child = p + Marshal.ReadInt32(p, 4 * (i + 2));
                    var full = ILCombine(parent, child);
                    try
                    {
                        var buf = new char[32768];
                        paths[i] = SHGetPathFromIDListEx(full, buf, buf.Length, 0) ? new string(buf, 0, Array.IndexOf(buf, '\0')) : "(パスなし)";
                    }
                    finally
                    {
                        ILFree(full);
                    }
                }

                return paths;
            }
            finally
            {
                GlobalUnlock(medium.unionmember);
            }
        }
        finally
        {
            ReleaseStgMedium(ref medium);
        }
    }

    /// <summary>CF_HDROP のパスを順に読む (読めなければ null。差し替え口の中でも使うので、主張はしない)。</summary>
    private static string[]? TryReadHDrop(ComIDataObject data)
    {
        var format = new FORMATETC { cfFormat = 15, ptd = IntPtr.Zero, dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = -1, tymed = TYMED.TYMED_HGLOBAL };
        try
        {
            data.GetData(ref format, out var medium);
            try
            {
                var hDrop = medium.unionmember;
                var count = NativeMethods.DragQueryFile(hDrop, 0xFFFFFFFF, null, 0);
                var paths = new string[count];
                for (uint i = 0; i < count; i++)
                {
                    var len = NativeMethods.DragQueryFile(hDrop, i, null, 0);
                    var buf = new char[len + 1];
                    var got = NativeMethods.DragQueryFile(hDrop, i, buf, (uint)buf.Length);
                    paths[i] = new string(buf, 0, (int)got);
                }

                return paths;
            }
            finally
            {
                ReleaseStgMedium(ref medium);
            }
        }
        catch (COMException)
        {
            return null;
        }
    }

    /// <summary>作った結果を 1 つの文字列にする (作れたらパスの並び、投げたら例外の型)。作った項目は破棄する。</summary>
    private static string Outcome(Func<List<ShellItem>> build)
    {
        try
        {
            var items = build();
            try
            {
                return "ok: " + string.Join(" | ", items.Select(i => i.FileSystemPath));
            }
            finally
            {
                DisposeAll(items);
            }
        }
        catch (Exception ex)
        {
            return "throw: " + ex.GetType().Name;
        }
    }

    private T OnSta<T>(Func<T> work, TimeSpan? limit = null)
    {
        T result = default!;
        Exception? error = null;
        var t = new Thread(() =>
        {
            try
            {
                result = work();
            }
            catch (Exception ex)
            {
                error = ex;
            }
        })
        {
            // 止まったシェルの呼び出しが、テストの終わったあとも実行プロセスを生かし続けないように
            IsBackground = true,
        };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        if (!t.Join(limit ?? TimeSpan.FromSeconds(60)))
        {
            _workerStillRunning = true;
            Assert.Fail("STA のスレッドが時間内に終わりませんでした (一時フォルダーは消さずに残します)");
        }
        if (error is not null)
        {
            throw new InvalidOperationException("STA のスレッドで失敗しました", error);
        }

        return result;
    }

    [DllImport("ole32.dll")]
    private static extern void ReleaseStgMedium(ref STGMEDIUM medium);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegisterClipboardFormatW")]
    private static extern uint RegisterClipboardFormat(string format);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(IntPtr hMem);

    [DllImport("shell32.dll")]
    private static extern IntPtr ILCombine(IntPtr pidl1, IntPtr pidl2);

    [DllImport("shell32.dll")]
    private static extern void ILFree(IntPtr pidl);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHGetPathFromIDListEx")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SHGetPathFromIDListEx(IntPtr pidl, [Out] char[] path, int cchPath, int flags);
}
