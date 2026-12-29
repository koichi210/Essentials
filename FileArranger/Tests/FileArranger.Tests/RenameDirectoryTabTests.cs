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
    /// フォルダ名変更タブ(rd)のリネームのテスト。実際に一時フォルダを作り、ボタンを押したのと同じイベントを起こして確認する。
    /// </summary>
    [TestClass]
    public class RenameDirectoryTabTests
    {
        private const int _renameDestIdx = 1;

        private string tempDirectory;

        [TestInitialize]
        public void SetUp()
        {
            tempDirectory = Path.Combine(Path.GetTempPath(), "FileArrangerRenameDirectoryTabTests_" + Guid.NewGuid().ToString("N"));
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

        // 格納元の直下に1つだけフォルダを作ってリストアップし、[変更後]をdestNameにしてリネームを実行する
        private string[] RenameOnlyFolder(string srcName, string destName, bool restore = false)
        {
            string parent = Path.Combine(tempDirectory, "parent");
            Directory.CreateDirectory(Path.Combine(parent, srcName));

            StaRunner.Run(() =>
            {
                var window = new MainWindow(Path.Combine(tempDirectory, "data"));
                window.rd_comboBox_RenameDir.Text = parent;
                Click(window.rd_button_Listup_Target);
                window.rd_listView_Target.SelectAll();
                ((ListViewRow)window.rd_listView_Target.Items[0])[_renameDestIdx] = destName;

                Click(window.rd_button_RenameDir);
                if (restore)
                {
                    Click(window.rd_button_RenameDirRestore);
                }
            });

            return Directory.GetDirectories(parent).Select(Path.GetFileName).ToArray();
        }

        [TestMethod]
        public void 変更後が今と同じ名前なら何もしない()
        {
            // 以前は自分自身と重複したとみなして、連番付きの名前にリネームしていた
            CollectionAssert.AreEqual(new[] { "Folder01" }, RenameOnlyFolder("Folder01", "Folder01"));
        }

        [TestMethod]
        public void 大文字小文字だけ違う名前ならその名前に変える()
        {
            CollectionAssert.AreEqual(new[] { "FOLDER01" }, RenameOnlyFolder("folder01", "FOLDER01"));
        }

        [TestMethod]
        public void 大文字小文字だけ変えたリネームも復元できる()
        {
            CollectionAssert.AreEqual(new[] { "folder01" }, RenameOnlyFolder("folder01", "FOLDER01", true));
        }

        [TestMethod]
        public void 何も変わらないリネームを挟んでも_1回目の復元で前のリネームが元に戻る()
        {
            string parent = Path.Combine(tempDirectory, "parent");
            Directory.CreateDirectory(Path.Combine(parent, "Folder01"));

            StaRunner.Run(() =>
            {
                var window = new MainWindow(Path.Combine(tempDirectory, "data"));
                window.rd_comboBox_RenameDir.Text = parent;
                Click(window.rd_button_Listup_Target);

                // 1回目は名前を変える、2回目は同じ名前なので何も変わらない
                for (int i = 0; i < 2; i++)
                {
                    window.rd_listView_Target.SelectAll();
                    ((ListViewRow)window.rd_listView_Target.Items[0])[_renameDestIdx] = "Folder02";
                    Click(window.rd_button_RenameDir);
                }
                Assert.IsTrue(Directory.Exists(Path.Combine(parent, "Folder02")), "前提: 名前が変わっている");

                Click(window.rd_button_RenameDirRestore);
                Assert.IsTrue(Directory.Exists(Path.Combine(parent, "Folder01")), "1回目で元の名前に戻る");
            });
        }

        [TestMethod]
        public void 別の名前ならその名前に変える()
        {
            CollectionAssert.AreEqual(new[] { "Folder02" }, RenameOnlyFolder("Folder01", "Folder02"));
        }

        [TestMethod]
        public void 番号が見つからない行は番号もプレフィックスもサフィックスも付けない()
        {
            string parent = Path.Combine(tempDirectory, "parent");
            Directory.CreateDirectory(Path.Combine(parent, "a第3話"));
            Directory.CreateDirectory(Path.Combine(parent, "b番号なし"));

            StaRunner.Run(() =>
            {
                var window = new MainWindow(Path.Combine(tempDirectory, "data"));
                window.rd_comboBox_RenameDir.Text = parent;
                window.rd_textBox_AddTitlePreWord.Text = "第";
                window.rd_comboBox_AddTitlePostWord.Text = "巻";
                window.rd_comboBox_MergeWord.Text = "作品A";
                Click(window.rd_button_Listup_Target);
                window.rd_listView_Target.SelectAll();

                // 自動でも、手動(後方・検索長は空欄=名前全体)でも同じ
                foreach (bool manual in new[] { false, true })
                {
                    window.rd_checkBox_ManualSearchNumber.IsChecked = manual;
                    CollectionAssert.AreEqual(new[] { "作品A第03巻", "作品A" },
                        window.rd_listView_Target.Items.Cast<ListViewRow>().Select(row => row[_renameDestIdx]).ToArray(),
                        "手動: " + manual);
                }

                // 名前に数字があっても、手動で指定した範囲に無ければ見つからない扱い
                window.rd_textBox_SearchTitleLine.Text = "1";
                window.rd_textBox_SearchTitleLength.Text = "1";
                Assert.AreEqual("作品A", ((ListViewRow)window.rd_listView_Target.Items[0])[_renameDestIdx]);
            });
        }

        [TestMethod]
        public void 変更後が空の行はリネームせず格納元フォルダも動かさない()
        {
            CollectionAssert.AreEqual(new[] { "番号なし" }, RenameOnlyFolder("番号なし", ""));
            CollectionAssert.AreEqual(new[] { "parent" },
                Directory.GetDirectories(tempDirectory, "parent*").Select(Path.GetFileName).ToArray());
        }

        [TestMethod]
        public void 結合文字のプルダウンはスペース区切りのどれか1語でも含む候補を全部出す()
        {
            StaRunner.Run(() =>
            {
                var window = new MainWindow(Path.Combine(tempDirectory, "data"));
                window.rd_textBox_ExistItemDir.Text = @"D:\ref";
                window.rd_textBox_SplitWord3.Text = "_";
                window.ReferenceCandidateFolders = new[] { @"D:\ref\photo_01", @"D:\ref\music_02", @"D:\ref\graph_03", @"D:\ref\movie_04" };

                // OR: photo か MOVIE のどちらかを含むもの(全角スペース区切りも、大文字小文字の違いも可)
                window.rd_comboBox_MergeWord.Text = "photo　MOVIE";
                window.UpdateRenameComboBox();
                CollectionAssert.AreEqual(new object[] { "movie", "photo" }, window.rd_comboBox_MergeWord.Items.Cast<object>().ToArray());
                Assert.AreEqual("photo　MOVIE", window.rd_comboBox_MergeWord.Text, "入力中の文字は残す");

                // 1語ならその語を含むもの(ph → photo と graph)
                window.rd_comboBox_MergeWord.Text = "ph";
                window.UpdateRenameComboBox();
                CollectionAssert.AreEqual(new object[] { "graph", "photo" }, window.rd_comboBox_MergeWord.Items.Cast<object>().ToArray());

                // 空なら全部
                window.rd_comboBox_MergeWord.Text = "";
                window.UpdateRenameComboBox();
                Assert.AreEqual(4, window.rd_comboBox_MergeWord.Items.Count);
            });
        }
    }
}
