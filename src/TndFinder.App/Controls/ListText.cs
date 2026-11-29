using System.Windows;

namespace TndFinder.App.Controls;

/// <summary>
/// 一覧の行の文字 (一覧の名前と各列・フォルダーツリーの項目・左ペインのお気に入りのリスト) の大きさと書体の 1 か所の定義 (feedback-1 F07)。
/// 行の TextBlock はこれを <c>{DynamicResource {x:Static controls:ListText.FontSizeKey}}</c> で明示的に使う。
/// <para>
/// 大きさは Windows のメッセージの書体の大きさ + 1 (<see cref="FontSize"/>。既定 9 pt = 12 px なので 13。ui-refresh 設計 5 章の「文字」)。
/// システムの値への追従は残す: <see cref="Services.ThemeService"/> が起動時・テーマの変更・システムの設定の変更のたびに <see cref="Apply"/> で張り直す。
/// 明示しないと、TextBlock の既定値は「Fluent のテーマを当てる前に TextBlock の型が初期化されたか」で 12 にも 14 にもなり
/// (本物の起動では static App() が先に TextBox を初期化するので 12)、Fluent の TreeViewItem のテンプレートは見出しに 14 を入れる。
/// </para>
/// </summary>
public static class ListText
{
    /// <summary>行の文字の大きさのリソースキー (<c>app.Resources</c>。値は <see cref="FontSize"/>)。</summary>
    public const string FontSizeKey = "Tnd.ListFontSize";

    /// <summary>
    /// 一覧の中の行でない文字 (一覧の帯・空のときの案内・お気に入りバー) の大きさのリソースキー: システムのメッセージの書体の大きさそのまま (既定 12)。
    /// </summary>
    public static ResourceKey UiFontSizeKey => SystemFonts.MessageFontSizeKey;

    /// <summary>書体のリソースキー (システムのメッセージの書体)。</summary>
    public static ResourceKey FontFamilyKey => SystemFonts.MessageFontFamilyKey;

    /// <summary>行の文字の大きさ: システムのメッセージの書体の大きさ + 1。</summary>
    public static double FontSize => SystemFonts.MessageFontSize + 1;

    /// <summary>今のシステムの値で <see cref="FontSizeKey"/> を張り直す。</summary>
    internal static void Apply(ResourceDictionary resources)
    {
        // 同じ値なら入れ直さない (アプリのリソースの変更は窓の木を全部たどる。背景の色を選ぶたびに走らないように。U-C の修正 X8)
        if (resources[FontSizeKey] is double current && current == FontSize)
        {
            return;
        }
        resources[FontSizeKey] = FontSize;
    }
}
