using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Windows.Forms;

namespace LightLauncher
{
    /// <summary>
    /// 出し入れのショートカットキーを変えるダイアログ。入れる欄で使いたいキーをそのまま押してもらう(Ctrl・Alt・Shift・Win のどれかと、ほかのキー1つ)。
    /// OK で apply を呼び、ほかのアプリが使っていて登録できなかったら、その理由を出して閉じない。
    /// </summary>
    internal sealed class HotkeyDialog : SmallDialog
    {
        private readonly HotkeyBox _box;
        private readonly Label _status;

        /// <param name="current">いまのショートカットキー(空なら使っていない)</param>
        /// <param name="apply">新しいショートカットキーを登録してみる。できたら null、できなかったら理由</param>
        public HotkeyDialog(string current, Func<string, string> apply) : base("ショートカットキーの変更")
        {
            ClientSize = new Size(440, 160);
            var prompt = new Label
            {
                Text = "使いたいキーを、下の欄でそのまま押してください。\nCtrl・Alt・Shift・Win のどれかと、ほかのキー1つ（例: Ctrl+Alt+Space）",
                Dock = DockStyle.Top,
                AutoSize = false,
                Height = 44,
                TabIndex = 0,
            };
            _box = new HotkeyBox { Dock = DockStyle.Top, HotkeyText = current ?? "", TabIndex = 1 };
            _status = new Label { Dock = DockStyle.Top, AutoSize = false, Height = 40, ForeColor = Color.DimGray, Padding = new Padding(0, 6, 0, 0), TabIndex = 2 };
            _box.Changed += UpdateStatus;

            var clear = new Button { Text = "使わない", Width = 88, Height = 28, Margin = new Padding(0, 0, 8, 0) };
            var reset = new Button { Text = "既定に戻す", Width = 96, Height = 28, Margin = new Padding(0, 0, 24, 0) };
            clear.Click += (s, e) =>
            {
                _box.HotkeyText = "";
                _box.Focus();
            };
            reset.Click += (s, e) =>
            {
                _box.HotkeyText = LocalSettings.DefaultHotkey;
                _box.Focus();
            };
            FlowLayoutPanel buttons = CreateButtons(() =>
            {
                string text = _box.HotkeyText;
                if (text.Length > 0 && !LauncherForm.TryParseHotkey(text, out _, out _))
                {
                    MessageBox.Show(this, "Ctrl・Alt・Shift・Win のどれかと、ほかのキー1つを押してください。", "確認", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return false;
                }
                string error = apply(text);
                if (error == null)
                {
                    Result = text;
                    return true;
                }
                MessageBox.Show(this, error, "使えませんでした", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                _box.Focus();
                return false;
            });
            // 右から キャンセル・OK・既定に戻す・使わない の順に並ぶ(見た目は左から 使わない・既定に戻す・OK・キャンセル)
            buttons.Controls.Add(reset);
            buttons.Controls.Add(clear);
            clear.TabIndex = 0;
            reset.TabIndex = 1;
            buttons.Controls[1].TabIndex = 2;
            buttons.Controls[0].TabIndex = 3;
            buttons.TabIndex = 3;

            Controls.Add(buttons);
            Controls.Add(_status);
            Controls.Add(_box);
            Controls.Add(prompt);
            UpdateStatus();
            Shown += (s, e) => _box.Focus();
        }

        /// <summary>OK で決まったショートカットキー(空なら使わない)</summary>
        public string Result { get; private set; }

        private void UpdateStatus()
        {
            string text = _box.HotkeyText;
            if (text.Length == 0)
            {
                _status.Text = "ショートカットキーを使いません（ジェスチャーかトレイのアイコンで出します）。";
            }
            else if (!LauncherForm.TryParseHotkey(text, out _, out _))
            {
                _status.Text = "あとキーを1つ押してください（Ctrl・Alt・Shift・Win だけでは使えません）。";
            }
            else
            {
                _status.Text = "OK を押すと、すぐにこのキーで出し入れできるようになります。";
            }
        }

        /// <summary>
        /// 押されたキーを「Ctrl+Alt+Space」の書き方にする(LauncherForm.TryParseHotkey で読める形)。
        /// 修飾キーだけのときは末尾が「+」の途中の形を返す。修飾キーも無いときは空。
        /// </summary>
        public static string Format(Keys keyData, bool win)
        {
            var parts = new List<string>();
            if ((keyData & Keys.Control) != 0)
            {
                parts.Add("Ctrl");
            }
            if ((keyData & Keys.Alt) != 0)
            {
                parts.Add("Alt");
            }
            if ((keyData & Keys.Shift) != 0)
            {
                parts.Add("Shift");
            }
            if (win)
            {
                parts.Add("Win");
            }
            Keys key = keyData & Keys.KeyCode;
            bool modifierOnly = key == Keys.None || key == Keys.ControlKey || key == Keys.ShiftKey || key == Keys.Menu
                || key == Keys.LWin || key == Keys.RWin || key == Keys.LControlKey || key == Keys.RControlKey
                || key == Keys.LShiftKey || key == Keys.RShiftKey || key == Keys.LMenu || key == Keys.RMenu;
            if (parts.Count == 0)
            {
                return "";
            }
            return string.Join("+", parts) + "+" + (modifierOnly ? "" : key >= Keys.D0 && key <= Keys.D9 ? ((char)key).ToString() : key.ToString());
        }

        /// <summary>押したキーをそのまま受け取る欄(文字は打たせない。Alt+Space でシステムメニューも出さない)</summary>
        internal sealed class HotkeyBox : TextBox
        {
            private string _hotkey = "";

            public HotkeyBox()
            {
                ReadOnly = true;
                BackColor = SystemColors.Window;
                TextAlign = HorizontalAlignment.Center;
                Font = new Font("Yu Gothic UI", 12F);
                ShortcutsEnabled = false;
            }

            public event Action Changed;

            /// <summary>空のときに見せる文字</summary>
            [Browsable(false)]
            [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
            public string EmptyText { get; set; } = "（使わない）";

            [Browsable(false)]
            [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
            public string HotkeyText
            {
                get => _hotkey;
                set
                {
                    _hotkey = value ?? "";
                    Text = _hotkey.Length == 0 ? EmptyText : _hotkey;
                    Select(0, 0);
                    Changed?.Invoke();
                }
            }

            protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
            {
                bool win = (Native.GetKeyState(Native.VK_LWIN) & 0x8000) != 0 || (Native.GetKeyState(Native.VK_RWIN) & 0x8000) != 0;
                bool hasModifier = (keyData & (Keys.Control | Keys.Alt | Keys.Shift)) != 0 || win;
                // 修飾キーなしの Tab・Enter・Esc はふつうに(移動・OK・キャンセル)
                if (!hasModifier && (keyData == Keys.Tab || keyData == Keys.Enter || keyData == Keys.Escape))
                {
                    return base.ProcessCmdKey(ref msg, keyData);
                }
                string text = Format(keyData, win);
                if (text.EndsWith("+", StringComparison.Ordinal))
                {
                    // 修飾キーだけの間は途中の形を見せるだけ(決まるのはほかのキーを押したとき)
                    Text = text;
                }
                else if (text.Length > 0)
                {
                    HotkeyText = text;
                }
                return true;
            }

            protected override void OnGotFocus(EventArgs e)
            {
                base.OnGotFocus(e);
                // 読み取り専用の欄は入ったときに全部選ばれるので、選ばない(押したキーがそのまま出るだけの欄に見せる)
                BeginInvoke(new Action(() => Select(0, 0)));
            }

            protected override void OnKeyUp(KeyEventArgs e)
            {
                base.OnKeyUp(e);
                // 修飾キーだけ押して離したら、途中の形を消して、決まっているショートカットキーの表示に戻す
                if (Text.EndsWith("+", StringComparison.Ordinal) && Control.ModifierKeys == Keys.None)
                {
                    HotkeyText = _hotkey;
                }
            }
        }
    }
}
