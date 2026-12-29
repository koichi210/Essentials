using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StandardTemplate.Wpf;
using StandardTemplate.Wpf.Tests;

namespace Cheetos.Tests
{
    /// <summary>
    /// 数値欄を↑↓キーとマウスホイールで増減する共通部品(_Common/Wpf/WpfNumberStep.cs)と、Cheetosの各欄のテスト。
    /// </summary>
    [TestClass]
    public class NumberStepTests
    {
        [TestMethod]
        public void プレビュー画面の原点と角度は負の数まで増減できる()
        {
            StaRunner.Run(() =>
            {
                var window = new RotationPreview("5", "5", "5");
                AssertStepsThroughZero(window.textBox_OriginX);
                AssertStepsThroughZero(window.textBox_OriginY);
                AssertStepsThroughZero(window.textBox_angle);
            });
        }

        [TestMethod]
        public void Rotationタブの原点と角度は負の数まで増減できる_繰り返し数は1が下限のまま()
        {
            string dataDirectory = Path.Combine(Path.GetTempPath(), "CheetosNumberStepTests_" + Guid.NewGuid().ToString("N"));
            StaRunner.Run(() =>
            {
                var window = new MainWindow(dataDirectory);
                AssertStepsThroughZero(window.pr_BaseX);
                AssertStepsThroughZero(window.pr_BaseY);
                AssertStepsThroughZero(window.pr_Angle);

                window.cw_TextBox_Loop.Text = "1";
                Wheel(window.cw_TextBox_Loop, -120);
                Assert.AreEqual("1", window.cw_TextBox_Loop.Text);
                window.cw_TextBox_Loop.Text = "";
                Wheel(window.cw_TextBox_Loop, 120);
                Assert.AreEqual("1", window.cw_TextBox_Loop.Text);
            });
            if (Directory.Exists(dataDirectory)) Directory.Delete(dataDirectory, true);
        }

        [TestMethod]
        public void 残りの数値欄もホイールで増減できる()
        {
            string dataDirectory = Path.Combine(Path.GetTempPath(), "CheetosNumberStepTests_" + Guid.NewGuid().ToString("N"));
            StaRunner.Run(() =>
            {
                var window = new MainWindow(dataDirectory);
                foreach (TextBox box in new TextBox[] { window.cw_TextBox_Sleep, window.cw_TextBox_Watchdog, window.pt_BaseX, window.pt_BaseY,
                    window.pt_TargetX, window.pt_TargetY, window.do_WhiteLength, window.do_WhiteCoef,
                    window.pm_PitchStart, window.pm_PitchInterval, window.pm_PitchHeight, window.pm_PitchCount })
                {
                    box.Text = "10";
                    Wheel(box, 120);
                    Assert.AreEqual("11", box.Text, box.Name);
                }
            });
            if (Directory.Exists(dataDirectory)) Directory.Delete(dataDirectory, true);
        }

        [TestMethod]
        public void 素のTextBoxは範囲に収めて増減し小数も扱い読めない入力は書き換えない()
        {
            StaRunner.Run(() =>
            {
                var box = new TextBox();
                NumberStep.SetEnabled(box, true);
                NumberStep.SetMinimum(box, 1);
                NumberStep.SetMaximum(box, 20);

                foreach (var step in new[]
                {
                    new { Text = "12.5", Delta = 120, Expected = "13.5" }, new { Text = "19", Delta = 360, Expected = "20" },
                    new { Text = "2", Delta = -360, Expected = "1" }, new { Text = "", Delta = 120, Expected = "1" },
                    new { Text = "99", Delta = 120, Expected = "20" }, new { Text = "0", Delta = 120, Expected = "1" },
                    new { Text = "1:23.5", Delta = 120, Expected = "1:23.5" }, new { Text = "99999999999999999999999999999999", Delta = 120, Expected = "99999999999999999999999999999999" },
                })
                {
                    box.Text = step.Text;
                    Wheel(box, step.Delta);
                    Assert.AreEqual(step.Expected, box.Text, "元の値: " + step.Text);
                }

                NumberStep.SetStep(box, 8);
                box.Text = "2";
                Wheel(box, 120);
                Assert.AreEqual("10", box.Text, "Stepの分だけ増える");
            });
        }

        [TestMethod]
        public void SliderはSmallChangeずつ動き_連動する入力欄からもすぐ反映される()
        {
            StaRunner.Run(() =>
            {
                var slider = new Slider { Minimum = 0.1, Maximum = 5, SmallChange = 0.1, Value = 1 };
                NumberStep.SetEnabled(slider, true);
                for (int i = 0; i < 3; i++) Wheel(slider, 120);
                Assert.AreEqual(1.3, slider.Value, "誤差がたまらない");
                Wheel(slider, -120 * 100);
                Assert.AreEqual(0.1, slider.Value);

                var color = new Slider { Maximum = 255, Value = 128 };
                var box = new TextBox();
                box.SetBinding(TextBox.TextProperty, new Binding("Value") { Source = color });
                NumberStep.SetEnabled(box, true);
                Wheel(box, 120);
                Wheel(box, 120);
                Assert.AreEqual(130.0, color.Value);
                color.Value = 50;
                Assert.AreEqual("50", box.Text, "バインディングは外れない");
            });
        }

        [TestMethod]
        public void ComboBoxは選択を1つずつ動かし端で止まる()
        {
            StaRunner.Run(() =>
            {
                var combo = new ComboBox { ItemsSource = new[] { 1, 2, 4 }, SelectedIndex = 1 };
                NumberStep.SetEnabled(combo, true);
                Wheel(combo, 120);
                Assert.AreEqual(4, combo.SelectedItem);
                Wheel(combo, 120);
                Assert.AreEqual(4, combo.SelectedItem);
                Wheel(combo, -360);
                Assert.AreEqual(1, combo.SelectedItem);
            });
        }

        private static void AssertStepsThroughZero(TextBoxEx box)
        {
            box.Text = "0";
            Wheel(box, 120);
            Assert.AreEqual("1", box.Text, box.Name + " 奥へ回すと+1");
            Wheel(box, -120);
            Wheel(box, -120);
            Assert.AreEqual("-1", box.Text, box.Name + " 手前へ回すと-1");
            PressKey(box, Key.Down);
            Assert.AreEqual("-2", box.Text, box.Name + " ↓キー");
            PressKey(box, Key.Up);
            Assert.AreEqual("-1", box.Text, box.Name + " ↑キー");
            box.Text = "";
            Wheel(box, -120);
            Assert.AreEqual("0", box.Text, box.Name + " 空欄からは0");
        }

        private static void Wheel(UIElement box, int delta)
        {
            box.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, delta) { RoutedEvent = UIElement.PreviewMouseWheelEvent });
        }

        private static void PressKey(UIElement box, Key key)
        {
            // 画面に出さないウィンドウ(キーイベントを作るのに必要なだけ)
            using (HwndSource source = new HwndSource(new HwndSourceParameters("NumberStepTests") { WindowStyle = 0 }))
            {
                box.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = UIElement.PreviewKeyDownEvent });
            }
        }
    }
}
