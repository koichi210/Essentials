# ShellMenu

エクスプローラの右クリックメニュー(旧メニュー。Windows 11 では「その他のオプションを確認」の中)に、自分の exe を呼ぶ項目を足すための**共通の DLL**。メニューの中身は設定ファイル `ShellMenu.json` に書くので、DLL は変えずにツールごとにメニューを持てる。

## なぜ作ったか

レジストリに verb を書く昔ながらの方式は、**複数選択が16個以上になるとメニューごと消える**(エクスプローラの仕様)。WinRAR・WinMerge などが消えないのは COM のシェル拡張で出しているため。ShellMenu も同じ方式にして、この上限を無くした。

## 使い方(ツールに組み込む)

呼びたい exe と**同じフォルダ**に `ShellMenu.dll` と `ShellMenu.json` を置く。

```
AAA\  AAA.exe  ShellMenu.dll  ShellMenu.json
BBB\  BBB.exe  ShellMenu.dll  ShellMenu.json   ← ツールごとに独立。片方を消しても、もう片方に影響しない
```

ツールの csproj には、ビルドのたびに最新の DLL と json を出力フォルダへコピーする行を足す(手本は `ZipTool\ZipTool\ZipTool.csproj`)。

```xml
<None Include="..\..\ShellMenu\ShellMenu.dll" Link="ShellMenu.dll" CopyToOutputDirectory="PreserveNewest" />
<None Include="ShellMenu.json" CopyToOutputDirectory="PreserveNewest" />
```

## ShellMenu.json

```json
{
  "clsid": "{91BE0F3D-E6A7-4D43-AEEC-71544910AA88}",
  "exe": "ZipTool.exe",
  "items": [
    { "text": "ZipToolを使って圧縮", "target": "folder", "args": "compress" },
    { "text": "ここに解凍", "target": [".zip", ".rar"], "args": "extracthere" }
  ]
}
```

| 項目 | 意味 |
|---|---|
| `clsid` | **ツールごとに別の GUID**(同じだと別ツールの登録を上書きする)。新しいツールでは新しく作る |
| `exe` | 呼ぶ exe。json からの相対パス(絶対パスも可) |
| `items[].text` | メニューに出す文言 |
| `items[].target` | 出す条件。`"folder"`(フォルダ)・`"file"`(ファイル)・`"any"`(何でも)・拡張子(`".zip"`)。配列で複数指定できる。**選んだものが全部**条件に合うときだけ出す(混ざっていたら出さない) |
| `items[].args` | exe に渡す引数(選んだパスの前に付く)。呼び出しは `"exe" 引数 "パス" "パス"…` |
| `items[].exe` | 項目ごとに別の exe を呼ぶとき(省略すると上の `exe`) |
| `items[].separatorBefore` / `separatorAfter` | `true` なら、その項目の上 / 下に区切り線を入れる(省略は入れない) |
| `items[].each` | `true` なら、選んだ1つずつ別々に exe を起動する(省略は、全部まとめて1回) |

- メニューは json の並び順に出る。アイコンは exe のアイコン。
- コマンドラインが長くなりすぎるときは、分けて起動する(呼ばれた側で1つにまとめる)。

## 登録・解除

HKEY_CURRENT_USER だけに書くので管理者権限は不要。DLL が自分で登録する(json の `clsid`・`target` を見て、必要な場所にハンドラを付ける)。

- アプリから: DLL を読み込んで `DllRegisterServer` / `DllUnregisterServer` を呼ぶ(手本は `ZipTool\ZipTool\ContextMenuRegistrar.cs`)
- 手動で: `regsvr32 /n /i:user ShellMenu.dll` ではなく、上のアプリ側の方法を使う(regsvr32 は HKCU でなく HKCR に書こうとするため、DLL は HKCU に書く作りにしてある)
- `ShellMenuIsRegistered` も出していて、この DLL・この json で登録済みなら `S_OK`、そうでなければ `S_FALSE`

## ビルド

`Tools\build.bat`(VS2019 の C++ コンパイラ x64)→ `ShellMenu\ShellMenu.dll`。ビルド済みの DLL もコミットしておく(各ツールがここからコピーする)。VC ランタイムは `/MT` で埋め込む。

## 気をつけること

- エクスプローラが DLL を掴んでいる間は、上書きできないことがある。そのときは**エクスプローラを再起動**する
- ソース: `src\ShellMenu.cpp`(JSON の読み込み・メニュー・登録まで1ファイル)
