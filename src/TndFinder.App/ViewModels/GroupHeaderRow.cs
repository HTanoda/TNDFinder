namespace TndFinder.App.ViewModels;

/// <summary>
/// グループ化した一覧の見出しの行 (<see cref="FileListViewModel.Rows"/> にだけ入る。0.2.4 K03、設計書 3.3)。
/// <paramref name="Key"/> はグループの内部の名前 (読み直しの前後で同じグループなら同じ値)、<paramref name="Title"/> は見出しの文字 (数は入れない)、
/// <paramref name="Count"/> はそのグループの項目の数 (畳んでいても全部の数)。選択・件数・操作の対象にはならない。
/// <paramref name="CanCollapse"/> は畳む・開くが効くか (0.2.5 設計書 4.3: 絞り込み欄が空のとき true。false のとき画面は開閉の印を出さない)。
/// <paramref name="Collapsed"/> は畳んでいるか (<paramref name="CanCollapse"/> が true で、キーがタブの畳んだ集まりに在るとき true。
/// 畳んだグループの項目は Rows に入らない)。
/// </summary>
public sealed record GroupHeaderRow(string Key, string Title, int Count, bool Collapsed, bool CanCollapse);
