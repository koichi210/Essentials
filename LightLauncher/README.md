# LightLauncher

タスクトレイに常駐して、**右ボタンを押しながら時計回りに円を描く**とマウスの位置に出てくる、軽さ重視のランチャー（WinForms）。
登録データは **[MagicLauncher](../MagicLauncher)（魔法陣ランチャー）・[Launcher](../Launcher)（WPF 版）と共通の設定ファイル `launcher.json`** をそのまま読み書きする。どれで登録・並べ替えしても、ほかの2つにそのまま出る。

## 使い方

### 出す

| 方法 | 内容 |
| --- | --- |
| マウスジェスチャー | 右ボタンを押したまま **時計回りに円** を描いて離す → 円の真ん中に出る |
| ホットキー | `Ctrl+Alt+Space`（変えられる。ジェスチャーが届かない所用） |
| トレイのアイコン | 左クリックで出す・隠す。右クリックでメニュー |
| exe をもう一度起動 | 動いている方の窓が出る |

### 隠す（終了はしない）

- 窓の **何もない所を右クリック**（間違って出したとき用）
- `Esc`・窓の ×
- ほかの窓をクリックする（メニューで切れる）
- 項目を起動する（`Ctrl` を押しながらクリックすると隠れない。メニューで切れる）

終了はトレイか、窓の右上 `≡` のメニューの「終了」。

### 画面

魔法陣（`circles`）→ セクション（= タグ）→ 項目のチップ、の順に並ぶ。並べ方は MagicLauncher・WPF 版と同じ（最初の魔法陣 → `circles` の順、セクションは `tags` のキーの順、項目は先頭のタグのセクション、タグなしは最初の魔法陣の「タグなし」）。

| 操作 | 内容 |
| --- | --- |
| チップをクリック | 起動（マウスを載せるとリンク先とメモが出る） |
| セクションの見出しをクリック | 開く・閉じる（この PC だけで覚える） |
| 魔法陣・セクション・チップを右クリック | それぞれのメニュー（追加・名前変更・削除・編集・並べ替え・ファイルの場所を開く） |
| ドラッグ | 並べ替え（下の表） |
| `F5` | 設定ファイルを読み直す（出ている間は 10 秒ごとにも自動で読み直す） |

### 並べ替え（MagicLauncher のドラッグと同じ4つ）

| ドラッグ | 結果 |
| --- | --- |
| 魔法陣の見出し → ほかの魔法陣の見出し | 魔法陣どうしを入れ替える |
| セクションの見出し → ほかのセクションの見出し | セクションどうしを入れ替える（別の魔法陣どうしなら置き場所も入れ替わる） |
| セクションの見出し → ほかの魔法陣の見出し | そのセクションを、その魔法陣へ移す |
| チップ → 同じセクションのチップ | 項目どうしを入れ替える |

右クリックメニューの「上へ／下へ」「前へ／後ろへ」「魔法陣へ移動」でも同じことができる。
書き込みは MagicLauncher の `server.js` と同じ手順・同じ結果（テストで server.js が書いたファイルと1バイトずつ比べている）。数字だけのタグ名は、JavaScript の決まりで常に先頭に並ぶ（MagicLauncher と同じ）。

## マウスジェスチャーの決まり

画面全体のマウスを低レベルのフック（`WH_MOUSE_LL`）で見ている。ほかのアプリの右クリックを邪魔しないように、次のようにしている。

- 右ボタンを押した瞬間はいったん止め、**動かさずに離したら、ふつうの右クリックとしてそのまま送り直す**（右クリックメニューはいつもどおり出る。少しだけ遅れる）
- **動かさずに長押し（0.4 秒）**したら、押し下げを送り直して、あとはアプリに任せる
- 動かして離したとき、**時計回りの円でなければ右ドラッグとして送り直す**（押した所から離した所まで）。反時計回り・小さすぎる円・細長い形・行ったり来たりは円にしない
- 次の場所では見ない（右ボタンはそのままアプリへ）
  - LightLauncher 自身の窓の上
  - 全画面のアプリ（ゲーム・動画の全画面表示など）が前面にあるとき
  - 「この PC の設定」の `gestureExcludeProcesses` に書いたアプリの窓の上（右ボタンを押しっぱなしで使うゲーム等）
- 管理者として動いているアプリの上の入力は、Windows の決まりでフックに届かない（そこではホットキーかトレイで出す）
- ほかのアプリ（マクロツール等）が送った入力は見ない
- フックは専用のスレッドで動かす（画面が設定ファイルの読み書きで止まっても、PC 全体のマウスがカクつかないように）

トレイのメニューの「マウスジェスチャー」を外すと、フックごと外す。

## 軽さのための作り

- 画面は1枚のコントロールに自前で描く（ボタンを何十個も作らない）
- 隠れている間は読み直しの時計を止め、使っていないメモリを Windows に返す。フックの時計も右ボタンを押している間だけ動かす
- ICU（各国語の辞書）を読まない（`InvariantGlobalization`）・裏の GC スレッドを持たない（`ConcurrentGarbageCollection=false`）

参考（作者の PC での実測。常駐して隠れている状態）: ワーキングセット 約 7MB・専用メモリ 約 13MB、放置中の CPU 時間 0ms。

## 設定ファイル（MagicLauncher と共通）

- 場所は MagicLauncher と同じく **`%LOCALAPPDATA%\MagicLauncher\settings.json` の `configPath`** で決まる（`%VAR%` 可）
  - `configPath` が無いときは、このアプリの既定 `%LOCALAPPDATA%\LightLauncher\launcher.json` を使う（この間は共有されない。画面の上に「まだ共有していません」と出る）
  - `≡` →「設定ファイルの場所を変更...」で選んだファイルは `configPath` に書く → **MagicLauncher・WPF 版も同じファイルを使うようになる**
- 読み書きは WPF 版 Launcher の `ConfigService`・`JsJson` をそのまま使う（ソースを共有）。ルールは [Launcher の README](../Launcher/README.md#読み書きのルールmagiclauncher-の-serverjs-と同じ) のとおり（書き込みのたびにディスクから読み直して差分だけ当てる・`.bak` に1世代・JavaScript と同じ書き出し・読めないファイルには書かない・使わない値も残す）

## この PC だけの設定

`%LOCALAPPDATA%\LightLauncher\settings.json`（`≡` →「この PC の設定を開く」）。手で書き換えたら LightLauncher を再起動する。

| 値 | 既定 | 内容 |
| --- | --- | --- |
| `gesture` | `true` | マウスジェスチャーを使う |
| `hideOnDeactivate` | `true` | ほかの窓をクリックしたら隠す |
| `hideAfterLaunch` | `true` | 項目を起動したら隠す |
| `hotkey` | `"Ctrl+Alt+Space"` | 出し入れのホットキー。`Ctrl` `Alt` `Shift` `Win` と、キーの名前（`Space` `F12` `L` など）を `+` でつなぐ。空なら使わない |
| `gestureExcludeProcesses` | `[]` | ジェスチャーを見ないアプリの exe 名（例: `["game.exe"]`） |
| `width` / `height` | — | 窓の大きさ（96dpi のときのピクセル。窓の大きさを変えると書く） |
| `collapsed` | — | 閉じているセクション |

## 起動のしかた

```
LightLauncher.exe          常駐して窓を出す
LightLauncher.exe --tray   窓を出さずに常駐だけする（PC 起動時に自動で起こす用）
LightLauncher.exe --exit   動いている LightLauncher を終了させる
```

PC 起動時に動かすときは、Windows のスタートアップに直接登録せず、[SecretaryGadget](../SecretaryGadget)（秘書さん）の `StartupLaunch` に `--tray` を付けて書く（PC 起動 → 秘書さん → 各ツール、の1本にするため）。

```jsonc
"StartupLaunch": [
  { "Label": "LightLauncher", "Path": "<このフォルダ>\\LightLauncher\\bin\\Release\\net10.0-windows\\LightLauncher.exe", "Arguments": "--tray" }
]
```

## ビルド・テスト

.NET 10 SDK が必要（動かすだけならランタイム）。

```powershell
dotnet build LightLauncher/LightLauncher.csproj -c Release
dotnet test Tests/LightLauncher.Tests/LightLauncher.Tests.csproj
```

常駐中は exe・dll がロックされてビルドで上書きできないので、更新するときは `Publish-LightLauncher.ps1` を使う（`--exit` で終了 → Release ビルド → `--tray` で常駐し直す）。

テストは、円の判定（時計回り・反時計回り・小さすぎ・細長い・行ったり来たり・手ぶれ）、右ボタンの扱い（右クリック・長押し・右ドラッグの送り直し、見ない場所）、並べ方、ドラッグの組み合わせ、ホットキーの読み取り、この PC の設定。設定ファイルの読み書き・並べ替えのテストは WPF 版の `Launcher.Tests` にある（正解は MagicLauncher の server.js が実際に書いたもの）。

確認するときは、環境変数 `MAGIC_LAUNCHER_DATA` に偽フォルダ（`settings.json` の `configPath` でコピーした launcher.json を指す）、`LIGHTLAUNCHER_DATA` にこの PC の設定の偽フォルダを入れて起動すれば、本番の設定ファイルを汚さない。`LIGHTLAUNCHER_ACCEPT_INJECTED=1` にすると、ほかのアプリが送ったマウス入力もジェスチャーとして見る（合成した入力で動作確認するとき用）。
