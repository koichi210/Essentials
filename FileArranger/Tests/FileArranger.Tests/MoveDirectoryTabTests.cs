using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls.Primitives;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StandardTemplate.Wpf.Tests;

namespace FileArranger.Tests
{
    /// <summary>
    /// フォルダ移動タブ(md)の削除のテスト。実際に一時フォルダを作り、ボタンを押したのと同じイベントを起こして確認する。
    /// </summary>
    [TestClass]
    public class MoveDirectoryTabTests
    {
        private string tempDirectory;

        [TestInitialize]
        public void SetUp()
        {
            tempDirectory = Path.Combine(Path.GetTempPath(), "FileArrangerMoveDirectoryTabTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDirectory);
        }

        [TestCleanup]
        public void TearDown()
        {
            try
            {
                if (Directory.Exists(tempDirectory)) Directory.Delete(tempDirectory, true);
            }
            catch (IOException)
            {
                // 後片付けの失敗はテストの成否に関係ないので黙って流す
            }
        }

        private static void Click(ButtonBase button)
        {
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        }

        [TestMethod]
        public void 親フォルダと子フォルダを両方選んで削除しても例外にならず両方消える()
        {
            string source = Path.Combine(tempDirectory, "source");
            string target = Path.Combine(tempDirectory, "target");
            Directory.CreateDirectory(Path.Combine(source, @"A\B"));
            Directory.CreateDirectory(target);
            File.WriteAllText(Path.Combine(source, @"A\a.txt"), "dummy");
            File.WriteAllText(Path.Combine(source, @"A\B\b.txt"), "dummy");
            File.WriteAllText(Path.Combine(source, @"keep.txt"), "dummy");

            StaRunner.Run(() =>
            {
                var window = new MainWindow(Path.Combine(tempDirectory, "data"));
                window.md_textBox_SourceDir.Text = source;
                window.md_comboBox_TargetDir.Text = target;
                Click(window.md_button_Listup);
                // 前提: 親(A)と子(A\B)が両方一覧に出ている
                Assert.AreEqual(2, window.md_listBox_Listup.Items.Count);

                window.md_listBox_Listup.SelectAll();
                window.ConfirmDelete = text => true;
                Click(window.md_button_Delete);

                Assert.IsFalse(Directory.Exists(Path.Combine(source, "A")));
                Assert.IsTrue(File.Exists(Path.Combine(source, "keep.txt")), "選んでいないものは消さない");
                Assert.AreEqual(0, window.md_listBox_Listup.Items.Count);
            });
        }

        [TestMethod]
        public void 削除は格納先フォルダが無くてもできて_格納先は作らない()
        {
            // 以前は、削除では使わない格納先を「作成しますか？」と先に聞き、断ると削除できなかった
            string source = Path.Combine(tempDirectory, "source");
            string target = Path.Combine(tempDirectory, "target_not_exist");
            Directory.CreateDirectory(Path.Combine(source, "A"));
            File.WriteAllText(Path.Combine(source, "A", "a.txt"), "dummy");

            StaRunner.Run(() =>
            {
                var window = new MainWindow(Path.Combine(tempDirectory, "data"));
                window.md_textBox_SourceDir.Text = source;
                window.md_comboBox_TargetDir.Text = target;
                Click(window.md_button_Listup);
                window.md_listBox_Listup.SelectAll();
                window.ConfirmDelete = text => true;
                Click(window.md_button_Delete);

                Assert.IsFalse(Directory.Exists(Path.Combine(source, "A")), "削除できる");
                Assert.IsFalse(Directory.Exists(target), "格納先は作らない");
            });
        }

        [TestMethod]
        public void 削除は確認を出し_いいえなら消さない()
        {
            string source = Path.Combine(tempDirectory, "source");
            string target = Path.Combine(tempDirectory, "target");
            Directory.CreateDirectory(Path.Combine(source, "A"));
            Directory.CreateDirectory(target);
            File.WriteAllText(Path.Combine(source, @"A\a.txt"), "dummy");

            StaRunner.Run(() =>
            {
                var window = new MainWindow(Path.Combine(tempDirectory, "data"));
                window.md_textBox_SourceDir.Text = source;
                window.md_comboBox_TargetDir.Text = target;
                Click(window.md_button_Listup);
                window.md_listBox_Listup.SelectAll();

                string asked = null;
                window.ConfirmDelete = text => { asked = text; return false; };
                Click(window.md_button_Delete);

                Assert.IsNotNull(asked, "削除前に確認を出す");
                StringAssert.Contains(asked, "1個のフォルダを中身ごと削除します");
                Assert.IsTrue(File.Exists(Path.Combine(source, @"A\a.txt")), "いいえなら消さない");
            });
        }

        [TestMethod]
        public void リストアップ後に格納元の欄を書き換えても_リストアップしたフォルダの中を操作する()
        {
            // 以前は操作時の欄の値＋前の一覧の名前で操作していたため、別のフォルダの同名フォルダを消していた
            string source = Path.Combine(tempDirectory, "source");
            string other = Path.Combine(tempDirectory, "other");
            string target = Path.Combine(tempDirectory, "target");
            Directory.CreateDirectory(Path.Combine(source, "A"));
            Directory.CreateDirectory(Path.Combine(other, "A"));
            Directory.CreateDirectory(target);
            File.WriteAllText(Path.Combine(source, @"A\a.txt"), "dummy");
            File.WriteAllText(Path.Combine(other, @"A\a.txt"), "dummy");

            StaRunner.Run(() =>
            {
                var window = new MainWindow(Path.Combine(tempDirectory, "data"));
                window.md_textBox_SourceDir.Text = source;
                window.md_comboBox_TargetDir.Text = target;
                Click(window.md_button_Listup);
                window.md_listBox_Listup.SelectAll();

                window.md_textBox_SourceDir.Text = other;
                window.ConfirmDelete = text => true;
                Click(window.md_button_Delete);

                Assert.IsFalse(Directory.Exists(Path.Combine(source, "A")), "一覧に出ていたフォルダを消す");
                Assert.IsTrue(Directory.Exists(Path.Combine(other, "A")), "書き換えた欄のフォルダには触らない");
            });
        }

        private static string[] ListedNames(MainWindow window)
        {
            return window.md_listBox_Listup.Items.Cast<object>().Select(item => item.ToString()).ToArray();
        }

        [TestMethod]
        public void リストアップはファイルがあるフォルダだけで_空のフォルダは出さない()
        {
            string source = Path.Combine(tempDirectory, "source");
            Directory.CreateDirectory(Path.Combine(source, @"Src\hoge\fuga"));
            Directory.CreateDirectory(Path.Combine(source, @"Empty\Child"));
            File.WriteAllText(Path.Combine(source, @"Src\hoge\fuga\a.txt"), "dummy");
            File.WriteAllText(Path.Combine(source, @"root.txt"), "dummy");

            StaRunner.Run(() =>
            {
                var window = new MainWindow(Path.Combine(tempDirectory, "data"));
                window.md_textBox_SourceDir.Text = source;
                Click(window.md_button_Listup);

                CollectionAssert.AreEqual(new[] { @"Src\hoge\fuga" }, ListedNames(window));
                Assert.AreEqual("0 / 1 選択中", window.md_label_TotalNum.Text);
            });
        }

        [TestMethod]
        public void 最下層からN番目を変えると上の階層を表示し_格納元直下より上には行かない()
        {
            string source = Path.Combine(tempDirectory, "source");
            Directory.CreateDirectory(Path.Combine(source, @"Src\hoge\fuga"));
            Directory.CreateDirectory(Path.Combine(source, @"Src\hoge\piyo"));
            File.WriteAllText(Path.Combine(source, @"Src\hoge\fuga\a.txt"), "dummy");
            File.WriteAllText(Path.Combine(source, @"Src\hoge\piyo\b.txt"), "dummy");

            StaRunner.Run(() =>
            {
                var window = new MainWindow(Path.Combine(tempDirectory, "data"));
                window.md_textBox_SourceDir.Text = source;
                Click(window.md_button_Listup);
                CollectionAssert.AreEqual(new[] { @"Src\hoge\fuga", @"Src\hoge\piyo" }, ListedNames(window));

                window.md_textBox_LevelFromBottom.Text = "1";
                CollectionAssert.AreEqual(new[] { @"Src\hoge" }, ListedNames(window), "同じ親はまとめて1つ");

                window.md_textBox_LevelFromBottom.Text = "5";
                CollectionAssert.AreEqual(new[] { "Src" }, ListedNames(window));

                window.md_textBox_LevelFromBottom.Text = "abc";
                CollectionAssert.AreEqual(new[] { "Src" }, ListedNames(window), "数字でなければ表示を変えない");

                window.md_textBox_LevelFromBottom.Text = "0";
                CollectionAssert.AreEqual(new[] { @"Src\hoge\fuga", @"Src\hoge\piyo" }, ListedNames(window));
            });
        }

        [TestMethod]
        public void 番号検索の後方と検索長もマウスホイールで増減できる()
        {
            StaRunner.Run(() =>
            {
                var window = new MainWindow(Path.Combine(tempDirectory, "data"));
                foreach (var box in new[] { window.rd_textBox_SearchTitleLine, window.rd_textBox_SearchTitleLength,
                    window.pf_textBox_SearchTitleLine, window.pf_textBox_SearchTitleLength })
                {
                    box.Text = "3";
                    box.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, 120)
                    {
                        RoutedEvent = UIElement.PreviewMouseWheelEvent
                    });
                    Assert.AreEqual("4", box.Text, box.Name);
                }
            });
        }

        [TestMethod]
        public void 表示階層はマウスホイールでも増減し0より小さくならない()
        {
            StaRunner.Run(() =>
            {
                var window = new MainWindow(Path.Combine(tempDirectory, "data"));
                var box = window.md_textBox_LevelFromBottom;
                box.Text = "0";

                foreach (var step in new[] { new { Delta = 120, Expected = "1" }, new { Delta = 120, Expected = "2" },
                    new { Delta = -120, Expected = "1" }, new { Delta = -120, Expected = "0" }, new { Delta = -120, Expected = "0" } })
                {
                    box.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, step.Delta)
                    {
                        RoutedEvent = UIElement.PreviewMouseWheelEvent
                    });
                    Assert.AreEqual(step.Expected, box.Text);
                }
            });
        }

        [TestMethod]
        public void 上キーと下キーでNを増減し_0より下にはしない()
        {
            StaRunner.Run(() =>
            {
                var window = new MainWindow(Path.Combine(tempDirectory, "data"));
                var box = window.md_textBox_LevelFromBottom;
                Assert.AreEqual("0", box.Text, "初期値は0");

                PressKey(box, System.Windows.Input.Key.Up);
                PressKey(box, System.Windows.Input.Key.Up);
                Assert.AreEqual("2", box.Text);
                PressKey(box, System.Windows.Input.Key.Down);
                PressKey(box, System.Windows.Input.Key.Down);
                PressKey(box, System.Windows.Input.Key.Down);
                Assert.AreEqual("0", box.Text);
            });
        }

        [TestMethod]
        public void 移動したフォルダとその中だけが一覧から消え_ほかは残る()
        {
            string source = Path.Combine(tempDirectory, "source");
            string target = Path.Combine(tempDirectory, "target");
            Directory.CreateDirectory(Path.Combine(source, @"A\Sub"));
            Directory.CreateDirectory(Path.Combine(source, "AB"));
            Directory.CreateDirectory(target);
            File.WriteAllText(Path.Combine(source, @"A\a.txt"), "dummy");
            File.WriteAllText(Path.Combine(source, @"A\Sub\s.txt"), "dummy");
            File.WriteAllText(Path.Combine(source, @"AB\b.txt"), "dummy");

            StaRunner.Run(() =>
            {
                var window = new MainWindow(Path.Combine(tempDirectory, "data"));
                window.md_textBox_SourceDir.Text = source;
                window.md_comboBox_TargetDir.Text = target;
                Click(window.md_button_Listup);
                CollectionAssert.AreEquivalent(new[] { "A", @"A\Sub", "AB" }, ListedNames(window));

                window.md_listBox_Listup.SelectedItems.Add("A");
                Click(window.md_button_MoveSubDir);

                Assert.IsTrue(File.Exists(Path.Combine(target, @"A\Sub\s.txt")));
                CollectionAssert.AreEqual(new[] { "AB" }, ListedNames(window));
                Assert.AreEqual("0 / 1 選択中", window.md_label_TotalNum.Text);
            });
        }

        private static void PressKey(UIElement target, System.Windows.Input.Key key)
        {
            var source = new System.Windows.Interop.HwndSource(0, 0, 0, 0, 0, "test", IntPtr.Zero);
            try
            {
                var args = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, source, 0, key)
                {
                    RoutedEvent = UIElement.PreviewKeyDownEvent
                };
                target.RaiseEvent(args);
            }
            finally
            {
                source.Dispose();
            }
        }

        [TestMethod]
        public void N番目で表示した階層のフォルダをサブディレクトリ移動で格納先へ移す()
        {
            string source = Path.Combine(tempDirectory, "source");
            string target = Path.Combine(tempDirectory, "target");
            Directory.CreateDirectory(Path.Combine(source, @"Src\hoge\fuga"));
            Directory.CreateDirectory(target);
            File.WriteAllText(Path.Combine(source, @"Src\hoge\fuga\a.txt"), "dummy");

            StaRunner.Run(() =>
            {
                var window = new MainWindow(Path.Combine(tempDirectory, "data"));
                window.md_textBox_SourceDir.Text = source;
                window.md_comboBox_TargetDir.Text = target;
                Click(window.md_button_Listup);
                window.md_textBox_LevelFromBottom.Text = "1";
                window.md_listBox_Listup.SelectAll();
                Click(window.md_button_MoveSubDir);

                Assert.IsTrue(File.Exists(Path.Combine(target, @"hoge\fuga\a.txt")), "表示していた hoge ごと移動する");
                Assert.IsTrue(Directory.Exists(Path.Combine(source, "Src")), "表示より上の階層は残る");
                Assert.AreEqual(0, window.md_listBox_Listup.Items.Count, "移動後に空になったフォルダは一覧に残らない");
            });
        }
    }
}
