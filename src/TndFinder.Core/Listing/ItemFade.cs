namespace TndFinder.Core.Listing;

/// <summary>
/// 沈める項目 (名前を Text3、アイコンを不透明度 0.5 で描く項目) の判定 (純粋関数。ui-refresh 設計 5.8)。
/// 一覧の各表示形式とツリーが同じこの関数を引く。
/// </summary>
public static class ItemFade
{
    /// <summary>Win32 の FILE_ATTRIBUTE_HIDDEN。</summary>
    public const uint HiddenAttribute = 0x2;

    /// <summary>
    /// 名前が <c>~$</c> で始まる (Ordinal。Office の一時ファイル。コピーで隠し属性が落ちたものもあるので名前だけで沈める)、
    /// または隠し属性 (<see cref="HiddenAttribute"/>) が立っている。システム属性だけでは沈めない。
    /// </summary>
    public static bool IsFaded(string name, uint attributes) => IsHiddenItem(name, attributes);

    /// <summary>
    /// 「隠し項目」の決まり (0.2.4。既定では一覧とツリーに出さない。<c>list.showHidden</c> が true のときは出して沈める)。
    /// 判定は <see cref="IsFaded"/> と同じ: 隠し属性が立っている、または名前が <c>~$</c> で始まる (Ordinal)。システム属性だけでは隠さない。
    /// </summary>
    public static bool IsHiddenItem(string name, uint attributes) =>
        (attributes & HiddenAttribute) != 0 || (name is not null && name.StartsWith("~$", StringComparison.Ordinal));

    /// <summary>
    /// 「隠しファイルを表示」でも出さないファイル (0.2.5 設計 5.1、L03。エクスプローラーと同じ): 隠し属性が立っていて、フォルダーでなく、
    /// 名前が <c>~</c> で始まる (Ordinal)。フォルダーは対象外 (ツリーと一覧で今までどおり出す)。
    /// </summary>
    public static bool IsProtectedLikeFile(string name, uint attributes, bool isDirectory) =>
        !isDirectory && (attributes & HiddenAttribute) != 0 && name is not null && name.StartsWith('~');

    /// <summary>
    /// 一覧に出さない項目か。<paramref name="showHidden"/> が true なら <see cref="IsProtectedLikeFile"/> だけ、
    /// false なら <see cref="IsHiddenItem"/> (0.2.4 の決まりのまま)。
    /// </summary>
    public static bool IsHiddenFromList(string name, uint attributes, bool isDirectory, bool showHidden) =>
        showHidden ? IsProtectedLikeFile(name, attributes, isDirectory) : IsHiddenItem(name, attributes);
}
