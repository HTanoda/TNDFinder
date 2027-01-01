# TND Finder

前の日の続きから、すぐに仕事を始められる Windows のファイルマネージャーです。
画面をいくつかの「ペイン」に分け、ペインごとにフォルダーをタブで開けます。その並びを、仕事ごとの「親タブ」にまとめておけます。

![TND Finder の窓の全体。上に 4 つの親タブ、左にお気に入り、右に大きさの違う 3 つのペインが並んでいる](docs/readme/hero.png)

## ダウンロード

[**最新版のインストーラー (Releases)**](https://github.com/HTanoda/TNDFinder/releases/latest)

- Windows 10 (1809 以降) / 11 の x64 版で動きます。
- .NET のインストールは要りません (アプリに同梱しています)。管理者の権限も要りません。
- インストールにも、ふだんの利用にも、インターネットへの接続は要りません。
- インストーラーには電子署名がありません。実行すると、Windows の警告 (SmartScreen) が出ることがあります ([Code signing policy](#code-signing-policy))。

## 主な機能

### 前の日の続きから始められる

親タブをいくつも作り、画面をいくつにも分け、タブをたくさん開いていても、そのままアプリを閉じてかまいません。
次に立ち上げると、閉じたときの状態のまま開きます。保存の操作も、開き直す操作も要りません。

![「見積と発注」の親タブを開き、2 × 2 に分けた 4 つのペインに、それぞれ 3〜4 個のタブが開いている](docs/readme/resume.png)

### 検索の窓 (コマンドパレット)

`Ctrl+T` で開いて文字を打つと、全部の親タブ・全部のペインのタブから探して移れます。
先頭に `>` を打つとコマンドを、`/` を打つとお気に入りを探せます。

<img src="docs/readme/palette.png" width="638" alt="検索の窓。欄に「見積 控え」と打ち、3 件が残ったところ">

### パンくずで階層を行き来

アドレスの行は、窓の上部 (ツールバーの下) に 1 行出ます。今使っているペインのタブの、今いる場所までの道順が、パンくずで並びます。ペインやタブを替えると、すぐ付いて行きます。右端の欄で、一覧を絞り込めます。絞り込んでいるタブには、題の左に漏斗の印が出ます。
アドレス欄が、窓の上部に移りました。ペインごとにも出すには、設定 →「機能」→「ペインごとのアドレス欄も出す」。

名前の右の「›」を押すと、そのフォルダーの中にあるフォルダーが、メニューで出ます。隣のフォルダーへ、そのまま移れます。

<img src="docs/readme/breadcrumb-siblings.png" width="496" alt="パンくずの「業務」の右の「›」から出たメニュー。今いる「2026年度」に印が付いている">

### スポットライト

画面を分けたまま、今使っているペインだけを大きく出せます。ほかのペインは、上の帯から選べます。

![スポットライトを入れた窓。ペインの帯に 4 つの区画が並び、1 つ目のペインが全面に出ている](docs/readme/spotlight.png)

### そのほか

- 画面の分割 (2・3・4・6 分割) と、ペインごとのタブ
- タブのピン留めとロック
- フォルダーのツリーとお気に入り
- ネットワーク ドライブの状態 (接続・再接続中・切断中) の表示
- 一覧の絞り込みとグループ化、日付付きの新しいフォルダー、元に戻す
- エクスプローラーや Tablacus Explorer からの取り込み、設定の持ち運び
- ライトとダーク、背景の色

絵入りの詳しい紹介は [README.html](README.html) に在ります (ダウンロードして、ブラウザーで開いてください)。
操作の解説は、アプリの中の「使い方」(`F1`) で読めます。

## アンインストール

「設定 → アプリ」から行います。設定・作業場・ログのフォルダー (`%LOCALAPPDATA%\TND Finder`) は、消えずに残ります。

## ビルド

.NET 10 SDK (版は [global.json](global.json)) と、インストーラーを作るときは Inno Setup 7 が要ります。

```powershell
dotnet build TndFinder.sln -c Release
dotnet test TndFinder.sln
powershell -File installer\build.ps1
```

設定ファイルの項目は [docs/settings.md](docs/settings.md) に在ります。ほかのアプリがタブの一覧を読む口は [docs/tab-list-pipe.md](docs/tab-list-pipe.md) に在ります。

## Code signing policy

Releases up to now are not signed. TND Finder is preparing an application to SignPath Foundation; the following applies to signed releases once the project is accepted.
(今までの版には電子署名がありません。SignPath Foundation への申請を準備しています。下の内容は、承認されたあとの、署名付きの版についての決まりです。)

Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by [SignPath Foundation](https://signpath.org).

- Committers and reviewers: [HIROKI TANODA (@HTanoda)](https://github.com/HTanoda)
- Approvers: [HIROKI TANODA (@HTanoda)](https://github.com/HTanoda)
- Signed installers are built from this repository by [GitHub Actions](.github/workflows/build.yml). Every release is approved manually before signing.

## Privacy policy

This program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it.

- TND Finder has no telemetry, no update check and no account. It stores its settings, workspace and logs only in `%LOCALAPPDATA%\TND Finder`.
- It accesses the network folders you open, and regularly checks whether those folders and the network drives mapped in Windows can be reached. Nothing is sent to the author.
- The bundled .NET runtime and Windows itself may report a crash to Microsoft through Windows Error Reporting, according to your Windows settings ([Microsoft privacy statement](https://privacy.microsoft.com/privacystatement)).

(TND Finder は、利用状況の送信も、更新の確認もしません。通信するのは、開いたネットワークのフォルダーと、Windows に割り当て済みのネットワーク ドライブに対してだけで、届くかどうかも定期的に確かめます。アプリが異常終了したときは、Windows の設定に応じて、Windows エラー報告が Microsoft へ送られることがあります。)

## ライセンス

[MIT License](LICENSE)

Copyright (c) 2026 HIROKI TANODA (TND)

同梱しているライブラリのライセンスは [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) に在ります。
