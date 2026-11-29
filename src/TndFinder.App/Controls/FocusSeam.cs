using System.Windows;

namespace TndFinder.App.Controls;

/// <summary>
/// 確認用ハーネスだけが設定する、本物のキーボード フォーカスの共通の受け口 (U-A 修正 V6)。設定されていると、差し込み口を持たない
/// フォーカスの呼び出し (アドレスの編集の欄、お気に入り・親タブの名前の変更の欄、一覧のキー・押下・右ボタン) は、本物の
/// <see cref="UIElement.Focus"/> / <c>Keyboard.Focus</c> の代わりに種類と宛先をこれへ渡すだけになる (画面外の窓が前面になって利用者の入力を奪わないように)。
/// 製品のコードは設定しない (既定 null = 今までどおり本物のフォーカス)。
/// </summary>
internal static class FocusSeam
{
    /// <summary>受け口 (種類、宛先)。null なら本物のフォーカス。</summary>
    internal static Action<string, UIElement>? Fallback { get; set; }

    /// <summary>受け口があれば渡して true、無ければ何もせず false (呼び出し側が本物のフォーカスを入れる)。</summary>
    internal static bool Redirect(string kind, UIElement target)
    {
        if (Fallback is not { } fallback)
        {
            return false;
        }
        fallback(kind, target);
        return true;
    }
}
