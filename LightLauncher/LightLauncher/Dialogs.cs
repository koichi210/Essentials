using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.IO;
using System.Windows.Forms;
using StandardTemplate;

namespace LightLauncher
{
    /// <summary>ダイアログの共通の形(コードで組み立てる小さな窓。デザイナーは使わない)</summary>
    internal abstract class SmallDialog : Form
    {
        protected SmallDialog(string title)
        {
            Text = title;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            TopMost = true;
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96F, 96F);
            Font = new Font("Yu Gothic UI", 9.75F);
            Padding = new Padding(12);
            WinFormsDarkTheme.Attach(this);
        }

        /// <summary>OK・キャンセルを右下に並べ、Enter/Esc に結び付ける</summary>
        protected FlowLayoutPanel CreateButtons(Func<bool> validate)
        {
            var ok = new Button { Text = "OK", Width = 88, Height = 28, Margin = new Padding(0, 0, 8, 0) };
            var cancel = new Button { Text = "キャンセル", Width = 88, Height = 28, DialogResult = DialogResult.Cancel, Margin = new Padding(0) };
            ok.Click += (s, e) =>
            {
                if (validate == null || validate())
                {
                    DialogResult = DialogResult.OK;
                }
            };
            AcceptButton = ok;
            CancelButton = cancel;
            var panel = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.RightToLeft,
                Dock = DockStyle.Bottom,
                AutoSize = true,
                Padding = new Padding(0, 12, 0, 0),
            };
            panel.Controls.Add(cancel);
            panel.Controls.Add(ok);
            return panel;
        }
    }

    /// <summary>名前を1つ入れてもらうダイアログ</summary>
    internal sealed class TextInputDialog : SmallDialog
    {
        private readonly TextBox _text;

        public TextInputDialog(string title, string prompt, string initial = "") : base(title)
        {
            ClientSize = new Size(380, 120);
            var label = new Label { Text = prompt, Dock = DockStyle.Top, AutoSize = false, Height = 24, TabIndex = 0 };
            _text = new TextBox { Text = initial ?? "", Dock = DockStyle.Top, TabIndex = 1 };
            FlowLayoutPanel buttons = CreateButtons(() =>
            {
                if (_text.Text.Trim().Length > 0)
                {
                    return true;
                }
                MessageBox.Show(this, "名前を入力してください。", "確認", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            });
            buttons.TabIndex = 2;
            Controls.Add(buttons);
            Controls.Add(_text);
            Controls.Add(label);
            Shown += (s, e) =>
            {
                _text.Focus();
                _text.SelectAll();
            };
        }

        public string InputText => _text.Text.Trim();
    }

    /// <summary>
    /// 項目の新規登録(魔法陣ランチャーの「登録」と同じ1画面): パス/URL・名前・タグ・絵文字・メモ。
    /// タグはカンマ区切りで入れるか、下の既存タグをクリックで足す。先頭のタグが置き場所(セクション)になり、
    /// 初めてのタグ名なら自動で作られる。
    /// </summary>
    internal sealed class ItemRegisterDialog : SmallDialog
    {
        private readonly TextBox _path;
        private readonly TextBox _name;
        private readonly TextBox _tags;
        private readonly TextBox _emoji;
        private readonly TextBox _note;

        public ItemRegisterDialog(IEnumerable<KeyValuePair<string, Color>> knownTags, string initialTag) : base("登録")
        {
            ClientSize = new Size(520, 390);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, AutoSize = false };
            // 列: 見出し / 入力欄 / 参照ボタン(パスの行だけ。ほかの行の入力欄は2列ぶち抜き)
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 84));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 84));

            _path = new TextBox { Dock = DockStyle.Fill, PlaceholderText = @"C:\Users\...\フォルダ ／ https://... ／ vscode://...", TabIndex = 1 };
            var browse = new Button { Text = "参照...", Dock = DockStyle.Fill, TabIndex = 2 };
            browse.Click += (s, e) => Browse();
            _name = new TextBox { Dock = DockStyle.Fill, PlaceholderText = "空ならパスから付けます", TabIndex = 3 };
            _tags = new TextBox { Dock = DockStyle.Fill, PlaceholderText = "タグを入力（カンマ , で区切る。先頭のタグが置き場所）", Text = initialTag ?? "", TabIndex = 4 };
            _emoji = new TextBox { Dock = DockStyle.Fill, PlaceholderText = "自動", TextAlign = HorizontalAlignment.Center, TabIndex = 5 };
            _note = new TextBox { Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Vertical, AcceptsReturn = true, TabIndex = 6 };

            var chips = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, Margin = new Padding(0, 4, 0, 4) };
            foreach (var tag in knownTags)
            {
                string name = tag.Key;
                var chip = new Button
                {
                    Text = name,
                    AutoSize = true,
                    AutoSizeMode = AutoSizeMode.GrowAndShrink,
                    MinimumSize = new Size(0, 26),
                    Padding = new Padding(6, 0, 6, 0),
                    FlatStyle = FlatStyle.Flat,
                    ForeColor = tag.Value,
                    Margin = new Padding(0, 0, 6, 6),
                    TabStop = false,
                    Cursor = Cursors.Hand,
                };
                chip.FlatAppearance.BorderColor = tag.Value;
                chip.Click += (s, e) => AddTagText(name);
                chips.Controls.Add(chip);
            }

            void Row(string label, Control field, int height, bool wide)
            {
                int row = layout.RowStyles.Count;
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
                layout.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Top, Margin = new Padding(0, 6, 0, 0) }, 0, row);
                layout.Controls.Add(field, 1, row);
                if (wide)
                {
                    layout.SetColumnSpan(field, 2);
                }
            }

            Row("パス / URL", _path, 34, false);
            layout.Controls.Add(browse, 2, 0);
            Row("名前", _name, 34, true);
            Row("タグ", _tags, 34, true);
            Row("既存のタグ", chips, 66, true);
            Row("絵文字", _emoji, 34, false);
            Row("メモ", _note, 90, true);
            _emoji.Dock = DockStyle.Left;
            _emoji.Width = 80;

            FlowLayoutPanel buttons = CreateButtons(() =>
            {
                if (_path.Text.Trim().Length > 0)
                {
                    return true;
                }
                MessageBox.Show(this, "パス / URL を入力してください。", "確認", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            });
            buttons.TabIndex = 7;
            Controls.Add(layout);
            Controls.Add(buttons);
            Shown += (s, e) => _path.Focus();
        }

        public string ItemPath => _path.Text;

        public string ItemName => _name.Text;

        public string ItemEmoji => _emoji.Text;

        public string ItemNote => _note.Text;

        /// <summary>カンマ(、・全角も)で区切ったタグ</summary>
        public List<string> ItemTags => _tags.Text.Split(',', '，', '、')
            .Select(t => t.Trim()).Where(t => t.Length > 0).Distinct().ToList();

        private void AddTagText(string name)
        {
            if (ItemTags.Contains(name))
            {
                return;
            }
            string current = _tags.Text.TrimEnd().TrimEnd(',', '，', '、').TrimEnd();
            _tags.Text = current.Length == 0 ? name : current + ", " + name;
            _tags.SelectionStart = _tags.TextLength;
        }

        private void Browse()
        {
            using var dialog = new OpenFileDialog
            {
                Title = "登録するファイルを選択",
                Filter = "すべてのファイル (*.*)|*.*",
            };
            if (dialog.ShowDialog(this) == DialogResult.OK)
            {
                _path.Text = dialog.FileName;
            }
        }
    }

    /// <summary>項目(名前＋リンク先)の編集。名前は空でもよい(MagicLauncher と同じく、リンク先から表示名を決める)</summary>
    internal sealed class ItemEditDialog : SmallDialog
    {
        private readonly TextBox _title;
        private readonly TextBox _path;

        public ItemEditDialog(string title, string itemTitle = "", string itemPath = "") : base(title)
        {
            ClientSize = new Size(480, 170);
            var layout = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, RowCount = 4 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            var titleLabel = new Label { Text = "名前（空ならリンク先から決める）", AutoSize = true, Margin = new Padding(0, 0, 0, 2), TabIndex = 0 };
            _title = new TextBox { Text = itemTitle ?? "", Dock = DockStyle.Fill, PlaceholderText = "例: メモ帳", Margin = new Padding(0, 0, 0, 10), TabIndex = 1 };
            var pathLabel = new Label { Text = "リンク先（exe・URL・フォルダ・ファイル。%USERPROFILE% なども使える）", AutoSize = true, Margin = new Padding(0, 0, 0, 2), TabIndex = 2 };
            _path = new TextBox { Text = itemPath ?? "", Dock = DockStyle.Fill, PlaceholderText = @"例: C:\Windows\notepad.exe", Margin = new Padding(0), TabIndex = 3 };
            var browse = new Button { Text = "参照...", Width = 72, Height = 26, Margin = new Padding(8, 0, 0, 0), TabIndex = 4 };
            browse.Click += (s, e) => Browse();

            layout.Controls.Add(titleLabel, 0, 0);
            layout.SetColumnSpan(titleLabel, 2);
            layout.Controls.Add(_title, 0, 1);
            layout.SetColumnSpan(_title, 2);
            layout.Controls.Add(pathLabel, 0, 2);
            layout.SetColumnSpan(pathLabel, 2);
            layout.Controls.Add(_path, 0, 3);
            layout.Controls.Add(browse, 1, 3);
            layout.TabIndex = 0;

            FlowLayoutPanel buttons = CreateButtons(() =>
            {
                if (_path.Text.Trim().Length > 0)
                {
                    return true;
                }
                MessageBox.Show(this, "リンク先を入力してください。", "確認", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            });
            buttons.TabIndex = 1;
            Controls.Add(buttons);
            Controls.Add(layout);
            Shown += (s, e) => _title.Focus();
        }

        public string ItemTitle => _title.Text;

        public string ItemPath => _path.Text;

        private void Browse()
        {
            using var dialog = new OpenFileDialog
            {
                Title = "起動するファイルを選択",
                Filter = "実行ファイル (*.exe)|*.exe|すべてのファイル (*.*)|*.*",
            };
            if (dialog.ShowDialog(this) != DialogResult.OK)
            {
                return;
            }
            _path.Text = dialog.FileName;
            if (string.IsNullOrWhiteSpace(_title.Text))
            {
                _title.Text = Path.GetFileNameWithoutExtension(dialog.FileName);
            }
        }
    }
}
