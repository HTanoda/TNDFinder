using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using TndFinder.Core.Listing;
using TndFinder.Core.Model;
using TndFinder.Core.Paths;
using Vanara.Windows.Shell;

namespace TndFinder.Shell;

/// <summary>
/// フォルダーの中身を列挙する。
/// <para>
/// ドライブ・UNC のパスは <c>FindFirstFileExW</c> (<c>FindExInfoBasic</c>, <c>FIND_FIRST_EX_LARGE_FETCH</c>) で、
/// 特別な場所 (PC、ごみ箱、<c>shell:</c>、<c>::{CLSID}</c>) は Vanara <see cref="ShellFolder"/> で列挙する。
/// </para>
/// <para>
/// スレッド: 列挙のループは <c>MoveNextAsync</c> を呼んだスレッドで<b>同期的に</b>回る (Win32 の列挙に非同期版は無い)。
/// 呼び出し元 (<c>FolderListingService</c>) が <c>Task.Run</c> のワーカーで回すことを前提とし、UI スレッドからは呼ばないこと。
/// </para>
/// </summary>
public sealed class ShellEnumerator : IFolderEnumerator
{
    private const string FolderTypeKey = "\0folder";

    private readonly ConcurrentDictionary<string, string> _typeNames = new(StringComparer.Ordinal);

    public async IAsyncEnumerable<ListingEntry> EnumerateAsync(string path, [EnumeratorCancellation] CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var target = PathNormalizer.TrimPath(path);
        var kind = PathNormalizer.Classify(target);
        if (kind == PathKind.Special)
        {
            target = target.Trim();
        }

        if (kind == PathKind.Special && KnownPaths.TryResolve(target, out var resolved))
        {
            // デスクトップ・ダウンロードは実パスに解決される。PC などは CLSID のまま。
            target = resolved;
            kind = PathNormalizer.Classify(resolved);
        }

        IEnumerable<ListingEntry> source = kind switch
        {
            PathKind.Absolute or PathKind.Unc => EnumerateFileSystem(target, ct),
            PathKind.Special => EnumerateShell(target, ct),
            _ => throw new Win32Exception(NativeMethods.ERROR_INVALID_NAME),
        };

        foreach (var entry in source)
        {
            yield return entry;
        }

        // 非同期の待ちは無い (上の説明のとおり同期ループ)。async iterator の形を保つための完了済み await。
        await Task.CompletedTask.ConfigureAwait(false);
    }

    private IEnumerable<ListingEntry> EnumerateFileSystem(string dir, CancellationToken ct)
    {
        // 長いパスだけ \\?\ を付ける (LongPath)。項目は名前だけを返すので、接頭辞は外へ出ない。
        var pattern = LongPath.ForWin32(dir.TrimEnd('\\', '/')) + "\\*";
        using var handle = NativeMethods.FindFirstFileEx(
            pattern,
            NativeMethods.FindExInfoBasic,
            out var data,
            NativeMethods.FindExSearchNameMatch,
            IntPtr.Zero,
            NativeMethods.FIND_FIRST_EX_LARGE_FETCH);

        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastPInvokeError();
            if (error is NativeMethods.ERROR_FILE_NOT_FOUND or NativeMethods.ERROR_NO_MORE_FILES)
            {
                // 項目 0 件のフォルダー (ドライブのルートなど "." が無い場所) でもここに来る。
                // フォルダーとして在るなら空、それ以外は本当の失敗として返す。
                ThrowUnlessDirectoryExists(dir);
                yield break;
            }
            throw new Win32Exception(error);
        }

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var name = data.cFileName;
            if (name is not "." and not "..")
            {
                yield return ToEntry(in data);
            }

            if (!NativeMethods.FindNextFile(handle, out data))
            {
                var error = Marshal.GetLastPInvokeError();
                if (error == NativeMethods.ERROR_NO_MORE_FILES)
                {
                    yield break;
                }
                throw new Win32Exception(error);
            }
        }
    }

    private static void ThrowUnlessDirectoryExists(string dir)
    {
        var attributes = NativeMethods.GetFileAttributes(LongPath.ForWin32(dir));
        if (attributes == NativeMethods.INVALID_FILE_ATTRIBUTES)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
        if ((attributes & NativeMethods.FILE_ATTRIBUTE_DIRECTORY) == 0)
        {
            throw new Win32Exception(NativeMethods.ERROR_DIRECTORY);
        }
    }

    private ListingEntry ToEntry(in NativeMethods.WIN32_FIND_DATAW data)
    {
        var isDirectory = (data.dwFileAttributes & NativeMethods.FILE_ATTRIBUTE_DIRECTORY) != 0;
        return new ListingEntry
        {
            Name = data.cFileName,
            IsDirectory = isDirectory,
            Size = isDirectory ? 0 : ((long)data.nFileSizeHigh << 32) | data.nFileSizeLow,
            Modified = DateTimeOffset.FromFileTime(data.ftLastWriteTime.ToInt64()),
            Attributes = data.dwFileAttributes,
            TypeText = TypeTextFor(data.cFileName, isDirectory),
            ParsingName = null,
        };
    }

    /// <summary>種類名を拡張子ごとに 1 回だけ引く (属性指定のみ。ネットワーク先のファイルには触れない)。</summary>
    private string TypeTextFor(string name, bool isDirectory)
    {
        if (isDirectory)
        {
            return _typeNames.GetOrAdd(FolderTypeKey, _ => NativeMethods.TypeNameByAttributes("folder", NativeMethods.FILE_ATTRIBUTE_DIRECTORY));
        }
        var ext = Path.GetExtension(name).ToLowerInvariant();
        return _typeNames.GetOrAdd(ext, e =>
        {
            var text = NativeMethods.TypeNameByAttributes("file" + e, NativeMethods.FILE_ATTRIBUTE_NORMAL);
            return text.Length > 0 ? text : (e.Length > 1 ? e[1..].ToUpperInvariant() + " ファイル" : "ファイル");
        });
    }

    private IEnumerable<ListingEntry> EnumerateShell(string parsingName, CancellationToken ct)
    {
        ShellFolder folder;
        try
        {
            folder = new ShellFolder(parsingName);
        }
        catch (COMException ex)
        {
            throw ToWin32(ex);
        }
        catch (Exception ex) when (ex is ArgumentException or FileNotFoundException or DirectoryNotFoundException)
        {
            throw new Win32Exception(NativeMethods.ERROR_PATH_NOT_FOUND, ex.Message);
        }

        using (folder)
        {
            IEnumerator<ShellItem> it;
            try
            {
                it = folder.EnumerateChildren(FolderItemFilter.Folders | FolderItemFilter.NonFolders).GetEnumerator();
            }
            catch (COMException ex)
            {
                throw ToWin32(ex);
            }

            using (it)
            {
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    ShellItem child;
                    try
                    {
                        if (!it.MoveNext())
                        {
                            yield break;
                        }
                        child = it.Current;
                    }
                    catch (COMException ex)
                    {
                        throw ToWin32(ex);
                    }

                    ListingEntry? entry;
                    using (child)
                    {
                        entry = ToShellEntry(child);
                    }
                    if (entry != null)
                    {
                        yield return entry;
                    }
                }
            }
        }
    }

    private ListingEntry? ToShellEntry(ShellItem child)
    {
        try
        {
            var isFolder = child.IsFolder;
            return new ListingEntry
            {
                Name = child.Name ?? "",
                ParsingName = child.ParsingName,
                IsDirectory = isFolder,
                Size = 0,
                Modified = default,
                Attributes = isFolder ? NativeMethods.FILE_ATTRIBUTE_DIRECTORY : 0,
                TypeText = isFolder ? TypeTextFor("", isDirectory: true) : TypeTextFor(child.Name ?? "", isDirectory: false),
            };
        }
        catch (COMException)
        {
            // 1 項目の属性が取れないだけなら、その項目だけ飛ばして続ける。
            return null;
        }
    }

    private static Win32Exception ToWin32(COMException ex)
    {
        var hr = ex.HResult;
        // HRESULT_FROM_WIN32 (0x8007xxxx) なら Win32 コードを取り出す。
        var code = (hr & unchecked((int)0xFFFF0000)) == unchecked((int)0x80070000) ? hr & 0xFFFF : hr;
        return new Win32Exception(code, ex.Message);
    }
}
