using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Launcher.Services;

namespace LightLauncher
{
    /// <summary>ホットキーの一覧。追加・変更・削除して、OK でまとめて決める</summary>
    internal sealed class LaunchHotkeysDialog : SmallDialog
    {
        private readonly List<LaunchHotkey> _items;
        private readonly Func<string, IEnumerable<LaunchHotkey>, string> _check;
        private readonly HashSet<LaunchHotkey> _unavailable;
        private readonly ListView _list;
        private readonly Button _edit;
        private readonly Button _remove;

        /// <param name="items">いまのホットキー</param>
        /// <param name="unavailable">そのうち、登録できていないもの</param>
        /// <param name="check">(キー, ほかのホットキー) → 使えるなら null、使えないなら理由</param>
        public LaunchHotkeysDialog(IEnumerable<LaunchHotkey> items, IEnumerable<LaunchHotkey> unavailable, Func<string, IEnumerable<LaunchHotkey>, string> check)
            : base("ホットキー")
        {
            _items = items.ToList();
            _unavailable = new HashSet<LaunchHotkey>(unavailable);
            _check = check;
            ClientSize = new Size(600, 320);

            var prompt = new Label
            {
                Text = "どのアプリを使っていても、キーを押すと exe や bat を起動します（いくつでも登録できます）。",
                Dock = DockStyle.Top,
                AutoSize = false,
                Height = 28,
                TabIndex = 0,
            };
            _list = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                HeaderStyle = ColumnHeaderStyle.None,
                FullRowSelect = true,
                MultiSelect = false,
                HideSelection = false,
                ShowItemToolTips = true,
                TabIndex = 0,
            };
            _list.Columns.Add("キー", 150);
            _list.Columns.Add("起動するもの", 300);
            _list.SelectedIndexChanged += (s, e) => UpdateButtons();
            _list.DoubleClick += (s, e) => EditSelected();
            _list.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Delete)
                {
                    RemoveSelected();
                }
            };
            _list.ClientSizeChanged += (s, e) => _list.Columns[1].Width = Math.Max(80, _list.ClientSize.Width - _list.Columns[0].Width);

            // 右の縦ボタン。幅は下の「キャンセル」と同じにして、左右の端をそろえる
            var add = new Button { Text = "追加...", Width = 88, Height = 28, Margin = new Padding(0, 0, 0, 8), TabIndex = 0 };
            _edit = new Button { Text = "変更...", Width = 88, Height = 28, Margin = new Padding(0, 0, 0, 8), TabIndex = 1 };
            _remove = new Button { Text = "削除", Width = 88, Height = 28, Margin = new Padding(0), TabIndex = 2 };
            add.Click += (s, e) => Add();
            _edit.Click += (s, e) => EditSelected();
            _remove.Click += (s, e) => RemoveSelected();
            var side = new FlowLayoutPanel
            {
                Dock = DockStyle.Right,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoSize = true,
                Padding = new Padding(8, 0, 0, 0),
                TabIndex = 1,
            };
            side.Controls.Add(add);
            side.Controls.Add(_edit);
            side.Controls.Add(_remove);
            var body = new Panel { Dock = DockStyle.Fill, TabIndex = 1 };
            body.Controls.Add(_list);
            body.Controls.Add(side);

            FlowLayoutPanel buttons = CreateButtons(null);
            buttons.TabIndex = 2;
            Controls.Add(body);
            Controls.Add(buttons);
            Controls.Add(prompt);
            ShowItems(-1);
        }

        /// <summary>OK で決まったホットキー</summary>
        public IReadOnlyList<LaunchHotkey> Result => _items;

        private void ShowItems(int select)
        {
            _list.BeginUpdate();
            _list.Items.Clear();
            foreach (LaunchHotkey item in _items)
            {
                bool bad = _unavailable.Contains(item);
                var row = new ListViewItem(item.Key) { ToolTipText = item.Path };
                row.SubItems.Add((bad ? "⚠ 使えていません: " : "") + LaunchHotkeys.DisplayName(item.Path));
                _list.Items.Add(row);
            }
            _list.EndUpdate();
            if (select >= 0 && select < _items.Count)
            {
                _list.Items[select].Selected = true;
                _list.Items[select].Focused = true;
            }
            UpdateButtons();
        }

        private void UpdateButtons()
        {
            _edit.Enabled = _remove.Enabled = _list.SelectedIndices.Count > 0;
        }

        private void Add()
        {
            LaunchHotkey added = Ask("ホットキーの追加", new LaunchHotkey("", ""), _items);
            if (added != null)
            {
                _items.Add(added);
                ShowItems(_items.Count - 1);
            }
        }

        private void EditSelected()
        {
            if (_list.SelectedIndices.Count == 0)
            {
                return;
            }
            int index = _list.SelectedIndices[0];
            LaunchHotkey changed = Ask("ホットキーの変更", _items[index], _items.Where((item, i) => i != index).ToList());
            if (changed != null)
            {
                _items[index] = changed;
                _unavailable.Remove(changed); // いま使えることを確かめたので
                ShowItems(index);
            }
        }

        private void RemoveSelected()
        {
            if (_list.SelectedIndices.Count == 0)
            {
                return;
            }
            int index = _list.SelectedIndices[0];
            _items.RemoveAt(index);
            ShowItems(Math.Min(index, _items.Count - 1));
        }

        private LaunchHotkey Ask(string title, LaunchHotkey current, IReadOnlyList<LaunchHotkey> others)
        {
            using var dialog = new LaunchHotkeyEditDialog(title, current, key => _check(key, others));
            return dialog.ShowDialog(this) == DialogResult.OK ? dialog.Result : null;
        }
    }

    /// <summary>ホットキー1つの入力(押すキーと、起動するファイル)</summary>
    internal sealed class LaunchHotkeyEditDialog : SmallDialog
    {
        private readonly HotkeyDialog.HotkeyBox _key;
        private readonly TextBox _path;

        public LaunchHotkeyEditDialog(string title, LaunchHotkey current, Func<string, string> check) : base(title)
        {
            ClientSize = new Size(480, 184);
            var layout = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, RowCount = 4, TabIndex = 0 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            var keyLabel = new Label { Text = "キー（欄の中でそのまま押す。Ctrl・Alt・Shift・Win のどれか＋ほかのキー1つ）", AutoSize = true, Margin = new Padding(0, 0, 0, 2), TabIndex = 0 };
            _key = new HotkeyDialog.HotkeyBox { EmptyText = "（ここでキーを押す）", Dock = DockStyle.Fill, HotkeyText = current.Key, Margin = new Padding(0, 0, 0, 10), TabIndex = 1 };
            var pathLabel = new Label { Text = "起動するファイル（exe・bat など）", AutoSize = true, Margin = new Padding(0, 0, 0, 2), TabIndex = 2 };
            _path = new TextBox { Text = current.Path, Dock = DockStyle.Fill, PlaceholderText = @"例: C:\Tools\backup.bat", Margin = new Padding(0), TabIndex = 3 };
            var browse = new Button { Text = "参照...", Width = 88, Height = 26, Margin = new Padding(8, 0, 0, 0), TabIndex = 4 };
            browse.Click += (s, e) => Browse();
            layout.Controls.Add(keyLabel, 0, 0);
            layout.SetColumnSpan(keyLabel, 2);
            layout.Controls.Add(_key, 0, 1);
            layout.SetColumnSpan(_key, 2);
            layout.Controls.Add(pathLabel, 0, 2);
            layout.SetColumnSpan(pathLabel, 2);
            layout.Controls.Add(_path, 0, 3);
            layout.Controls.Add(browse, 1, 3);

            FlowLayoutPanel buttons = CreateButtons(() =>
            {
                string error = check(_key.HotkeyText);
                if (error != null)
                {
                    MessageBox.Show(this, error, "確認", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    _key.Focus();
                    return false;
                }
                string path = ConfigService.StripQuotes(_path.Text).Trim();
                if (path.Length == 0)
                {
                    MessageBox.Show(this, "起動するファイルを選んでください。", "確認", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    _path.Focus();
                    return false;
                }
                Result = new LaunchHotkey(_key.HotkeyText, path);
                return true;
            });
            buttons.TabIndex = 1;
            Controls.Add(buttons);
            Controls.Add(layout);
            Shown += (s, e) => _key.Focus();
        }

        public LaunchHotkey Result { get; private set; }

        private void Browse()
        {
            using var dialog = new OpenFileDialog
            {
                Title = "起動するファイルを選択",
                Filter = "プログラム・バッチ (*.exe;*.bat;*.cmd;*.lnk)|*.exe;*.bat;*.cmd;*.lnk|すべてのファイル (*.*)|*.*",
            };
            if (dialog.ShowDialog(this) == DialogResult.OK)
            {
                _path.Text = dialog.FileName;
            }
        }
    }
}
