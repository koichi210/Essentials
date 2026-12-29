using System;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StandardTemplate.Wpf;
using StandardTemplate.Wpf.Tests;

namespace Cheetos.Tests
{
    /// <summary>
    /// 原点X・原点Y・角度(Rotationタブとプレビュー画面)と繰り返し数を、↑↓キーとマウスホイールで増減するテスト。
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
