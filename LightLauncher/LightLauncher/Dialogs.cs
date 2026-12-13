using System;
using System.Drawing;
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

    /// <summary>項目(名前＋リンク先)の追加・編集。名前は空でもよい(MagicLauncher と同じく、リンク先から表示名を決める)</summary>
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
