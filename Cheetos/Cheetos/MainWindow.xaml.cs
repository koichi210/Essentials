using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using StandardTemplate;
using StandardTemplate.Wpf;

namespace Cheetos
{
    public partial class MainWindow : Window
    {
        private enum DataGridType
        {
            EditBox,
            CheckBox,
            DropDown,
        };

        private struct DataGridColumnInfo
        {
            public String HeaderName;
            public DataGridType Type;
        }

        private const String _gridHeaderSleepStr = "Sleep(msec)";
        private const String _gridHeaderMouseXStr = "MouseX";
        private const String _gridHeaderMouseYStr = "MouseY";
        private const String _gridHeaderMouseActionStr = "MouseAction";
        private const String _gridHeaderCaptureStr = "Capture";
        private const String _gridHeaderCommentStr = "Comment";

        private const String _mouseEventMoveStr = "Move";
        private const String _mouseEventLeftDownStr = "LeftDown";

        private const String _executeStr = "〇";
        private const String _notExecuteStr = "×";

        // 列の並びはCaptureGridRowのプロパティ順と同じ
        private readonly DataGridColumnInfo[] _dataGridColumns = new DataGridColumnInfo[]{
            new DataGridColumnInfo() { HeaderName = _gridHeaderSleepStr, Type = DataGridType.EditBox },
            new DataGridColumnInfo() { HeaderName = _gridHeaderMouseXStr, Type = DataGridType.EditBox },
            new DataGridColumnInfo() { HeaderName = _gridHeaderMouseYStr, Type = DataGridType.EditBox },
            new DataGridColumnInfo() { HeaderName = _gridHeaderMouseActionStr, Type = DataGridType.DropDown },
            new DataGridColumnInfo() { HeaderName = _gridHeaderCaptureStr, Type = DataGridType.CheckBox },
            new DataGridColumnInfo() { HeaderName = _gridHeaderCommentStr, Type = DataGridType.EditBox },
        };

        private readonly String[] _mouseEventItems = new String[] {
            _mouseEventMoveStr,
            _mouseEventLeftDownStr
        };

        private readonly String[] _captureEventItems = new String[] {
            _executeStr,
            _notExecuteStr
        };

        // データ保存先はWinForms版Cheetosと同じ(%LOCALAPPDATA%\Cheetos\、exe直下のDataFolder.txtで変更可)。
        // 保存キーも同じにしてあるので、WinForms版で保存したプロファイル(*.json)をそのまま読める
        private const String _appName = "Cheetos";
        private const String _settingFileName = "Cheetos.json";
        private static readonly String[] _profileExtensions = { "*.json" };

        private String _userDataFolder;
        private readonly StcUtils _util = new StcUtils();
        private readonly StcFileInputOutput _fio = new StcFileInputOutput();
        private readonly StcDebug _debug = new StcDebug();
        internal readonly WpfSaveRestore _sr = new WpfSaveRestore();
        private bool _isCaptureRunning = false;

        // cw_dataGridViewの中身(1要素=1行)
        internal readonly ObservableCollection<CaptureGridRow> _cwRows = new ObservableCollection<CaptureGridRow>();

        // 各タブのBackgroundWorker(WinForms版はDesignerで配置していたもの)
        private readonly BackgroundWorker _bkgWorkerTrim = new BackgroundWorker();
        private readonly BackgroundWorker _bkgWorkerMerge = new BackgroundWorker();
        private readonly BackgroundWorker _bkgWorkerOrient = new BackgroundWorker();
        private readonly BackgroundWorker _bkgWorkerRotation = new BackgroundWorker();

        public MainWindow() : this(UserDataLocation.GetUserDataFolder(_appName))
        {
        }

        // internal: テストでは実際のユーザーデータフォルダではなく一時フォルダを渡す
        internal MainWindow(String dataFolder)
        {
            InitializeComponent();
            _userDataFolder = dataFolder;
            _util.SetCurrentDirectory();

            // デバッグログに時間を表示
            _debug.UseTimeInLog = true;

            InitializeBackgroundWorkers();

            // DataGridの初期設定
            InitializeDataGridView();

            RegisterSaveRestoreItems();
            LoadUserDataFolderContents();

            // CurrentScreenキャプチャで「このウィンドウが今あるモニタ」を判定できるようにする
            SourceInitialized += (s, e) => _captureTargetWindow = WpfUtils.CreateScreenAnchor(this);

            WpfDataFolderMenu.Attach(this, () => DataFolderMenu.ChangeDataFolder(_appName, _userDataFolder,
                (oldFolder, newFolder) => DataFolderMenu.MoveProfiles(oldFolder, newFolder, _appName),
                ReloadUserDataFolder));
            StandardTemplate.Wpf.WpfDarkTheme.AttachSystemMenu(this);
        }

        // _userDataFolder配下の既定の設定ファイルとプロファイル一覧を読み込む。起動時と、データ保存先を変更した直後(再起動なし)の両方から呼ばれる
        private void LoadUserDataFolderContents()
        {
            _sr.LoadOrDefault(Path.Combine(_userDataFolder, _settingFileName));
            SyncPictTrimEndMode();
            UpdatePictMergeModeControls();
            WpfProfile.UpdateProfileList(Profile, _profileExtensions, "", _userDataFolder);
        }

        // データ保存先を変更した直後に、新しい保存先から読み直す(再起動した時と同じ状態にする)
        private void ReloadUserDataFolder(String newFolder)
        {
            _userDataFolder = newFolder;
            LoadUserDataFolderContents();
        }

        internal void RegisterSaveRestoreItems()
        {
            // キーはWinForms版(SaveRestore.RegisterItem)と同じにすること。
            // 第2引数(設定ファイルのキー名)のtypoはWinForms版で修正済みで、旧キーはLegacyAttrValueで読み替える
            _sr.RegisterCtrl("CaptureWindow", "cw_TextBox_SavePath", cw_TextBox_SavePath);
            _sr.RegisterCtrl("CaptureWindow", "cw_TextBox_SaveFilePrefix", cw_TextBox_SaveFilePrefix, legacyAttrValue: "cw_TextBox_SaveFilePrifix");
            _sr.RegisterCtrl("CaptureWindow", "cw_checkBox_AddTimeStamp", cw_checkBox_AddTimeStamp, legacyAttrValue: "cw_checkBox_AddTimeStump");
            _sr.RegisterCtrl("CaptureWindow", "cw_Radio_FullScreen", cw_Radio_FullScreen, "True");
            _sr.RegisterCtrl("CaptureWindow", "cw_Radio_CurrentScreen", cw_Radio_CurrentScreen);
            _sr.RegisterCtrl("CaptureWindow", "cw_Radio_CurrentWindow", cw_Radio_CurrentWindow);
            _sr.RegisterCtrl("CaptureWindow", "cw_TextBox_Sleep", cw_TextBox_Sleep, "2000");
            _sr.RegisterCtrl("CaptureWindow", "cw_TextBox_Loop", cw_TextBox_Loop, "2");
            _sr.RegisterCtrl("CaptureWindow", "cw_TextBox_Watchdog", cw_TextBox_Watchdog);
            _sr.RegisterGrid("DataGrid", "Cell", GetGridRows, SetGridRows);

            _sr.RegisterCtrl("PictTrim", "pt_SourceFolderPath", pt_SourceFolderPath);
            _sr.RegisterCtrl("PictTrim", "pt_BaseX", pt_BaseX);
            _sr.RegisterCtrl("PictTrim", "pt_BaseY", pt_BaseY);
            // 既定値が無いと、設定ファイルが無いとき(初回起動)に2つとも未選択になっていた(XAMLのIsChecked="True"が上書きされる)
            _sr.RegisterCtrl("PictTrim", "pt_Radio_SelectPointOfEnd", pt_Radio_SelectPointOfEnd, "True");
            _sr.RegisterCtrl("PictTrim", "pt_Radio_SelectSizeOfEnd", pt_Radio_SelectSizeOfEnd);
            _sr.RegisterCtrl("PictTrim", "pt_TargetX", pt_TargetX);
            _sr.RegisterCtrl("PictTrim", "pt_TargetY", pt_TargetY);

            _sr.RegisterCtrl("Rotation", "pr_SourceFolderPath", pr_SourceFolderPath);
            _sr.RegisterCtrl("Rotation", "pr_BaseX", pr_BaseX);
            _sr.RegisterCtrl("Rotation", "pr_BaseY", pr_BaseY);
            _sr.RegisterCtrl("Rotation", "pr_Angle", pr_Angle);

            _sr.RegisterCtrl("DistOrient", "do_SourceFolderPath", do_SourceFolderPath);
            _sr.RegisterCtrl("DistOrient", "do_DestPortFolderPath", do_DestPortFolderPath);
            _sr.RegisterCtrl("DistOrient", "do_DestLandFolderPath", do_DestLandFolderPath);
            _sr.RegisterCtrl("DistOrient", "do_TargetFileName", do_TargetFileName);
            _sr.RegisterCtrl("DistOrient", "do_WhiteLength", do_WhiteLength);
            _sr.RegisterCtrl("DistOrient", "do_WhiteCoef", do_WhiteCoef, "30");
            _sr.RegisterCtrl("DistOrient", "do_SampleFilePath", do_SampleFilePath);

            _sr.RegisterCtrl("PictMerge", "pm_SourceFolderPath", pm_SourceFolderPath);
            // 識別子と高さの欄は、設定ファイルが無いとき(初回起動)に例を入れておく
            _sr.RegisterCtrl("PictMerge", "pm_SourceFile1Prefix", pm_SourceFile1Prefix, "_1");
            _sr.RegisterCtrl("PictMerge", "pm_SourceFile2Prefix", pm_SourceFile2Prefix, "_2");
            _sr.RegisterCtrl("PictMerge", "pm_TrimmingHeight", pm_TrimmingHeight, "0,200");
            _sr.RegisterCtrl("PictMerge", "pm_Radio_TrimRange", pm_Radio_TrimRange, "True");
            _sr.RegisterCtrl("PictMerge", "pm_Radio_TrimStarts", pm_Radio_TrimStarts);
            _sr.RegisterCtrl("PictMerge", "pm_Radio_TrimPitch", pm_Radio_TrimPitch);
            _sr.RegisterCtrl("PictMerge", "pm_PitchStart", pm_PitchStart);
            _sr.RegisterCtrl("PictMerge", "pm_PitchInterval", pm_PitchInterval);
            _sr.RegisterCtrl("PictMerge", "pm_PitchHeight", pm_PitchHeight);
            _sr.RegisterCtrl("PictMerge", "pm_PitchCount", pm_PitchCount);

            _sr.RegisterCtrl("FileCollect", "fc_SourceFolderPath", fc_SourceFolderPath);
            _sr.RegisterCtrl("FileCollect", "fc_DestFolderPath", fc_DestFolderPath);
            _sr.RegisterCtrl("FileCollect", "fc_TargetFileName", fc_TargetFileName);
        }

        // WinForms版SaveRestore.LoadProcと同じく、読み込み前にdo_WhiteCoefを既定値(30)へ戻してから読む
        internal Boolean LoadProfile(String loadFileName)
        {
            if (loadFileName == String.Empty)
            {
                return false;
            }

            // Default値
            do_WhiteCoef.Text = @"30";

            Boolean isLoaded = _sr.Load(loadFileName);
            SyncPictTrimEndMode();
            UpdatePictMergeModeControls();
            return isLoaded;
        }

        // *******************************************************************************
        // DataGrid(cw_dataGridView)の保存/読込。キーはWinForms版と同じ"DataGrid|Cell"、中身は行×列の文字列

        private List<List<String>> GetGridRows()
        {
            CommitGridEdit();
            return _cwRows.Select(row => row.ToList()).ToList();
        }

        private void SetGridRows(List<List<String>> rows)
        {
            _cwRows.Clear();
            foreach (List<String> values in rows)
            {
                _cwRows.Add(CaptureGridRow.FromList(values));
            }

            // WinForms版は保存データが無くても1行は残していた(RowCount = 1)
            if (_cwRows.Count == 0)
            {
                _cwRows.Add(new CaptureGridRow());
            }
        }

        // 編集中のセルの値を確定させる(WPFのDataGridは編集中の値がまだ行データへ反映されていないことがある)
        private void CommitGridEdit()
        {
            cw_dataGridView.CommitEdit(DataGridEditingUnit.Row, true);
        }

        private void Profile_SelectedIndexChanged(object sender, SelectionChangedEventArgs e)
        {
            // SelectionChangedの時点ではTextがまだ古いので、SelectedItemから読む
            if (Profile.SelectedItem == null)
            {
                return;
            }
            LoadProfile(Path.Combine(_userDataFolder, Profile.SelectedItem.ToString()));
        }

        // プルダウンで既存ファイルが選ばれている時は、毎回ダイアログを開かず
        // 「上書きしますか?」の確認だけで済ませられるようにする(EventRecorderと同じ挙動)
        private void ProfileSave_Click(object sender, RoutedEventArgs e)
        {
            WpfProfile.SaveProfileWithDialog(_fio, Profile, _profileExtensions, _sr.Save, _userDataFolder, _settingFileName);
        }

        // Ctrl+Sで「設定値保存」ボタンと同じ動作にする(テキストボックス等にフォーカスがあっても拾える)
        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                ProfileSave_Click(this, new RoutedEventArgs());
            }
        }

        // 見つからなければ先頭列(0)を返す
        private int GetDataGridColumnIdx(String columnName)
        {
            int idx = Array.FindIndex(_dataGridColumns, column => column.HeaderName == columnName);
            return Math.Max(idx, 0);
        }

        // "Move"以外(LeftDown・空欄など)はすべて左クリック扱い
        private CaptWindow.MouseEventType GetMouseEvent(String mouseEventStr)
        {
            return (mouseEventStr == _mouseEventMoveStr) ? CaptWindow.MouseEventType.Move : CaptWindow.MouseEventType.LeftClick;
        }

        // "〇"のときだけキャプチャする(空欄・"×"はキャプチャしない)
        private Boolean IsCaptureEvent(String captureEventStr)
        {
            return captureEventStr == _executeStr;
        }

        private void fc_Button_Collect_Click(object sender, RoutedEventArgs e)
        {
            if (!Directory.Exists(fc_SourceFolderPath.Text))
            {
                MessageBox.Show("フォルダパスが不正です");
                return;
            }

            if (!EnsureDirectoryWithMessage(fc_DestFolderPath.Text))
            {
                return;
            }

            // ファイルを一つ一つ移動する
            string[] files = Directory.GetFiles(fc_SourceFolderPath.Text, fc_TargetFileName.Text, SearchOption.TopDirectoryOnly);

            InitProgressBar(files.Length);
            for (int i = 0; i < files.Length; i++)
            {
                String destPath = fc_DestFolderPath.Text + @"\" + Path.GetFileName(files[i]);

                // 移動元と移動先が同じフォルダなら、そのファイル自身と重なるだけなので動かさない
                if (!String.Equals(Path.GetFullPath(files[i]), Path.GetFullPath(destPath), StringComparison.OrdinalIgnoreCase))
                {
                    // File.Moveは移動先に同名ファイルがあると例外になり、途中で止まっていたため、連番を付けて避ける
                    File.Move(files[i], Logic.GetNonConflictFilePath(destPath));
                }

                // 進捗率の表示
                ShowProgress(i + 1);
            }
        }

        private void label_DebugMode_DoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount != 2)
            {
                return;
            }

            _debug.IsDebugMode = !_debug.IsDebugMode;
            MessageBox.Show("DebugMode=" + _debug.IsDebugMode.ToString());
        }

        public void SetStartTime()
        {
            textBox_StartTime.Text = DateTime.Now.ToString();
            textBox_ExpectEndTime.Text = "";
        }

        // doneCount件が終わった時点で呼ぶ(開始からの経過時間をdoneCountで割って1件分の処理時間とする)
        public void SetExpectEndTime(int totalCount, int doneCount = 1)
        {
            // 開始時間
            DateTime dtStart = DateTime.Parse(textBox_StartTime.Text);

            DateTime dtExpect = Logic.CalcExpectEndTime(dtStart, DateTime.Now, doneCount, totalCount);

            textBox_ExpectEndTime.Text = dtExpect.ToString();
        }

        private void pt_Radio_SelectPointOfEnd_Click(object sender, RoutedEventArgs e)
        {
            UpdatePictTrimSize();
        }

        private void pt_Radio_SelectSizeOfEnd_Click(object sender, RoutedEventArgs e)
        {
            UpdatePictTrimSize();
        }

        private void pt_ListBox_ListUp_DoubleClick(object sender, MouseButtonEventArgs e)
        {
            ExecuteSelectedFiles(pt_SourceFolderPath, pt_ListBox_ListUp);
        }

        private void pm_ListBox_ListUp_DoubleClick(object sender, MouseButtonEventArgs e)
        {
            ExecuteSelectedFiles(pm_SourceFolderPath, pm_ListBox_ListUp);
        }

        // リストボックスで選択中のファイルを開く(Trim/Mergeの各タブで共通)
        private void ExecuteSelectedFiles(TextBox folderPathCtrl, ListBox listCtrl)
        {
            foreach (String name in WpfControlUtils.GetSelectedNames(listCtrl).ToArray())
            {
                _util.ExecutePath(folderPathCtrl.Text + @"\" + name);
            }
        }

        // 実行ボタンを押した時に呼ぶ。前回の「N/N 完了」の表示もここで消す
        private void InitProgressBar(int maximum)
        {
            TextBox_Status.Text = "";
            ProgressBar_Status.Maximum = maximum;
            ProgressBar_Status.Minimum = 0;
            ProgressBar_Status.Value = 0;
        }

        // 進捗バーと「進捗/最大」の表示を更新する
        private void ShowProgress(int progress)
        {
            TextBox_Status.Text = progress + "/" + (int)ProgressBar_Status.Maximum;
            ProgressBar_Status.Value = progress;
        }

        // フォルダが無ければ作る(「作成しますか？」とは聞かずに作る)。作れなければメッセージを出してfalseを返す
        private Boolean EnsureDirectoryWithMessage(String dirPath)
        {
            try
            {
                if (dirPath.Trim() != String.Empty && _fio.EnsureDirectory(dirPath, true))
                {
                    return true;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("フォルダを作れませんでした。\n" + dirPath + "\n" + ex.Message);
                return false;
            }
            MessageBox.Show("無効なフォルダパスです。\n" + dirPath);
            return false;
        }

        // 元フォルダの中に、今回のバックアップ用の新しいフォルダ(Cheetos\BK\yyyyMMdd_種類[_連番])を作る。
        // 作れなければメッセージを出してnullを返す
        private String CreateBackupDirectoryWithMessage(String sourceFolderPath, String kind)
        {
            if (!Directory.Exists(sourceFolderPath))
            {
                MessageBox.Show("フォルダパスが不正です");
                return null;
            }
            try
            {
                return Logic.CreateBackupDirectory(sourceFolderPath, kind);
            }
            catch (Exception ex)
            {
                MessageBox.Show("バックアップ先のフォルダを作れませんでした。\n" + ex.Message);
                return null;
            }
        }

        private void InitializeBackgroundWorkers()
        {
            foreach (BackgroundWorker worker in new[] { _bkgWorkerTrim, _bkgWorkerMerge, _bkgWorkerOrient, _bkgWorkerRotation })
            {
                worker.WorkerReportsProgress = true;
                worker.WorkerSupportsCancellation = true;
                worker.ProgressChanged += BkgWorker_ProgressChanged;
            }

            _bkgWorkerTrim.DoWork += bkgWorkerTrim_DoWork;
            _bkgWorkerTrim.RunWorkerCompleted += bkgWorkerTrim_RunWorkerCompleted;
            _bkgWorkerMerge.DoWork += bkgWorkerMerge_DoWork;
            _bkgWorkerMerge.RunWorkerCompleted += bkgWorkerMerge_RunWorkerCompleted;
            _bkgWorkerOrient.DoWork += bkgWorkerOrient_DoWork;
            _bkgWorkerOrient.RunWorkerCompleted += bkgWorkerOrient_RunWorkerCompleted;
            _bkgWorkerRotation.DoWork += bkgWorkerRotation_DoWork;
            _bkgWorkerRotation.RunWorkerCompleted += bkgWorkerRotation_RunWorkerCompleted;
        }

        // 各タブのBackgroundWorker(Trim/Merge/Rotation/Orient)は進捗表示がまったく同じだったため、
        // 1つのハンドラを4つのProgressChangedから共有する。
        // 各Workerは「終わった件数」(1件目が終わったら1)を報告する
        // (以前は終わった項目の添字を報告していたため、1件目が終わっても「0/N」のままだった)
        private void BkgWorker_ProgressChanged(object sender, ProgressChangedEventArgs e)
        {
            // 進捗率の表示
            ShowProgress(e.ProgressPercentage);

            // 最初の報告で予想終了時間を表示(SetStartTimeで空欄にしてある)。
            // Mergeは対象外の項目を報告せずに飛ばすため、最初の報告が1とは限らない
            if (textBox_ExpectEndTime.Text == "" && e.ProgressPercentage > 0)
            {
                SetExpectEndTime((int)ProgressBar_Status.Maximum, e.ProgressPercentage);
            }
        }

        // 数値欄を整数として読む。空欄・数値以外・minValue未満ならメッセージを出してfalseを返す
        // (int.Parseのままだと空欄・数値以外で例外になっていた)
        private Boolean TryGetIntWithMessage(TextBox ctrl, String itemName, int minValue, out int value)
        {
            if (Logic.TryParseInt(ctrl.Text, minValue, out value))
            {
                return true;
            }

            MessageBox.Show((minValue == int.MinValue)
                ? itemName + "には整数を入力してください。"
                : itemName + "には" + minValue + "以上の整数を入力してください。");
            return false;
        }

        // 各タブのRunWorkerCompletedで共通の「キャンセル/エラー」表示。
        // 正常終了(e.Resultを読んでよい)ならtrueを返す
        private Boolean ShowWorkerCompletion(RunWorkerCompletedEventArgs e)
        {
            if (e.Cancelled)
            {
                // この場合はe.Resultにはアクセスできない
                MessageBox.Show("キャンセルされました");
                return false;
            }
            if (e.Error != null)
            {
                MessageBox.Show("エラーが発生しました[" + e.Error.Message + "]");
                return false;
            }
            return true;
        }

        // 指定フォルダ直下のファイル名をリストボックスへ並べる(Trim/Merge/Rotationの各タブで共通)
        private void ListUpFolderFiles(TextBox folderPathCtrl, ListBox listCtrl)
        {
            if (!Directory.Exists(folderPathCtrl.Text))
            {
                MessageBox.Show("フォルダパスが不正です");
                return;
            }

            string[] files = Directory.GetFiles(folderPathCtrl.Text, "*", SearchOption.TopDirectoryOnly);
            WpfUtils.SetSortedItems(listCtrl, files.Select(Path.GetFileName).ToArray());
        }

        private void InitializeDataGridView()
        {
            // 左端(行ヘッダ)の非表示・最下部(新規行)の非表示・幅の自動調整はXAML側で設定済み

            // ヘッダ作成とComboBoxのリスト作成
            for (int i = 0; i < _dataGridColumns.Length; i++)
            {
                cw_dataGridView.Columns[i].Header = _dataGridColumns[i].HeaderName;
            }
            ((DataGridComboBoxColumn)cw_dataGridView.Columns[GetDataGridColumnIdx(_gridHeaderMouseActionStr)]).ItemsSource = _mouseEventItems;
            ((DataGridComboBoxColumn)cw_dataGridView.Columns[GetDataGridColumnIdx(_gridHeaderCaptureStr)]).ItemsSource = _captureEventItems;

            cw_dataGridView.ItemsSource = _cwRows;
            _cwRows.Add(new CaptureGridRow());
        }

        // ドロップダウンの列は1回のクリックで編集を始めてプルダウンを開く(WinForms版のCellClickと同じ)
        private void cw_dataGridView_CellClick(object sender, MouseButtonEventArgs e)
        {
            DataGridCell cell = sender as DataGridCell;
            if (cell == null || cell.IsEditing || cell.IsReadOnly || cell.Column == null)
            {
                return;
            }

            int columnIdx = cw_dataGridView.Columns.IndexOf(cell.Column);
            if (columnIdx < 0 || columnIdx >= _dataGridColumns.Length)
            {
                return;
            }

            switch (_dataGridColumns[columnIdx].Type)
            {
                case DataGridType.DropDown:
                    if (!cell.IsFocused)
                    {
                        cell.Focus();
                    }
                    cw_dataGridView.BeginEdit(e);
                    break;

                case DataGridType.CheckBox:
                    // シングルクリックでは何もしない(ダブルクリックで切り替える。cw_dataGridView_CellDoubleClick)。
                    // XAMLで読み取り専用にしてあるので、実際は上のIsReadOnlyで戻る
                    break;

                default:
                    break;
            }
        }

        // CheckBox型(Capture列)のセルをダブルクリックしたら〇/×を切り替える(WinForms版と同じ)
        private void cw_dataGridView_CellDoubleClick(object sender, MouseButtonEventArgs e)
        {
            DataGridCell cell = sender as DataGridCell;
            if (cell == null || e.ChangedButton != MouseButton.Left)
            {
                return;
            }

            if (ToggleCheckBoxCell(cell.DataContext as CaptureGridRow, cell.Column))
            {
                e.Handled = true;
            }
        }

        // CheckBox型(Capture列)のセルを選んでいる時は、Spaceキーでも〇/×を切り替える
        // (プルダウンを出さなくしたので、キーボードだけでも変えられるようにしておく。WinForms版と同じ)
        private void cw_dataGridView_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            // Ctrl+V: Excelなどからコピーした表を、選択中のセルを左上にして貼り付ける
            // (セルの編集中はTextBoxへの普通の貼り付けにする)
            if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control && e.OriginalSource is DataGridCell)
            {
                PasteToGrid();
                e.Handled = true;
                return;
            }

            if (e.Key != Key.Space || Keyboard.Modifiers != ModifierKeys.None)
            {
                return;
            }

            DataGridCellInfo current = cw_dataGridView.CurrentCell;
            if (ToggleCheckBoxCell(current.Item as CaptureGridRow, current.Column))
            {
                e.Handled = true;
            }
        }

        // CheckBox型の列のセルなら、〇(キャプチャする)と×(しない)を切り替えてtrueを返す。
        // 未設定のセルは〇にする。CheckBox型以外の列・行が無い所なら何もせずfalseを返す
        private Boolean ToggleCheckBoxCell(CaptureGridRow row, DataGridColumn column)
        {
            if (row == null || column == null)
            {
                return false;
            }

            int columnIdx = cw_dataGridView.Columns.IndexOf(column);
            if (columnIdx < 0 || columnIdx >= _dataGridColumns.Length
                || _dataGridColumns[columnIdx].Type != DataGridType.CheckBox)
            {
                return false;
            }

            row[columnIdx] = Logic.ToggleChoice(row[columnIdx], _executeStr, _notExecuteStr);
            return true;
        }

        // クリップボードの表(列はタブ、行は改行区切り)を、選択中のセルを左上にして書き込む。
        // 行が足りなければ足す。表の右端より右の列は捨てる。
        // ドロップダウン/〇×の列は、選べる値(Move/LeftDown、〇/×)か空欄のときだけ書き込む
        private void PasteToGrid()
        {
            String text;
            try
            {
                text = Clipboard.GetText();
            }
            catch (Exception)
            {
                // 他のアプリがクリップボードを使っている
                return;
            }
            List<String[]> table = Logic.ParseTableText(text);
            if (table.Count == 0)
            {
                return;
            }

            CommitGridEdit();
            int startRow = GetCurrentGridRowIndex();
            DataGridColumn currentColumn = cw_dataGridView.CurrentCell.Column;
            int startColumn = (currentColumn == null) ? 0 : Math.Max(cw_dataGridView.Columns.IndexOf(currentColumn), 0);

            for (int r = 0; r < table.Count; r++)
            {
                int rowIdx = startRow + r;
                while (rowIdx >= _cwRows.Count)
                {
                    _cwRows.Add(new CaptureGridRow());
                }
                for (int c = 0; c < table[r].Length && startColumn + c < _dataGridColumns.Length; c++)
                {
                    int columnIdx = startColumn + c;
                    String value = table[r][c].Trim();
                    if (IsPastableValue(columnIdx, value))
                    {
                        _cwRows[rowIdx][columnIdx] = value;
                    }
                }
            }
        }

        private Boolean IsPastableValue(int columnIdx, String value)
        {
            if (value == String.Empty)
            {
                return true;
            }
            switch (_dataGridColumns[columnIdx].Type)
            {
                case DataGridType.DropDown:
                    return Array.IndexOf(_mouseEventItems, value) >= 0;
                case DataGridType.CheckBox:
                    return Array.IndexOf(_captureEventItems, value) >= 0;
                default:
                    return true;
            }
        }

        // 現在行(WinForms版のCurrentRow)の位置。どこも選ばれていなければ先頭行(0)
        // (WinForms版は行が必ずどれか選ばれていた(先頭行)ので、それに合わせる)
        private int GetCurrentGridRowIndex()
        {
            CaptureGridRow current = cw_dataGridView.CurrentItem as CaptureGridRow
                ?? cw_dataGridView.CurrentCell.Item as CaptureGridRow;
            return (current == null) ? 0 : Math.Max(_cwRows.IndexOf(current), 0);
        }

        private void cw_Button_AddLine_Click(object sender, RoutedEventArgs e)
        {
            CommitGridEdit();

            int insertIdx = Math.Min(GetCurrentGridRowIndex() + 1, _cwRows.Count);

            CaptureGridRow row = new CaptureGridRow();
            row[GetDataGridColumnIdx(_gridHeaderMouseActionStr)] = _mouseEventMoveStr;
            row[GetDataGridColumnIdx(_gridHeaderCaptureStr)] = _notExecuteStr;
            _cwRows.Insert(insertIdx, row);
        }

        private void cw_Button_DelLine_Click(object sender, RoutedEventArgs e)
        {
            CommitGridEdit();

            if (_cwRows.Count <= 1)
            {
                return;
            }
            _cwRows.RemoveAt(GetCurrentGridRowIndex());
        }

        private void MergeExec_Click(object sender, RoutedEventArgs e)
        {
            MergeExec();
        }

        private void Button_MergeListup_Click(object sender, RoutedEventArgs e)
        {
            ListUpPictMerge();
        }

        private void pm_ListBox_ListUp_SelectedIndexChanged(object sender, SelectionChangedEventArgs e)
        {
            pm_TextBox_Status.Text = "ファイル数：" + pm_ListBox_ListUp.SelectedItems.Count.ToString();
        }

        // ラベルのダブルクリックで、対応するパス欄の読み取り専用を切り替える
        private void UpdateReadOnly(object sender, MouseButtonEventArgs e)
        {
            TextBox target = GetPathTextBoxOfLabel((sender as FrameworkElement).Name);
            if (target != null)
            {
                target.IsReadOnly = !target.IsReadOnly;
            }
        }

        private TextBox GetPathTextBoxOfLabel(String labelName)
        {
            switch (labelName)
            {
                case "pt_Label_SourceFolderPath": return pt_SourceFolderPath;
                case "pr_Label_SourceFolderPath": return pr_SourceFolderPath;
                case "do_Label_SourceFolderPath": return do_SourceFolderPath;
                case "do_Label_DestPortFolderPath": return do_DestPortFolderPath;
                case "do_Label_DestLandFolderPath": return do_DestLandFolderPath;
                case "pm_Label_SourceFolderPath": return pm_SourceFolderPath;
                case "fc_Label_SourceFolderPath": return fc_SourceFolderPath;
                default: return null;
            }
        }

        // パス欄でEnterを押すと、そのパス(フォルダ/ファイル)を開く
        private void ExecutePath(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                _util.ExecutePath((sender as TextBox).Text);
            }
        }
    }
}
