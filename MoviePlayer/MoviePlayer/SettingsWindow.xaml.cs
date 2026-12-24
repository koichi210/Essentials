using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using StandardTemplate;
using StandardTemplate.Wpf;

namespace MoviePlayer
{
    /// <summary>設定画面。送り戻しの秒数・スナップショットの保存先・ホットキーを変える(「OK」を押すまで本体には反映しない)</summary>
    public partial class SettingsWindow : Window
    {
        private readonly AppSettings _settings;
        private HotkeyMap _keys;
        private readonly Dictionary<PlayerAction, TextBlock> _labels = new Dictionary<PlayerAction, TextBlock>();
        private readonly Dictionary<Tuple<PlayerAction, int>, Button> _buttons = new Dictionary<Tuple<PlayerAction, int>, Button>();
        // いまキーが押されるのを待っている場所
        private Tuple<PlayerAction, int> _waiting;

        internal SettingsWindow(AppSettings settings)
        {
            _settings = settings;
            _keys = HotkeyMap.FromSettings(settings.Hotkeys);
            InitializeComponent();
            WpfDarkTheme.AttachSystemMenu(this);
            BuildKeyRows();
            ShowValues(settings.SeekShortSeconds, settings.SeekMiddleSeconds, settings.SeekLongSeconds, settings.SnapshotFolder);
        }

        private void ShowValues(int shortSeconds, int middleSeconds, int longSeconds, string folder)
        {
            ShortBox.Text = shortSeconds.ToString();
            MiddleBox.Text = middleSeconds.ToString();
            LongBox.Text = longSeconds.ToString();
            FolderBox.Text = folder ?? "";
            ShowKeys();
        }

        private void BuildKeyRows()
        {
            int row = 0;
            foreach (PlayerAction action in HotkeyMap.Actions)
            {
                KeyGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var label = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
                Place(label, row, 0);
                _labels[action] = label;
                for (int slot = 0; slot < HotkeyMap.SlotCount; slot++)
                {
                    var target = Tuple.Create(action, slot);
                    var button = new Button { Padding = new Thickness(4, 2, 4, 2), Margin = new Thickness(0, 1, 2, 1), Focusable = false };
                    button.Click += (s, e) => BeginWait(target);
                    Place(button, row, 1 + slot * 2);
                    _buttons[target] = button;
                    var clear = new Button { Content = "×", Margin = new Thickness(0, 1, 8, 1), Focusable = false, ToolTip = "割り当てを外す" };
                    clear.Click += (s, e) =>
                    {
                        _waiting = null;
                        _keys.Set(target.Item1, target.Item2, null);
                        ShowKeys();
                    };
                    Place(clear, row, 2 + slot * 2);
                }
                row++;
            }
        }

        private void Place(UIElement element, int row, int column)
        {
            Grid.SetRow(element, row);
            Grid.SetColumn(element, column);
            KeyGrid.Children.Add(element);
        }

        private void ShowKeys()
        {
            foreach (KeyValuePair<Tuple<PlayerAction, int>, Button> pair in _buttons)
            {
                bool waiting = pair.Key.Equals(_waiting);
                pair.Value.Content = waiting ? "キーを押す…" : _keys.Get(pair.Key.Item1, pair.Key.Item2)?.ToString() ?? "なし";
                pair.Value.FontWeight = waiting ? FontWeights.Bold : FontWeights.Normal;
            }
        }

        private void ShowLabels()
        {
            foreach (KeyValuePair<PlayerAction, TextBlock> pair in _labels)
            {
                pair.Value.Text = Label(pair.Key);
            }
        }

        // 入力中の秒数をそのまま名前に出す(「10秒送り」など)。読めない間は元の設定の秒数で出す
        private string Label(PlayerAction action)
        {
            return ActionText.Get(action,
                ActionText.TryReadSeconds(ShortBox.Text, out int s) ? s : _settings.SeekShortSeconds,
                ActionText.TryReadSeconds(MiddleBox.Text, out int m) ? m : _settings.SeekMiddleSeconds,
                ActionText.TryReadSeconds(LongBox.Text, out int l) ? l : _settings.SeekLongSeconds);
        }

        private void SecondsBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            ShowLabels();
        }

        private void BeginWait(Tuple<PlayerAction, int> target)
        {
            _waiting = target;
            MessageText.Text = "「" + Label(target.Item1) + "」に使うキーを押してね(ホイールを回してもOK)。やめるときは、ほかの場所をクリック。";
            ShowKeys();
        }

        private void EndWait(Hotkey key)
        {
            Tuple<PlayerAction, int> target = _waiting;
            _waiting = null;
            PlayerAction? taken = _keys.Set(target.Item1, target.Item2, key);
            MessageText.Text = "「" + Label(target.Item1) + "」を " + key + " にしたよ。"
                + (taken.HasValue ? "同じキーを使っていた「" + Label(taken.Value) + "」からは外したよ。" : "");
            ShowKeys();
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            Key key = Hotkey.RealKey(e);
            if (_waiting != null)
            {
                if (Hotkey.IsUsable(key))
                {
                    EndWait(new Hotkey(Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift), key));
                }
                e.Handled = true;
            }
            else if (key == Key.Escape)
            {
                Close();
                e.Handled = true;
            }
        }

        private void Window_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (_waiting != null && e.Delta != 0)
            {
                EndWait(Hotkey.FromWheel(Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift), e.Delta > 0));
                e.Handled = true;
            }
        }

        private void Window_PreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            // キー待ちの間にほかの場所を押したら、待つのをやめる(別のキーのボタンなら、このあと Click でそちらの待ちが始まる)
            if (_waiting != null)
            {
                _waiting = null;
                ShowKeys();
            }
        }

        private void BrowseButton_Click(object sender, RoutedEventArgs e)
        {
            string folder = DataFolderChooser.ChooseFolder("スナップショットの保存先を選ぶ", FolderBox.Text.Trim());
            if (folder != null)
            {
                FolderBox.Text = folder;
            }
        }

        private void ResetButton_Click(object sender, RoutedEventArgs e)
        {
            _waiting = null;
            _keys = new HotkeyMap();
            ShowValues(AppSettings.DefaultSeekShort, AppSettings.DefaultSeekMiddle, AppSettings.DefaultSeekLong, "");
            MessageText.Text = "秒数・保存先・ホットキーを初期値に戻したよ。「OK」で決定、「キャンセル」なら元のまま。";
        }

        private void OkButton_Click(object sender, RoutedEventArgs e)
        {
            var boxes = new[] { ShortBox, MiddleBox, LongBox };
            var seconds = new int[boxes.Length];
            for (int i = 0; i < boxes.Length; i++)
            {
                if (!ActionText.TryReadSeconds(boxes[i].Text, out seconds[i]))
                {
                    MessageText.Text = "送り・戻しの時間は、1〜10800(3時間)の整数で入れてね。";
                    boxes[i].Focus();
                    boxes[i].SelectAll();
                    return;
                }
            }
            string folder = FolderBox.Text.Trim();
            if (folder.Length > 0 && !IsFullFolderPath(folder))
            {
                MessageText.Text = "スナップショットの保存先は、C:\\… のように最初から書いたフォルダにしてね(「参照…」で選べるよ)。";
                FolderBox.Focus();
                FolderBox.SelectAll();
                return;
            }
            _settings.SeekShortSeconds = seconds[0];
            _settings.SeekMiddleSeconds = seconds[1];
            _settings.SeekLongSeconds = seconds[2];
            _settings.SnapshotFolder = folder;
            _settings.Hotkeys = _keys.ToSettings();
            DialogResult = true;
        }

        private static bool IsFullFolderPath(string path)
        {
            if (path.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
            {
                return false;
            }
            return path.StartsWith(@"\\") || (path.Length >= 3 && char.IsLetter(path[0]) && path[1] == ':' && (path[2] == '\\' || path[2] == '/'));
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
