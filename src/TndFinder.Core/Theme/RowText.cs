namespace TndFinder.Core.Theme;

/// <summary>
/// 行の状態 (ホバー・選択) ごとの「沈める文字」(text-3 で描く文字: 沈める項目の名前、ツリーの隠しフォルダー・「さらに」・読み込み中) の色。
/// 2026-11-14 の利用者の方針 2: 「ホバー中の行では text-3 の文字を text-2 に、選択中の行では text-1 にする」(選択はホバーより勝つ。
/// 非アクティブなペインの選択も選択)。前の決定「選択行の上の沈める項目は text-2」(ui-refresh Task 7) を置き換える。
/// App の行のテンプレート (FileListView・FolderTree) は同じ規則を XAML のトリガーで書き、確認用ハーネスがこの関数と突き合わせる。
/// </summary>
public static class RowText
{
    /// <summary>沈める文字のトークン: 選択中 → Text1、ホバー中 (選択なし) → Text2、どちらでもない → Text3。</summary>
    public static Token Faded(bool hovered, bool selected) => selected ? Token.Text1 : hovered ? Token.Text2 : Token.Text3;
}
