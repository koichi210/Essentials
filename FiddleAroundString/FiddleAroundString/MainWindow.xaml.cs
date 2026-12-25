using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using StandardTemplate;
using StandardTemplate.Wpf;

namespace FiddleAroundString
{
    /// <summary>
    /// 文字列いじりの4ツール(旧ToyingFile・ToyingData・TrimFileData・TrimHtmlData)をタブで切り替える画面。
    /// 各タブの中身(ToyingFileView等)は旧アプリのMainWindowをUserControlにしたもので、
    /// ここではデータ保存先の決定・設定の保存/読み込み・「データ保存先を変更」メニュー・タイトルの表示・閉じたことの通知を受け持つ。
    ///
    /// データ保存先は %LOCALAPPDATA%\FiddleAroundString\ (exeの横のDataFolder.txtで変更可)。
    /// 設定は4タブ分をまとめて1つのファイルにする(既定は &lt;データ保存先&gt;\FiddleAroundString.json)。
    /// 案内板(DataFolder.txt)はexe1つにつき1つなので、保存先もアプリで1つ。
    /// </summary>
    public partial class MainWindow : Window
    {
        private const String _appName = "FiddleAroundString";

        // 既定の設定ファイル名
        public const String SettingFileName = "FiddleAroundString.json";

        private static readonly String[] _profileExtensions = { "*.json" };

        // 「データ保存先を変更」で切り替わるので readonly にしない
        private String _userDataFolder;
        private readonly StcUtils _util = new StcUtils();
        private readonly StcFileInputOutput _fio = new StcFileInputOutput();
        internal WpfSaveRestore SaveRestore { get; } = new WpfSaveRestore();

        public MainWindow() : this(UserDataLocation.GetUserDataFolder(_appName), true)
        {
        }

        // テスト用に、データ保存先を差し替えられるようにしてある(ユーザーの実データフォルダに触れないため)。
        // importLegacySettings=trueなら、旧TrimFileData・旧TrimHtmlDataの既定の保存先にある設定も初回だけ取り込む
        // (テストでは本物の%LOCALAPPDATA%を見ないようfalseにする)
        internal MainWindow(String dataFolder, Boolean importLegacySettings = false)
        {
            _userDataFolder = dataFolder;
            LegacySettingImporter.ImportIfNoSettings(_userDataFolder,
                importLegacySettings ? LegacySettingImporter.GetLegacyDefaultFolder : (Func<String, String>)null);

            InitializeComponent();
            // リファレンスファイルパスに相対パスを書いた場合や、HTML抽出のデバッグ出力の書き出し先をexeの場所にする
            // (旧TrimFileData・旧TrimHtmlDataのコンストラクタでやっていたもの)
            _util.SetCurrentDirectory();

            trimHtmlDataView.ShowStatus = ShowFetchStatus;

            toyingFileView.RegisterSettingItems(SaveRestore);
            toyingDataView.RegisterSettingItems(SaveRestore);
            trimFileDataView.RegisterSettingItems(SaveRestore);
            trimHtmlDataView.RegisterSettingItems(SaveRestore);
            ApplyDataFolder();

            // 保存先を変更したら、再起動しなくても新しい保存先のプロファイルを読み込み直す。
            // サブフォルダの中のプロファイルも、フォルダ構成を保ったまま引っ越す
            WpfDataFolderMenu.Attach(this, () => DataFolderMenu.ChangeDataFolder(_appName, _userDataFolder,
                (oldFolder, newFolder) => DataFolderMenu.MoveProfiles(oldFolder, newFolder, _appName),
                newFolder =>
                {
                    _userDataFolder = newFolder;
                    ApplyDataFolder();
                }));
            StandardTemplate.Wpf.WpfDarkTheme.AttachSystemMenu(this);
        }

        // 現在のデータ保存先から、既定の設定ファイルとプロファイル一覧を読み込む。起動時と保存先変更時に呼ぶ
        private void ApplyDataFolder()
        {
            try
            {
                Directory.CreateDirectory(_userDataFolder);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // 作れなくても起動はできるようにする(プロファイル一覧が空になるだけ。保存時にダイアログで場所を選べる)
            }
            trimHtmlDataView.SetDataFolder(_userDataFolder);

            // 既定の設定ファイルを読む。無ければ各項目の既定値
            SaveRestore.LoadOrDefault(Path.Combine(_userDataFolder, SettingFileName));
            // 既定の設定ファイルを選んだ状態にする(SelectionChangedでもう一度読み込まれる)
            RefreshProfileList(SettingFileName);
        }

        // プロファイル一覧を作り直して selectedName を選ぶ(無ければ先頭)。
        // 統合前のタブ別フォルダ(TrimFileData・TrimHtmlData)に残っているファイルは、一覧に出さない
        private void RefreshProfileList(String selectedName)
        {
            var names = (WpfProfile.ListProfiles(_profileExtensions, _userDataFolder) ?? new System.Collections.Generic.List<String>())
                .Where(name => !LegacySettingImporter.IsTabFolderProfile(name))
                .ToList();

            comboBox_LoadSetting.Items.Clear();
            foreach (String name in names)
            {
                comboBox_LoadSetting.Items.Add(name);
            }
            int index = names.IndexOf(selectedName);
            comboBox_LoadSetting.SelectedIndex = (index >= 0) ? index : (names.Count > 0 ? 0 : -1);
        }

        private void comboBox_LoadSetting_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            // SelectionChangedの時点ではTextがまだ古いので、SelectedItemから読む
            if (comboBox_LoadSetting.SelectedItem == null)
            {
                return;
            }
            SaveRestore.Load(Path.Combine(_userDataFolder, comboBox_LoadSetting.SelectedItem.ToString()));
        }

        private void button_SaveSetting_Click(object sender, RoutedEventArgs e)
        {
            String saved = WpfProfile.SaveProfileWithDialog(_fio, comboBox_LoadSetting, _profileExtensions, SaveRestore.Save,
                _userDataFolder, SettingFileName);
            if (saved != "")
            {
                // 共通処理が作り直した一覧から、タブ別フォルダのファイルを除き直す
                RefreshProfileList(comboBox_LoadSetting.SelectedItem as String);
            }
        }

        // HTML抽出タブの取得中の進み具合をタイトルに出す(nullなら元のタイトルに戻す)。
        // 旧TrimHtmlDataが「TrimHtmlData - 取得中 (1/3)」とタイトルに出していたのに合わせたもの
        internal void ShowFetchStatus(String status)
        {
            Title = (status == null) ? _appName : _appName + " - " + status;
        }

        protected override void OnClosed(EventArgs e)
        {
            // HTML抽出タブが取得中なら、閉じた後に結果が届いても画面やクリップボードに触らないようにする
            trimHtmlDataView.NotifyHostClosed();
            base.OnClosed(e);
        }
    }
}
