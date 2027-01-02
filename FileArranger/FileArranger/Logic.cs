using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Controls;
using Microsoft.VisualBasic;

namespace FileArranger
{
    /// <summary>
    /// もともと Form1.cs のイベントハンドラの隣に private メソッドとして埋め込まれていた
    /// 純粋なロジックを、テストできる形に切り出したもの(WinForms版FileArrangerのLogic.csと同じ)。
    /// WPF版での変更点は、GetAddCount が WPF の ListView(項目は ListViewRow)を受け取るようにしたことだけ。
    /// </summary>
    internal static class Logic
    {
        /// <summary>
        /// ファイル名の連番部分にゼロ埋めが必要な桁数を返す。
        /// 例えば連番が1桁・2桁のときは2桁（"01","02"..."09"）にそろえる。
        /// </summary>
        public static int GetPaddingDigits(long number, Boolean isZeroDigitForZero = false)
        {
            const int paddingMinDigits = 2;

            if (isZeroDigitForZero && number == 0)
            {
                // 数値が「0」のときは、桁数も「0」とする
                return 0;
            }
            return number.ToString().Length <= paddingMinDigits ? paddingMinDigits : 0;
        }

        /// <summary>
        /// 名前の後方にある数字の塊を、桁をそのまま(先頭のゼロも残して)取り出す。数字以外の文字が出てきたらそこで区切る
        /// (例: hogehoge02のまるまる02の05です → 05、hogehoge02のまるまるです → 02、hogehogeのまるまるの0203です → 0203)。
        /// 全角数字は半角にそろえてから探す。数字が1桁なら2桁にそろえ、数字が無ければ空文字を返す。
        /// </summary>
        public static String ExtractRearNumberString(String srcName)
        {
            String narrow = ChangeWide2Narrow(srcName ?? String.Empty);
            Match last = null;
            foreach (Match m in Regex.Matches(narrow, "[0-9]+"))
            {
                last = m;
            }
            if (last == null)
            {
                return String.Empty;
            }
            return last.Value.PadLeft(2, '0');
        }

        /// <summary>
        /// フォルダ名変更(RenameDir)の[変更後]の名前を組み立てる。
        /// 番号が見つからなかった(numberTextが空の)ときは、番号の前後に付けるprefix/suffixも付けず、結合文字だけにする。
        /// </summary>
        public static String BuildRenameDestName(String mergeWord, String prefix, String numberText, String suffix)
        {
            return String.IsNullOrEmpty(numberText) ? mergeWord : mergeWord + prefix + numberText + suffix;
        }

        /// <summary>名前の後方にある数字の塊を数値で返す(全角数字は半角とみなす)。数字が無ければdefaultNumberを返す。</summary>
        public static long ExtractRearNumber(String srcName, long defaultNumber)
        {
            String narrow = ChangeWide2Narrow(srcName ?? String.Empty);
            Match last = null;
            foreach (Match m in Regex.Matches(narrow, "[0-9]+"))
            {
                last = m;
            }
            long number;
            if (last == null || !long.TryParse(last.Value, out number))
            {
                return defaultNumber;
            }
            return number;
        }

        /// <summary>連番に加算数を足し、必要な桁数までゼロ埋めした文字列にする。</summary>
        public static String ToPaddedNumberString(long srcNumber, int addCount = 0)
        {
            long destNumber = srcNumber + addCount;

            int paddingDigits = GetPaddingDigits(destNumber);
            return destNumber.ToString().PadLeft(paddingDigits, '0');
        }

        /// <summary>
        /// 名前の末尾の番号(srcNumber)を外し、加算数を足した番号(ToPaddedNumberString)に付け替える。
        /// 外すのは末尾に実際に並んでいる数字だけで、srcNumberをゼロ埋めした桁数までにする
        /// (以前はGetPaddingDigitsを桁数として流用していたため、番号が3桁以上だと外さずに付け足し(Folder123→Folder123124)、
        ///  末尾に数字が無いと名前の文字を2文字削っていた)。
        /// </summary>
        public static String ReplaceRearNumber(String srcName, long srcNumber, int addCount)
        {
            int rearDigits = srcName.Length - srcName.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9').Length;
            int removeDigits = Math.Min(rearDigits, ToPaddedNumberString(srcNumber).Length);

            return srcName.Substring(0, srcName.Length - removeDigits) + ToPaddedNumberString(srcNumber, addCount);
        }

        /// <summary>
        /// フォルダのパス一覧から親フォルダの部分を取り除き、重複を除いて昇順(カルチャ依存の文字列比較)に並べた名前の一覧を返す。
        /// foldersがnull(設定の読み込み前・リストアップ前)なら空の一覧を返す
        /// </summary>
        public static List<String> GetFolderNamesUnder(IEnumerable<String> folders, String parentFolder)
        {
            int startIdx = parentFolder.Length == 0 ? 0 : parentFolder.Length + 1;
            List<String> names = (folders ?? new String[0])
                .Where(folder => folder != null && folder.Length > startIdx)
                .Select(folder => folder.Substring(startIdx))
                .Distinct()
                .ToList();
            names.Sort(StringComparer.CurrentCulture);
            return names;
        }

        /// <summary>
        /// 候補のフォルダ名の中から、ファイル名(区切り文字より前)を含む最初のものを探す。無ければ空文字を返す
        /// </summary>
        public static String FindFolderName(IEnumerable<String> folderNames, String srcName, String separator, Boolean isReverse)
        {
            String searchName = TrimAtSeparator(srcName, separator, isReverse);
            if (searchName.Length == 0)
            {
                return "";
            }
            return folderNames.FirstOrDefault(name => name.IndexOf(searchName) != -1) ?? "";
        }

        /// <summary>
        /// 名前を後ろから探し、最初に見つかったwordより後ろを取り除く(wordは残す)。
        /// wordが空・見つからない・取り除くと空になる場合は、名前をそのまま返す。
        /// Windowsのフォルダ名は末尾に半角スペースと「.」を付けられないので、取り除いた後の末尾に残ったものも消す
        /// </summary>
        public static String RemoveAfterLastWord(String name, String word)
        {
            int idx = String.IsNullOrEmpty(word) ? -1 : name.LastIndexOf(word, StringComparison.Ordinal);
            if (idx < 0)
            {
                return name;
            }
            String trimmed = name.Substring(0, idx + word.Length).TrimEnd(' ', '.');
            return trimmed.Length == 0 ? name : trimmed;
        }

        /// <summary>
        /// フォルダ振り分け(PartitionFile)の[移動後名称]を決める。
        /// 「既存フォルダの番号を自動で増やす」がオフ(keepFolderName=true)で[移動前名称](既存の振り分け先フォルダ名)があれば、その名前のまま使う。
        /// オフの場合や、[移動前名称]が無い(新しく作るフォルダの)場合は、番号を付け替えた名前(numberedName)を使う。
        /// </summary>
        public static String GetPartitionDestName(String srcFolderName, String numberedName, Boolean keepFolderName)
        {
            if (keepFolderName && !String.IsNullOrEmpty(srcFolderName))
            {
                return srcFolderName;
            }
            return numberedName;
        }

        /// <summary>全角の数字・英字・スペースを半角に変換する。</summary>
        public static String ChangeWide2Narrow(String srcString)
        {
            return _widePattern.Replace(srcString, ToNarrow);
        }

        // 全角の数字・英字・スペース。リネーム候補の更新のたびに呼ばれるので、毎回作り直さず使い回す
        private static readonly Regex _widePattern = new Regex("[０-９Ａ-Ｚａ-ｚ　]");

        private static String ToNarrow(Match m)
        {
            // Memo: 参照設定に「Microsoft.VisualBasic」が必要
            return Strings.StrConv(m.Value, VbStrConv.Narrow);
        }

        /// <summary>
        /// 区切り文字(trimName)が設定されていれば、その位置より前の部分を返す
        /// (isReverse=true なら最後に現れた区切り文字で区切る)。
        /// 区切り文字が空、または見つからなければ srcName をそのまま返す。
        /// </summary>
        public static String TrimAtSeparator(String srcName, String trimName, Boolean isReverse)
        {
            if (trimName == String.Empty)
            {
                return srcName;
            }

            int delimiterIdx = isReverse ? srcName.LastIndexOf(trimName) : srcName.IndexOf(trimName);
            if (0 <= delimiterIdx)
            {
                return srcName.Substring(0, delimiterIdx);
            }
            return srcName;
        }

        /// <summary>
        /// リストの選択項目の中から、区切り文字より前の部分が一致するものを数える。
        /// 一致が無ければ、新規追加時の初期値として 1 を返す。
        /// </summary>
        public static int GetAddCount(ListView lv, String fileName, String trimName, Boolean isReverse = false)
        {
            const int targetSubItemIdx = 0;

            List<String> selectedNames = WpfControlHelper.GetSelectedRows(lv)
                .Select(row => row[targetSubItemIdx])
                .ToList();
            return GetAddCount(selectedNames, fileName, trimName, isReverse);
        }

        /// <summary>
        /// GetAddCount の本体。選択項目の名前を先に取り出しておけば、複数ファイル分を
        /// 続けて数える時にListViewへ何度も問い合わせずに済む。
        /// </summary>
        public static int GetAddCount(IEnumerable<String> selectedNames, String fileName, String trimName, Boolean isReverse = false)
        {
            String searchName = "";

            // TrimAtSeparatorとは違い、区切り文字が見つからなければ空文字で探す(=全件一致)
            int delimiterIdx = isReverse ? fileName.LastIndexOf(trimName) : fileName.IndexOf(trimName);
            if (0 <= delimiterIdx)
            {
                searchName = fileName.Substring(0, delimiterIdx);
            }

            int count = selectedNames.Count(name => name.IndexOf(searchName) != -1);

            // 一致が無ければ、今回新規追加時の初期値
            return count == 0 ? 1 : count;
        }

        /// <summary>
        /// 新しく追加された項目のうち、既存の一覧に既に含まれているものを取り除く。
        ///
        /// ⚠️ delimiter 引数は元の実装から使われていなかった（呼び出し側は値を渡しているが
        /// 中では参照されていない）。挙動を変えないため、そのまま残してある。
        /// </summary>
        public static void DeleteDuplicate(String[] existingArray, ref String[] newArray, String delimiter)
        {
            newArray = newArray
                .Where(newItem => !existingArray.Any(existingItem => existingItem.IndexOf(newItem) != -1))
                .ToArray();
        }

        /// <summary>
        /// 検索文字をスペース(半角・全角)で区切り、どれか1語でも含んでいれば true（OR検索。大文字小文字は区別しない）。
        /// 検索文字が空・スペースだけなら、すべて true。
        /// </summary>
        public static Boolean MatchesAnyWord(String value, String query)
        {
            String[] words = (query ?? String.Empty).Split(new[] { ' ', '　' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0)
            {
                return true;
            }
            return words.Any(word => value.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        /// <summary>
        /// 格納元からの相対パス(「A\B\C」)を、末尾から levelsUp 個上の階層にする（0ならそのまま、1なら「A\B」）。
        /// 格納元より上には行かず、いちばん上は格納元直下のフォルダ（「A」）で止まる。
        /// </summary>
        public static String GetAncestorName(String relativeName, int levelsUp)
        {
            String[] parts = relativeName.Split('\\');
            int keep = Math.Max(1, parts.Length - Math.Max(0, levelsUp));
            return String.Join("\\", parts, 0, keep);
        }

        /// <summary>
        /// 相対パス name が folder そのもの、または folder の中にあれば true（「A\B」は「A」の中。「AB」は「A」の中ではない）。
        /// </summary>
        public static Boolean IsSameOrUnder(String name, String folder)
        {
            return String.Equals(name, folder, StringComparison.OrdinalIgnoreCase)
                || name.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 一覧の各名前を levelsUp 個上の階層にし、重複を除いて昇順に並べる（フォルダ移動タブの「最下層からN番目を表示」）。
        /// </summary>
        public static String[] GetNamesAtLevel(IEnumerable<String> relativeNames, int levelsUp)
        {
            String[] names = relativeNames.Select(name => GetAncestorName(name, levelsUp))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            Array.Sort(names, StringComparer.CurrentCulture);
            return names;
        }
    }
}
