using TndFinder.Core.Model;

namespace TndFinder.Core.Listing;

/// <summary>
/// フォルダーの中身を 1 件ずつ返す (実装は Task 12)。
/// <para>
/// 契約: 失敗は列挙の途中で例外として投げる。Win32 のコードは <see cref="System.ComponentModel.Win32Exception"/>
/// (<c>NativeErrorCode</c>) か <see cref="IOException"/> (<c>HResult &amp; 0xFFFF</c>) に載せる。
/// <paramref name="ct"/> がキャンセルされたら <see cref="OperationCanceledException"/> で抜ける。
/// </para>
/// </summary>
public interface IFolderEnumerator
{
    IAsyncEnumerable<ListingEntry> EnumerateAsync(string path, CancellationToken ct);
}
