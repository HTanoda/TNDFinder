using TndFinder.Core.Network;

namespace TndFinder.Core.Listing;

/// <summary>
/// 一覧を読めなかった例外から、ログに書く Windows のエラーコードを取る。
/// <see cref="Win32ErrorClassifier.CodeOf"/> の答えを先に使う (切断・不在の分類と食い違わないため)。
/// それが null のとき (UnauthorizedAccessException など) だけ、HResult が Win32 施設 (上位 16 ビットが 0x8007) なら下位 16 ビットを使う。
/// </summary>
public static class ListingFailureCode
{
    public static int? Of(Exception ex)
    {
        if (Win32ErrorClassifier.CodeOf(ex) is int code)
        {
            return code;
        }

        var hr = ex.HResult;
        return ((hr >> 16) & 0xFFFF) == 0x8007 ? hr & 0xFFFF : null;
    }
}
