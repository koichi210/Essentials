# StepCounter

ソースコードのステップ数（行数）を数える。全行・コード・コメント・空行を分けて出し、「ステップ数」に何を含めるかをチェックで選べる。

## 使い方

- `StepCounter.exe` を起動し、「対象」にフォルダ・ファイルをドラッグ＆ドロップ（「フォルダを追加…」「ファイルを追加…」でも可）→「カウントする」。`StepCounter.exe "パス"` で起動すると最初から対象に入る
- **ステップ数に含める行**: コード行／コメント行／空行 のチェック。3つとも入れると「すべての行数」。コメントや空行を外すと、その行を除いた数になる。チェックを変えると再カウントなしで表が更新される（表の内訳の 全行・コード・コメント・空行 は、常に別々に出る）
- **数える言語**: チェックで選ぶ。「主要だけ」で C/C++・C#・Python・JavaScript・TypeScript に絞れる
- **探し方**: サブフォルダを含める／`*.min.js` 等を除く／除くフォルダ名（既定: `.git` `node_modules` `bin` `obj` など）。自分で選んだフォルダ自体には除外は掛からない。ジャンクション・シンボリックリンクはたどらない
- 結果は「言語別」「ファイル別」の表（列見出しで並べ替え可）。「CSVに保存…」（Excel 向けに BOM 付き UTF-8）、「合計をコピー」（言語別の表をタブ区切りで）
- 設定は `%LOCALAPPDATA%\StepCounter\settings.json` に覚える。ダークモードはタイトルバー左上のメニューから

## 対象の言語

| 言語 | 拡張子 |
|---|---|
| C/C++ | c h cc cpp cxx hh hpp hxx inl |
| C# | cs |
| Python | py pyw |
| JavaScript | js jsx mjs cjs |
| TypeScript | ts tsx mts cts |
| Java / Kotlin / Go / Rust / Swift / Dart / Scala | java / kt kts / go / rs / swift / dart / sc scala |
| PHP / Ruby / Lua / VB / SQL | php / rb / lua / vb vbs bas / sql |
| シェル / PowerShell / バッチ | sh bash zsh / ps1 psm1 psd1 / bat cmd |
| HTML/XML / CSS / SCSS・Less | html htm xml xaml xsl svg csproj props targets / css / scss less |

言語の足し方は `LanguageDefs.cs` に1行（拡張子と、行コメント・ブロックコメント・文字列の目印）を足すだけ。

## 数え方

文字を頭から1回なぞって、各行を次のどれか1つに分ける（足すと全行になる）。

- **空行**: 空白だけの行（複数行コメント・複数行文字列の中でも、空白だけなら空行）
- **コード行**: コードが1文字でもある行。`int a; // 説明` のような行末コメント付き、`/* x */ int a;` のようなコメントの前後にコードがある行もコード行
- **コメント行**: コメントだけの行（`/* */` の中の行を含む。Python の行頭から始まる `"""..."""`（docstring）もコメント）

文字列の中の `//` や `/*` はコメントにしない。C#の `@"..."`、C++ の `R"(...)"`、JS の `` `...` ``、Python・Java・Kotlin の三連引用符、Rust・Swift などの入れ子コメントに対応。

**割り切り**: 正規表現リテラル（`/"/`）や C# の `$"{x["a"]}"` のような入れ子の引用符は見分けない（ずれても、改行で立て直るので1行ぶんの誤差で済む）。文字コードは BOM → UTF-8 → Shift_JIS の順に判定し、NUL を含むファイルはバイナリとして除外する（20MB 超も除外）。

## ビルド・テスト

.NET 10 SDK。`dotnet build StepCounter.sln -c Release`、テストは `dotnet test StepCounter.sln -c Release`。
