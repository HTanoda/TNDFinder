# netsim: SMB の切断の再現ツール

TND Finder の「ネットワークドライブが切断されたときの振る舞い」(帯の表示、パンくずを保つ、ステータスバーの印、
接続が戻ったときの自動の再読み込み、終了と再起動でタブが戻ること) を、手元の PC だけで確かめるためのスクリプト。
ローカルの SMB 共有 `\\localhost\tndtest` を作って `T:` に割り当て、共有を消す / 作り直すことで切断と再接続を起こす。

開発用の道具で、配布物 (インストーラー) には入れない。

## 必要なもの

- **管理者の Windows PowerShell** (3 つのスクリプトとも `#Requires -RunAsAdministrator`)。
  通常の権限で実行すると、PowerShell が次の英語のエラーを出して何もせずに終わる:
  `The script '...' cannot be run because it contains a "#requires" statement for running as Administrator.`
  (「管理者として実行していないので実行できない」の意味。スタート メニューで Windows PowerShell を右クリック →
  「管理者として実行」で開き直す。)
- `D:` ドライブ (共有するフォルダーは既定で `D:\tndtest-share`)。`T:` が空いていること。
- 実行ポリシーで止められるときは `powershell -ExecutionPolicy Bypass -File <スクリプト>` で実行する。

## スクリプト

| スクリプト | すること |
|---|---|
| `New-TestShare.ps1` | `D:\tndtest-share` (と `sub\sample.txt`) を作り、`New-SmbShare -Name tndtest -Path D:\tndtest-share -FullAccess $env:USERNAME`、`net use T: \\localhost\tndtest` |
| `Disconnect-TestShare.ps1` | `Remove-SmbShare -Name tndtest -Force`。`T:` の割り当ては残るので、以後 `T:\` へのアクセスは Win32 **67** (ERROR_BAD_NET_NAME) か **53** (ERROR_BAD_NETPATH) になる |
| `Reconnect-TestShare.ps1` | `New-SmbShare` をやり直す (同じフォルダー・同じ権限) |

どれも、したことを 1 行ずつ表示し、失敗したら日本語の理由を赤で表示して終了コード 1 で終わる。

**注意: 実機の切断 (53/64/121) とは出るコードが違うので、分類表は Task 1 の結果で補正する。**
このツールで起きるのは「共有が無くなった」(主に 67、場合により 53) で、職場のネットワークで起きる
「経路が切れた・時間切れ」(53 ERROR_BAD_NETPATH / 64 ERROR_NETNAME_DELETED / 121 ERROR_SEM_TIMEOUT) とは
コードも待ち時間も違う。`Win32ErrorClassifier` の切断のコードの表は、このツールの結果ではなく
Task 1 のスパイク (実機での計測) の結果で決めること。

また、存在しないドライブ文字は「応答がある」(パスが無い = 応答) ので接続中と判定される (Task 20 で確認)。
本物の切断は SMB の層 (67/53) から起こす必要があり、そのためにこのツールで共有ごと消す。

## 手順 (Task 22 Step 3)

1. 管理者の PowerShell で `tools\netsim\New-TestShare.ps1` を実行する。
   TND Finder (通常の権限) から `T:` が見えないときは、通常の PowerShell でも
   `net use T: \\localhost\tndtest /persistent:no` を実行する
   (管理者の PowerShell で割り当てたドライブは、UAC のため通常の権限のプロセスから見えないことがある)。
2. TND Finder を起動し、`T:\sub` をタブで開く (アドレスバーに入力、または `TndFinder.exe T:\sub`)。
   一覧に `sample.txt` が出ること、ステータスバーの `T:` の印が緑であることを確かめる。
3. 管理者の PowerShell で `Disconnect-TestShare.ps1` を実行する。
   - 10 秒以内に一覧の上に帯「T: が切断されています。接続が戻ると自動で再読み込みします」が出る
   - パンくずは `T:\sub` のまま (親や PC へ移らない)
   - ステータスバーの `T:` の印が灰色になる
   - 帯が出るまでの秒数と、ログ (`%LOCALAPPDATA%\TND Finder\logs\app-YYYYMMDD.log`) に出た Win32 のコードを記録する
4. `Reconnect-TestShare.ps1` を実行する。
   - 60 秒以内 (ネットワークの変化の通知が来れば即) に帯が消えて一覧が戻る。かかった秒数を記録する
5. TND Finder を終了して起動し直す。`T:\sub` のタブが同じグループ・同じペイン・同じ位置にあること。
6. 片付け: `net use T: /delete`、管理者の PowerShell で `Remove-SmbShare -Name tndtest -Force`、
   `D:\tndtest-share` を削除する。

## 記録欄

実施日: 2026-11-09 (Task 22)。実施者: 実装担当 (Claude)。

この実施では管理者の PowerShell を対話なしで起動できなかった (UAC の確認が要る) ため、スクリプトを本物の共有に対しては
実行していない。下の表の「実機」の列は **要手動確認**。同じ流れを、偽の `T:\` (プローブと列挙が Win32 67 を返す) と
本物の `MainWindow` / `MainViewModel` / 自動保存のタイマーで画面外に通した結果を「画面外の確認」の列に書く
(結果を作ったものではなく、確認用ハーネスでの実測)。

| 確認すること | 期待 | 実機 (このツール) | 画面外の確認 (偽の T:\、67) |
|---|---|---|---|
| 切断の前の一覧 | `T:\sub` の中身が出る | 要手動確認 | 2 件、状態 Live |
| 帯が出るまで | 10 秒以内に「T: が切断されています…」 | 要手動確認 (秒数: ) | 32 ms (再読み込みで 67 を見た直後) |
| 出た Win32 のコード | 67 または 53 | 要手動確認 (コード: ) | 67 (偽の列挙が返したもの) |
| パンくず | `T:\sub` のまま | 要手動確認 | `T:\sub` のまま |
| ステータスバーの `T:` | 灰色 (切断中) | 要手動確認 | Disconnected (色の指定なし = 灰色) |
| 切断中の一覧 | 前の一覧を出したまま | 要手動確認 | 2 件のまま |
| 再接続後に一覧が戻るまで | 60 秒以内 (変化の通知があれば即) | 要手動確認 (秒数: ) | 930 ms (変化の通知 → 1 秒のタイマーの次の監視) |
| 再接続後の `T:` の印 | 緑 (接続) | 要手動確認 | Connected |
| 終了 → 再起動で `T:\sub` のタブ | 同じグループ・ペイン・位置 | 要手動確認 | グループ 1・ペイン 1・2 番目 (アクティブ) のまま |
