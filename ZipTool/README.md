# ZipTool

フォルダを zip に圧縮、zip を解凍する。エクスプローラの右クリックから呼べる（Windows 11 では「その他のオプションを確認」の中）。

## 使い方

- `ZipTool.exe` をそのまま起動すると設定画面だけが開く。**「エクスプローラの右クリックメニューに追加する」** のチェックで登録・解除する（HKEY_CURRENT_USER だけに書くので管理者権限は不要）
- 登録後は、フォルダを右クリック →「zipに圧縮…」、zip を右クリック →「zipを解凍…」で同じ画面が開く。複数選んでも画面は1つにまとまる
- 画面へのドラッグ＆ドロップや「追加」ボタンでも対象を足せる

### 圧縮

| 設定 | 内容 |
|---|---|
| 圧縮率 | 速い / 標準 / 最大（.NET の `Fastest` / `Optimal` / `SmallestSize`）。標準→最大の差は数%〜10%ほどで、そのぶん時間がかかる |
| 複数のとき | 1つずつ別の zip にする / まとめて1つの zip にする（zip 名は変えられる。既定は元のフォルダの名前） |
| 作る場所 | 元と同じ場所（既定）/ 指定したフォルダ |

同じ名前の zip があるときは上書きせず「 (2)」を付ける。

### 解凍

- 解凍先は zip と同じ場所（既定）/ 指定したフォルダ
- 「zip名のフォルダを作って展開する」がオンなら、`AAA.zip` → `AAA\`。zip の中身が最初から1つのフォルダだけのときは、二重（`AAA\AAA\`）にならないようそのまま展開する
- 同じ名前のフォルダがあるときは「 (2)」を付けて、上書きしない
- Shift_JIS で日本語名が入った古い zip も文字化けせず解凍できる。展開先の外を指すエントリ（`..\`）は書き出さない

前回の設定は `%LOCALAPPDATA%\ZipTool\settings.json` に覚える。

## ビルド・テスト

.NET 10（`CompressionLevel.SmallestSize` が .NET Framework に無いため）。

```
dotnet build ZipTool\ZipTool.csproj -c Release
dotnet test Tests\ZipTool.Tests\ZipTool.Tests.csproj
```
