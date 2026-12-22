using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Launcher.Services;

namespace LightLauncher
{
    /// <summary>
    /// スタートメニューのピン留めを、まとめて登録する1画面。一覧から外したいものだけチェックを外して OK。
    /// 登録済みのもの・リンク先が見つからないものは、最初からチェックを外しておく。
    /// </summary>
    internal sealed class StartPinsDialog : SmallDialog
    {
        public const string DefaultSection = "スタートメニュー";

        private readonly Func<List<StartPin>> _load;
        private readonly HashSet<string> _registered;
        private readonly CheckedListBox _list;
        private readonly ComboBox _section;
        private readonly Label _status;
        private readonly Button _checkAll;
        private readonly Button _checkNone;
        private List<StartPin> _pins = new List<StartPin>();

        public StartPinsDialog(Func<List<StartPin>> load, IEnumerable<string> registeredPaths, IEnumerable<string> sections)
            : base("スタートのピン留めを一括登録")
        {
            _load = load;
            _registered = new HashSet<string>(registeredPaths.Select(StartPins.Normalize));
            ClientSize = new Size(460, 480);

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));

            var sectionLabel = new Label { Text = "入れるセクション", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(0) };
            _section = new ComboBox { Text = DefaultSection, Dock = DockStyle.Fill, Margin = new Padding(0, 4, 0, 4), TabIndex = 0 };
            _section.Items.AddRange(sections.Cast<object>().ToArray());
            _list = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true, IntegralHeight = false, Margin = new Padding(0), TabIndex = 1 };
            _checkAll = new Button { Text = "すべて選ぶ", Dock = DockStyle.Fill, Margin = new Padding(0, 6, 8, 2), TabIndex = 2, Enabled = false };
            _checkNone = new Button { Text = "すべて外す", Dock = DockStyle.Fill, Margin = new Padding(0, 6, 8, 2), TabIndex = 3, Enabled = false };
            _status = new Label { Text = "ピン留めを読み込んでいます…（数秒かかります）", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(0) };
            _checkAll.Click += (s, e) => CheckAll(true);
            _checkNone.Click += (s, e) => CheckAll(false);
            // ItemCheck は変わる前に来るので、変わったあとの数を出す
            _list.ItemCheck += (s, e) => UpdateStatus(_list.CheckedItems.Count
                + (e.NewValue == CheckState.Checked ? 1 : 0) - (e.CurrentValue == CheckState.Checked ? 1 : 0));

            layout.Controls.Add(sectionLabel, 0, 0);
            layout.Controls.Add(_section, 1, 0);
            layout.SetColumnSpan(_section, 2);
            layout.Controls.Add(_list, 0, 1);
            layout.SetColumnSpan(_list, 3);
            layout.Controls.Add(_checkAll, 0, 2);
            layout.Controls.Add(_checkNone, 1, 2);
            layout.Controls.Add(_status, 0, 3);
            layout.SetColumnSpan(_status, 3);

            FlowLayoutPanel buttons = CreateButtons(() =>
            {
                if (_list.CheckedItems.Count > 0)
                {
                    return true;
                }
                MessageBox.Show(this, "登録するものにチェックを入れてください。", "確認", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            });
            buttons.TabIndex = 4;
            Controls.Add(layout);
            Controls.Add(buttons);
            Shown += (s, e) => StartLoading();
        }

        /// <summary>入れるセクション(空なら「タグなし」)</summary>
        public string SectionName => _section.Text.Trim();

        /// <summary>チェックの入ったもの(スタートメニューの並び順)</summary>
        public List<StartPin> SelectedPins => _list.CheckedIndices.Cast<int>().Select(i => _pins[i]).ToList();

        // 書き出しに数秒かかるので裏で読む(名前を調べるシェルの関数のため STA で)
        private void StartLoading()
        {
            var thread = new Thread(() =>
            {
                List<StartPin> pins = null;
                string error = null;
                try
                {
                    pins = _load();
                }
                catch (Exception ex) when (ex is ConfigException || ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException)
                {
                    error = ex.Message;
                }
                try
                {
                    BeginInvoke(new Action(() => ShowPins(pins, error)));
                }
                catch (InvalidOperationException)
                {
                    // 読んでいる間に閉じられた
                }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }

        private void ShowPins(List<StartPin> pins, string error)
        {
            if (error != null)
            {
                _status.Text = "読み込めませんでした。";
                MessageBox.Show(this, error, "読み込めませんでした", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (pins.Count == 0)
            {
                _status.Text = "ピン留めが見つかりませんでした。";
                return;
            }
            _pins = pins;
            _list.BeginUpdate();
            foreach (StartPin pin in pins)
            {
                bool registered = _registered.Contains(StartPins.Normalize(pin.Path));
                string note = registered ? "（登録済み）" : pin.IsMissing ? "（見つかりません）" : "";
                _list.Items.Add(pin.Name + note, !registered && !pin.IsMissing);
            }
            _list.EndUpdate();
            _checkAll.Enabled = true;
            _checkNone.Enabled = true;
            UpdateStatus(_list.CheckedItems.Count);
        }

        private void CheckAll(bool check)
        {
            for (int i = 0; i < _list.Items.Count; i++)
            {
                _list.SetItemChecked(i, check);
            }
        }

        private void UpdateStatus(int count)
        {
            _status.Text = $"ピン留め {_list.Items.Count} 件のうち {count} 件を登録します";
        }
    }
}
