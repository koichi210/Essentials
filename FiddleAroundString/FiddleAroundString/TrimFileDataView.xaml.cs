using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using StandardTemplate;
using StandardTemplate.Wpf;

namespace FiddleAroundString
{
    /// <summary>
    /// 「ファイル抽出」タブ: リファレンスファイル(テキスト)から、検索ワードを含む行だけを抜き出す。
    /// 旧TrimFileData(CS_Wpf\TrimFileData)のMainWindowを、タブに載せるためUserControlにしたもの(処理は変えていない)。
    ///
    /// 設定の保存/読み込みはMainWindowが全タブ分まとめて行う(RegisterSettingItemsで項目を登録する)。
    /// </summary>
    public partial class TrimFileDataView : UserControl
    {
        private readonly StcUtils _util = new StcUtils();
        private readonly StcFileInputOutput _fio = new StcFileInputOutput();

        // 検索結果をクリップボードへ送る処理。テストで本物のクリップボードを書き換えないよう差し替えられるようにしてある
        internal Func<String, Boolean> CopyToClipboard { get; set; }

        public TrimFileDataView()
        {
            CopyToClipboard = _util.SetClipboardText;

            InitializeComponent();
        }

        // このタブの設定項目を登録する。セクション名はタブごとに分ける(チェックボックス名がHTML抽出タブと重なるため)
        internal void RegisterSettingItems(WpfSaveRestore saveRestore)
        {
            const String section = LegacySettingImporter.TrimFileDataSection;
            // typo修正前の旧キー(Serch)で保存された設定ファイルも、legacyAttrValueで読み替えて読み込む
            saveRestore.RegisterCtrl(section, "textBox_ReferencePath", textBox_ReferencePath);
            saveRestore.RegisterCtrl(section, "textBox_SearchCommonWord", textBox_SearchCommonWord, legacyAttrValue: "textBox_SerchCommonWord");
            saveRestore.RegisterCtrl(section, "checkBox_FirstWordOnly", checkBox_FirstWordOnly);
            saveRestore.RegisterCtrl(section, "checkBox_OrdinalCase", checkBox_OrdinalCase);
            saveRestore.RegisterCtrl(section, "checkBox_IgnoreWidth", checkBox_IgnoreWidth);
            saveRestore.RegisterCtrl(section, "textBox_SearchWordList", textBox_SearchWordList, legacyAttrValue: "textBox_SerchWordList");
            saveRestore.RegisterCtrl(section, "textBox_SearchResultList", textBox_SearchResultList, legacyAttrValue: "textBox_SerchResultList");
        }

        private void button_Execute_Click(object sender, RoutedEventArgs e)
        {
            ExecuteSearch();
        }

        // 実行ボタンの処理本体。成功したらtrue(リファレンスファイルが開けなければメッセージを出してfalse)
        internal Boolean ExecuteSearch()
        {
            // 出力先をクリア
            textBox_SearchResultList.Text = "";

            String referData = _fio.LoadFile(textBox_ReferencePath.Text);
            if (referData == String.Empty)
            {
                // 無い場合と、あるけれど空の場合で言い分ける
                String reason = File.Exists(textBox_ReferencePath.Text) ? "リファレンスファイルが空です。" : "リファレンスファイルが開けません。";
                MessageBox.Show(reason + Environment.NewLine + textBox_ReferencePath.Text);
                return false;
            }

            // 検索ワードをリストアップ
            // (LFだけの文字列を貼り付けた場合やLF改行のファイルでも行に分かれるよう、改行コードを問わず分ける)
            String[] searchWordLines = TrimFileDataLogic.SplitLines(textBox_SearchWordList.Text);

            // リファレンスをリスト化
            String[] referLines = TrimFileDataLogic.SplitLines(referData);

            // 検索結果をコントロールにセット
            textBox_SearchResultList.Text = TrimFileDataLogic.GetSearchData(searchWordLines, referLines,
                checkBox_OrdinalCase.IsChecked == true, checkBox_FirstWordOnly.IsChecked == true, textBox_SearchCommonWord.Text,
                checkBox_IgnoreWidth.IsChecked == true);
            CopyToClipboard(textBox_SearchResultList.Text);
            return true;
        }

        private void textBox_ReferencePath_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                _util.ExecutePath(textBox_ReferencePath.Text);
            }
        }
    }
}
