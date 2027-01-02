using System;
using System.Windows.Controls;
using StandardTemplate.Wpf.Tests;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FileArranger.Tests
{
    /// <summary>
    /// Logic（Form1.cs から切り出した純粋ロジック）のテスト。
    /// 抽出前と挙動が変わっていないことを、抽出後のコードに対して確認する。
    /// </summary>
    [TestClass]
    public class LogicTests
    {
        // ------------------------------------------------------------------
        // GetPaddingDigits / ToPaddedNumberString
        // ------------------------------------------------------------------

        [TestMethod]
        public void GetPaddingDigits_1桁でも2桁ゼロ埋めにする()
        {
            Assert.AreEqual(2, Logic.GetPaddingDigits(5));
        }

        [TestMethod]
        public void GetPaddingDigits_2桁ちょうどでも2桁のまま()
        {
            Assert.AreEqual(2, Logic.GetPaddingDigits(42));
        }

        [TestMethod]
        public void GetPaddingDigits_3桁以上ならパディング不要()
        {
            Assert.AreEqual(0, Logic.GetPaddingDigits(100));
        }

        [TestMethod]
        public void GetPaddingDigits_isZeroDigitForZeroがtrueで値が0ならパディング0()
        {
            Assert.AreEqual(0, Logic.GetPaddingDigits(0, true));
        }

        [TestMethod]
        public void GetPaddingDigits_isZeroDigitForZeroがfalseなら0でも2桁扱い()
        {
            Assert.AreEqual(2, Logic.GetPaddingDigits(0, false));
        }

        [TestMethod]
        public void ToPaddedNumberString_加算数を足してゼロ埋めした文字列になる()
        {
            Assert.AreEqual("07", Logic.ToPaddedNumberString(5, 2));
        }

        [TestMethod]
        public void ToPaddedNumberString_加算数省略時は0扱い()
        {
            Assert.AreEqual("05", Logic.ToPaddedNumberString(5));
        }

        [TestMethod]
        public void ToPaddedNumberString_3桁以上になったらゼロ埋めしない()
        {
            Assert.AreEqual("150", Logic.ToPaddedNumberString(100, 50));
        }

        // ------------------------------------------------------------------
        // ReplaceRearNumber
        // ------------------------------------------------------------------

        [TestMethod]
        public void ReplaceRearNumber_2桁の番号を付け替える()
        {
            Assert.AreEqual("Folder06", Logic.ReplaceRearNumber("Folder05", 5, 1));
        }

        [TestMethod]
        public void ReplaceRearNumber_3桁以上の番号も外してから付け替える()
        {
            // 以前は番号を外さずに付け足していた(Folder123→Folder123124)
            Assert.AreEqual("Folder124", Logic.ReplaceRearNumber("Folder123", 123, 1));
            Assert.AreEqual("Folder100", Logic.ReplaceRearNumber("Folder99", 99, 1));
        }

        // ------------------------------------------------------------------
        // RemoveAfterLastWord
        // ------------------------------------------------------------------

        [TestMethod]
        public void RemoveAfterLastWord_後ろから探して最初に見つかった文字を残して後ろを消す()
        {
            Assert.AreEqual("ほげのほげ", Logic.RemoveAfterLastWord("ほげのほげぞうです", "げ"));
            Assert.AreEqual("ほげのほげ", Logic.RemoveAfterLastWord("ほげのほげぞうです", "ほげ"));
        }

        [TestMethod]
        public void RemoveAfterLastWord_指定文字が空か見つからないか後ろに何も無いならそのまま()
        {
            Assert.AreEqual("ほげ", Logic.RemoveAfterLastWord("ほげ", ""));
            Assert.AreEqual("ほげ", Logic.RemoveAfterLastWord("ほげ", "ぞ"));
            Assert.AreEqual("ほげ", Logic.RemoveAfterLastWord("ほげ", "げ"));
        }

        [TestMethod]
        public void RemoveAfterLastWord_フォルダ名の末尾に付けられない空白とピリオドは残さない()
        {
            Assert.AreEqual("作品A", Logic.RemoveAfterLastWord("作品A 第05巻", " "));
            Assert.AreEqual("作品A", Logic.RemoveAfterLastWord("作品A.第05巻", "."));
            Assert.AreEqual(".05", Logic.RemoveAfterLastWord(".05", "."));
        }

        // ------------------------------------------------------------------
        // GetFolderNamesUnder / FindFolderName
        // ------------------------------------------------------------------

        [TestMethod]
        public void GetFolderNamesUnder_親フォルダを取り除いて重複なく昇順に並べる()
        {
            CollectionAssert.AreEqual(new[] { "apple 01", "banana 01" },
                Logic.GetFolderNamesUnder(new[] { @"D:\ref\banana 01", @"D:\ref\apple 01", @"D:\ref\banana 01", "" }, @"D:\ref"));
        }

        [TestMethod]
        public void GetFolderNamesUnder_一覧がnullなら空()
        {
            Assert.AreEqual(0, Logic.GetFolderNamesUnder(null, @"D:\ref").Count);
        }

        [TestMethod]
        public void FindFolderName_区切り文字より前が部分一致する最初の候補を返す()
        {
            var names = new[] { "apple_01", "banana_05" };
            Assert.AreEqual("banana_05", Logic.FindFolderName(names, "banana_new.jpg", "_", true));
            Assert.AreEqual("", Logic.FindFolderName(names, "cherry_1.jpg", "_", true));
        }

        // ------------------------------------------------------------------
        // GetPartitionDestName
        // ------------------------------------------------------------------

        [TestMethod]
        public void GetPartitionDestName_番号を自動で増やすがオフなら移動前名称のまま()
        {
            Assert.AreEqual("Folder05", Logic.GetPartitionDestName("Folder05", "Folder06", true));
        }

        [TestMethod]
        public void GetPartitionDestName_オフなら番号を付け替えた名前()
        {
            Assert.AreEqual("Folder06", Logic.GetPartitionDestName("Folder05", "Folder06", false));
        }

        [TestMethod]
        public void GetPartitionDestName_移動前名称が無ければオンでも番号を付け替えた名前()
        {
            Assert.AreEqual("New01", Logic.GetPartitionDestName("", "New01", true));
            Assert.AreEqual("New01", Logic.GetPartitionDestName(null, "New01", true));
        }

        [TestMethod]
        public void ReplaceRearNumber_末尾に数字が無ければ名前を削らずに付け足す()
        {
            // 以前は名前の末尾2文字を削っていた(Folder→Fold01)
            Assert.AreEqual("Folder01", Logic.ReplaceRearNumber("Folder", 0, 1));
            Assert.AreEqual("Folder06", Logic.ReplaceRearNumber("Folder5", 5, 1));
        }

        [TestMethod]
        public void ReplaceRearNumber_番号より前の数字は残す()
        {
            // 番号の検索範囲を末尾2文字にしていた時など、番号の桁数を超えた数字は外さない(従来と同じ)
            Assert.AreEqual("Folder12346", Logic.ReplaceRearNumber("Folder12345", 45, 1));
            Assert.AreEqual("Folder006", Logic.ReplaceRearNumber("Folder005", 5, 1));
        }

        // ------------------------------------------------------------------
        // ChangeWide2Narrow
        // ------------------------------------------------------------------

        [TestMethod]
        public void ChangeWide2Narrow_全角数字を半角にする()
        {
            Assert.AreEqual("123", Logic.ChangeWide2Narrow("１２３"));
        }

        [TestMethod]
        public void ChangeWide2Narrow_全角英字を半角にする()
        {
            Assert.AreEqual("ABCabc", Logic.ChangeWide2Narrow("ＡＢＣａｂｃ"));
        }

        [TestMethod]
        public void ChangeWide2Narrow_全角スペースを半角にする()
        {
            Assert.AreEqual("a b", Logic.ChangeWide2Narrow("a　b"));
        }

        [TestMethod]
        public void ChangeWide2Narrow_日本語や記号は変換しない()
        {
            Assert.AreEqual("あいう123", Logic.ChangeWide2Narrow("あいう１２３"));
        }

        [TestMethod]
        public void ChangeWide2Narrow_変換対象が無ければそのまま()
        {
            Assert.AreEqual("abc123", Logic.ChangeWide2Narrow("abc123"));
        }

        // ------------------------------------------------------------------
        // GetAddCount
        // ------------------------------------------------------------------

        // WPFのListView(項目はListViewRow)を作る。WPFのコントロールはSTAスレッドでしか作れないので、
        // テスト本体はStaRunner.Runの中で実行する
        private static ListView NewListViewWithItems(params string[] texts)
        {
            var lv = new ListView { SelectionMode = SelectionMode.Extended };
            foreach (string t in texts)
            {
                lv.Items.Add(new ListViewRow(t));
            }
            return lv;
        }

        private static void Select(ListView lv, int index)
        {
            lv.SelectedItems.Add(lv.Items[index]);
        }

        [TestMethod]
        public void GetAddCount_一致する選択項目の数を返す()
        {
            StaRunner.Run(() =>
            {
                ListView lv = NewListViewWithItems("photo_1.jpg", "photo_2.jpg", "other.jpg");
                Select(lv, 0);
                Select(lv, 1);
                Select(lv, 2);

                int count = Logic.GetAddCount(lv, "photo_3.jpg", "_");

                Assert.AreEqual(2, count, "\"photo\" で始まる2件が一致するはず");
            });
        }

        [TestMethod]
        public void GetAddCount_一致が無ければ新規追加の初期値1になる()
        {
            StaRunner.Run(() =>
            {
                ListView lv = NewListViewWithItems("other.jpg");
                Select(lv, 0);

                int count = Logic.GetAddCount(lv, "photo_1.jpg", "_");

                Assert.AreEqual(1, count);
            });
        }

        [TestMethod]
        public void GetAddCount_選択していない項目は数えない()
        {
            StaRunner.Run(() =>
            {
                ListView lv = NewListViewWithItems("photo_1.jpg", "photo_2.jpg");
                Select(lv, 0);
                // photo_2.jpg は選択していない

                int count = Logic.GetAddCount(lv, "photo_3.jpg", "_");

                Assert.AreEqual(1, count);
            });
        }

        [TestMethod]
        public void GetAddCount_Reverse指定で末尾の区切りから探す()
        {
            StaRunner.Run(() =>
            {
                ListView lv = NewListViewWithItems("a_b_photo", "x_y_photo");
                Select(lv, 0);
                Select(lv, 1);

                int count = Logic.GetAddCount(lv, "a_b_photo_new", "_", true);

                Assert.AreEqual(1, count, "末尾の区切りより前(a_b)が一致するのは1件目だけ");
            });
        }

        // ------------------------------------------------------------------
        // DeleteDuplicate
        // ------------------------------------------------------------------

        [TestMethod]
        public void DeleteDuplicate_既存の一覧に含まれるものを取り除く()
        {
            string[] legacy = { "apple_folder", "banana_folder" };
            string[] added = { "apple", "cherry" };

            Logic.DeleteDuplicate(legacy, ref added, "_");

            CollectionAssert.AreEqual(new[] { "cherry" }, added, "apple は既存に含まれるので除外される");
        }

        [TestMethod]
        public void DeleteDuplicate_重複が無ければそのまま()
        {
            string[] legacy = { "apple_folder" };
            string[] added = { "cherry", "durian" };

            Logic.DeleteDuplicate(legacy, ref added, "_");

            CollectionAssert.AreEqual(new[] { "cherry", "durian" }, added);
        }

        [TestMethod]
        public void DeleteDuplicate_Delimiter引数は結果に影響しない()
        {
            // 元の実装で Delimiter 引数が使われていない挙動をそのまま引き継いでいる。
            string[] legacy = { "apple_folder" };
            string[] added1 = { "apple", "cherry" };
            string[] added2 = { "apple", "cherry" };

            Logic.DeleteDuplicate(legacy, ref added1, "_");
            Logic.DeleteDuplicate(legacy, ref added2, "###まったく違う区切り###");

            CollectionAssert.AreEqual(added1, added2);
        }

        [TestMethod]
        public void DeleteDuplicate_全部重複していれば空配列になる()
        {
            string[] legacy = { "apple_folder", "cherry_folder" };
            string[] added = { "apple", "cherry" };

            Logic.DeleteDuplicate(legacy, ref added, "_");

            Assert.AreEqual(0, added.Length);
        }

        [TestMethod]
        public void DeleteDuplicate_追加リストが空なら空配列のまま()
        {
            string[] legacy = { "apple_folder" };
            string[] added = new string[0];

            Logic.DeleteDuplicate(legacy, ref added, "_");

            Assert.AreEqual(0, added.Length);
        }

        [TestMethod]
        public void DeleteDuplicate_既存リストが空なら何も除外されない()
        {
            string[] legacy = new string[0];
            string[] added = { "apple", "cherry" };

            Logic.DeleteDuplicate(legacy, ref added, "_");

            CollectionAssert.AreEqual(new[] { "apple", "cherry" }, added);
        }

        [TestMethod]
        public void GetAddCount_名前の一覧を渡す版もListView版と同じ数え方をする()
        {
            string[] names = { "photo_1.jpg", "photo_2.jpg", "other.jpg" };

            Assert.AreEqual(2, Logic.GetAddCount(names, "photo_3.jpg", "_"));
            Assert.AreEqual(1, Logic.GetAddCount(names, "movie_1.mp4", "_"), "一致が無ければ初期値1");
            Assert.AreEqual(1, Logic.GetAddCount(new[] { "a_b_photo", "x_y_photo" }, "a_b_photo_new", "_", true));
        }

        [TestMethod]
        public void ExtractRearNumberString_後方の数字の塊だけを取り出す()
        {
            Assert.AreEqual("03", Logic.ExtractRearNumberString("hogehoge02のまるまるの03です"));
            Assert.AreEqual("103", Logic.ExtractRearNumberString("hogehogeのまるまるの103です"));
            Assert.AreEqual("04", Logic.ExtractRearNumberString("hogehoge02のまるまるの04"));
            Assert.AreEqual("02", Logic.ExtractRearNumberString("hogehoge02のまるまるです"));
            Assert.AreEqual("01", Logic.ExtractRearNumberString("01のまるまるです"));
            Assert.AreEqual("0203", Logic.ExtractRearNumberString("hogehogeのまるまるの0203です"));
            Assert.AreEqual("05", Logic.ExtractRearNumberString("hogehogeのまるまる02の05です"));
        }

        [TestMethod]
        public void ExtractRearNumber_後方の数字の塊を数値で返す_数字なしは既定値()
        {
            Assert.AreEqual(5L, Logic.ExtractRearNumber("hogehogeのまるまる02の05です", 0));
            Assert.AreEqual(12L, Logic.ExtractRearNumber("第１２話", 0));
            Assert.AreEqual(3L, Logic.ExtractRearNumber("作品_03", 0));
            Assert.AreEqual(0L, Logic.ExtractRearNumber("数字なし", 0));
            Assert.AreEqual(0L, Logic.ExtractRearNumber(null, 0));
        }

        [TestMethod]
        public void ExtractRearNumberString_全角数字や1桁や数字なしの扱い()
        {
            Assert.AreEqual("12", Logic.ExtractRearNumberString("第１２話"));
            Assert.AreEqual("05", Logic.ExtractRearNumberString("巻5"));
            Assert.AreEqual("", Logic.ExtractRearNumberString("数字なし"), "勝手に01を入れない");
        }

        [TestMethod]
        public void BuildRenameDestName_番号が無ければ結合文字だけにする()
        {
            Assert.AreEqual("作品A_第03話", Logic.BuildRenameDestName("作品A_", "第", "03", "話"));
            Assert.AreEqual("作品A_", Logic.BuildRenameDestName("作品A_", "第", "", "話"));
            Assert.AreEqual("", Logic.BuildRenameDestName("", "第", "", "話"));
        }

        // ------------------------------------------------------------------
        // MatchesAnyWord（結合文字プルダウンのOR検索）
        // ------------------------------------------------------------------

        [TestMethod]
        public void MatchesAnyWord_どれか1語でも含めばtrue()
        {
            Assert.IsTrue(Logic.MatchesAnyWord("photo", "music photo"));
            Assert.IsTrue(Logic.MatchesAnyWord("photo", "xyz　PHO"), "全角スペース区切り・大文字小文字の違いも可");
            Assert.IsFalse(Logic.MatchesAnyWord("photo", "music movie"));
        }

        [TestMethod]
        public void MatchesAnyWord_空やスペースだけならすべてtrue()
        {
            Assert.IsTrue(Logic.MatchesAnyWord("photo", ""));
            Assert.IsTrue(Logic.MatchesAnyWord("photo", "  　 "));
            Assert.IsTrue(Logic.MatchesAnyWord("photo", null));
        }

        // ------------------------------------------------------------------
        // GetAncestorName / GetNamesAtLevel（最下層からN番目を表示）
        // ------------------------------------------------------------------

        [TestMethod]
        public void GetAncestorName_N個上の階層にし_格納元直下で止まる()
        {
            Assert.AreEqual(@"Src\hoge\fuga", Logic.GetAncestorName(@"Src\hoge\fuga", 0));
            Assert.AreEqual(@"Src\hoge", Logic.GetAncestorName(@"Src\hoge\fuga", 1));
            Assert.AreEqual("Src", Logic.GetAncestorName(@"Src\hoge\fuga", 2));
            Assert.AreEqual("Src", Logic.GetAncestorName(@"Src\hoge\fuga", 10));
            Assert.AreEqual("Src", Logic.GetAncestorName("Src", 1));
        }

        [TestMethod]
        public void IsSameOrUnder_同じフォルダかその中ならtrue()
        {
            Assert.IsTrue(Logic.IsSameOrUnder(@"A\B", "A"));
            Assert.IsTrue(Logic.IsSameOrUnder("a", "A"));
            Assert.IsFalse(Logic.IsSameOrUnder("AB", "A"), "名前の先頭が同じだけの別フォルダは対象外");
            Assert.IsFalse(Logic.IsSameOrUnder("A", @"A\B"));
        }

        [TestMethod]
        public void GetNamesAtLevel_重複をまとめて昇順に並べる()
        {
            CollectionAssert.AreEqual(new[] { @"A\x", @"B\y" },
                Logic.GetNamesAtLevel(new[] { @"B\y\2", @"A\x\1", @"a\X\2" }, 1)); // 大文字小文字だけの違いも同じフォルダ
        }
    }
}
