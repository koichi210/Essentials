# Essentials

ふだんよく使っている Windows 用のツールを集めたリポジトリです（C# の WPF と、C++ の MFC）。

| ツール | 説明 | 動作環境 |
|---|---|---|
| [ClaudeOffice](ClaudeOffice) | Claude Code の会話の様子を 3D の箱庭オフィスで見渡すローカル用ダッシュボード | Node.js 22.5 以上 |
| [BlurPaint](BlurPaint) | スクリーンショットに矢印・枠・文字・番号・ぼかし／モザイクの注釈を入れる、ブラウザだけで動くペイントエディタ | Edge / Chrome（インストール不要） |
| [Cheetos](Cheetos) | 画面（全画面・いまのモニター・いまのウィンドウ）を、決めた間隔で連続キャプチャして保存する | .NET Framework |
| [DigitalClock](DigitalClock) | 時刻だけを大きく表示するデジタル時計 | .NET Framework |
| [DuplicateFinder](DuplicateFinder) | 複数のフォルダから中身が同じファイルを探し出して、選んで削除する | .NET Framework 4.8 |
| [EventRecorder](EventRecorder) | キーボードとマウスの操作を記録して再生する（プレイリスト・ループ再生） | .NET Framework 4.8 / x64 |
| [FFEdit](FFEdit) | フォルダ内のファイル・フォルダの名前を、通し番号などでまとめて変換する | .NET Framework |
| [FiddleAroundString](FiddleAroundString) | 文字の削除・全角→半角・重複行の削除、ファイルや Web ページから検索ワードを含む行の抜き出しを、4つのタブで切り替えて行う | .NET Framework |
| [FileArranger](FileArranger) | フォルダの移動や名前変更、ファイルの移動・振り分けをまとめて行う | .NET Framework |
| [HeifToPng](HeifToPng) | iPhone などの HEIF 画像（.heic / .heif / .hif）を、フォルダごとまとめて PNG に変換する | .NET Framework 4.8 / x64 |
| [MoviePlayer](MoviePlayer) | 動画プレイヤー。10秒・30秒・5分の送り戻し、0.1倍きざみの速度（音の高さは変わらない）、200%までの音量、コマ送り・逆コマ送り（キー1つで1フレーム）、逆再生、ループ再生ができる。映っているフレームを元の画角（表示の大きさではなく動画そのままの大きさ）の PNG で、再生を止めずに保存できる。秒数・保存先・ホットキーは設定画面で変えられる。ウィンドウの拡大縮小・全画面にも対応（mp4・mov・mpg・avi・mkv・wmv・webm ほか。音は順方向の再生のときに出る） | .NET Framework 4.8 / x64 |
| [ImageWebpConverter](ImageWebpConverter) | PNG・JPEG ⇄ WebP の相互変換（WebP は PNG に戻す）。フォルダごとまとめて変換でき、zip の中の画像も変換できる（画像だけ差し替えて元と同じ名前で作り、元の zip は「名前_org.zip」に改名して残す） | .NET Framework 4.8 / x64 |
| [EpubImageConverter](EpubImageConverter) | EPUB ⇄ 画像（PNG/JPEG）の相互変換。EPUB の各ページを、本ごとのフォルダに 1 ページ 1 枚の PNG で書き出す（画像のページはそのまま取り出し、文字のページは縦書きのまま組版して撮る）。逆に、画像のフォルダ・zip・cbz を 1 ファイルの EPUB（固定レイアウト）にまとめる（画像は作り直さずそのまま入れる）。エクスプローラの右クリックからも使える | .NET Framework 4.8 / x64、WebView2 ランタイム |
| [ZipTool](ZipTool) | フォルダの zip 圧縮、zip・rar の解凍、zip・rar の中身をエクスプローラのように見る（名前変更・削除は zip のみ）。圧縮率は3段階・複数フォルダはまとめて／個別を選べる | .NET 10（ランタイムが必要） |
| [StepCounter](StepCounter) | ソースコードのステップ数（行数）を数える。全行・コード・コメント・空行を分けて出し、ステップ数に含める行をチェックで選べる。C/C++・C#・Python・JS・TS ほか約25言語、言語別・ファイル別の表、CSV 保存 | .NET 10（ランタイムが必要） |
| [VsCodePets](VsCodePets) | VS Code のパネルでペットが飛び回る拡張機能（vscode-pets の改造版・画像はすべてオリジナル） | VS Code 1.73 以上 |
| [Launcher](Launcher) | よく使う exe や URL を登録して、ワンクリックで起動する（設定ファイルは MagicLauncher と共通） | .NET 10（ランタイムが必要） |
| [LightLauncher](LightLauncher) | タスクトレイに常駐し、右ボタンを押しながら時計回りに円（記録した好きな形にも変えられる）を描くとマウスの位置に出てくる軽量ランチャー。キーで exe・bat を起動するホットキーも登録できる（設定ファイルは MagicLauncher と共通） | .NET 10（ランタイムが必要） |
| [MagicLauncher](MagicLauncher) | よく開く Web ページ・フォルダ・ファイルを、ブラウザの中の光る魔法陣の上に並べてクリックで開くランチャー（登録データは JSON 1 つで複数 PC 共有可） | Node.js 18 以上 |
| [Mailer](Mailer) | 宛先・件名・本文を決めておいて、ブラウザのメール作成画面を開く | .NET Framework |
| [Othello](Othello) | オセロ（人対人・人対COM・COM対COM） | .NET Framework |
| [StockRadar](StockRadar) | 日本株の買い候補と売る値段の目安（買う値段の幅・利確・損切り・期限）を、予算と期間（短期／長期）からボタン1つで一覧にするローカル用ツール | Node.js 20 以上 |
| [SecretaryGadget](SecretaryGadget) | Outlook の新着メール・会議の開始前・Teams のメンションを、画面右下の秘書さんが吹き出しで知らせる常駐ガジェット | .NET 9 以降（ランタイムが必要） |
| [OthelloMfc](OthelloMfc) | オセロの C++ 版 | C++ / MFC |
| [LoginHistory](LoginHistory) | PC が動いていた時刻を、一定の間隔でログファイルに書き残す稼働ログ | C++ / MFC |

各ツールの `bin/Release`（C++ の2本と SecretaryGadget は `Release`）に、ビルド済みの exe を置いています。

## ビルド

共通クラスは [CS_Common](https://github.com/koichi210/CS_Common) を `_Common` サブモジュールとして使っています。

```
git clone --recurse-submodules https://github.com/koichi210/Essentials.git
```

C++ の2本（OthelloMfc / LoginHistory）は Visual Studio 2019（v142、MFC 入り）で、x64 でビルドします。

```
MSBuild.exe OthelloMfc\OthelloMfc.sln /t:Rebuild /p:Configuration=Release /p:Platform=x64
```

## ライセンス

MIT
