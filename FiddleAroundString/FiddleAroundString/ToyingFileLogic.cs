using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace FiddleAroundString
{
    /// <summary>
    /// 「ファイル加工」タブ(旧ToyingFile)のロジック。CS_Wpf\ToyingFile\Logic.cs を中身ごと移植し、クラス名だけToyingFileLogicに変えた(4本分のLogicを1つのプロジェクトに入れるため)。
    ///
    /// ファイル内容から指定文字列を含む行を処理するロジック。DeleteStringFromContentは
    /// WinForms版(CS_Form\ToyingFile\Logic.cs)をそのまま流用している。
    ///
    /// ファイルの読み書き(fio.LoadFile/SaveFile)は画面側に残し、ここには文字列だけを渡す・返す形にした。
    ///
    /// caseSensitive(大文字小文字を区別するか)は、以前は「削除対象の行かどうかを判定する IndexOf」
    /// にしか効いておらず、実際に削除する String.Replace は常に大文字小文字を区別していた
    /// (.NET Framework の String.Replace に大文字小文字を無視するオーバーロードが無いため)。
    /// 区別しない場合は Regex.Replace を使うことで、判定と削除の挙動を揃えている。
    /// </summary>
    internal static class ToyingFileLogic
    {
        /// <summary>
        /// 対象ファイルを列挙する(WinForms版ではForm1.GetTargetFilesにあったもの)。
        /// filePatternが空なら全ファイル。includeSubDirectories=trueならサブフォルダも再帰的に探す。
        /// </summary>
        public static string[] GetTargetFiles(string directory, string filePattern, bool includeSubDirectories)
        {
            string searchPattern = (filePattern != string.Empty) ? filePattern : "*";
            SearchOption searchOption = includeSubDirectories ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;

            return Directory.GetFiles(directory, searchPattern, searchOption);
        }

        /// <summary>
        /// 対象ファイルのディレクトリとして使えるかを調べ、使えなければ画面に出すメッセージを返す(使えればnull)。
        /// 以前は存在しないディレクトリを指定すると Directory.GetFiles の例外で例外ダイアログが出ていた。
        /// </summary>
        public static string ValidateDirectory(string directory)
        {
            if (directory == string.Empty)
            {
                return "対象ファイルのディレクトリが設定されていません";
            }
            // Directory.Exists はパスに使えない文字が入っていても例外にせず false を返す
            if (!Directory.Exists(directory))
            {
                return "対象ファイルのディレクトリが見つかりません" + Environment.NewLine + directory;
            }
            return null;
        }

        /// <summary>
        /// ファイルを文字コードを判定して読む。BOM付きUTF-8/UTF-16はBOMで、BOMなしは「UTF-8として厳密に読めるか」で判定し、
        /// 読めなければShift_JISとする(従来の既定)。書き戻すときは同じ encoding を渡せば元の文字コードとBOMの有無が保たれる。
        /// ファイルが無ければ空文字とShift_JISを返す。
        /// </summary>
        public static string ReadAllTextDetect(string path, out Encoding encoding)
        {
            Encoding shiftJis = Encoding.GetEncoding("Shift_JIS");
            encoding = shiftJis;
            if (!File.Exists(path))
            {
                return string.Empty;
            }

            byte[] bytes = File.ReadAllBytes(path);
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            {
                encoding = new UTF8Encoding(true);
                return encoding.GetString(bytes, 3, bytes.Length - 3);
            }
            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            {
                encoding = new UnicodeEncoding(false, true);
                return encoding.GetString(bytes, 2, bytes.Length - 2);
            }
            if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            {
                encoding = new UnicodeEncoding(true, true);
                return encoding.GetString(bytes, 2, bytes.Length - 2);
            }

            try
            {
                // 不正なバイト列があれば例外にして、UTF-8ではないと判断する
                string text = new UTF8Encoding(false, true).GetString(bytes);
                encoding = new UTF8Encoding(false);
                return text;
            }
            catch (DecoderFallbackException)
            {
                return shiftJis.GetString(bytes);
            }
        }

        /// <summary>ReadAllTextDetect で読んだ文字コード(BOMの有無も含む)のまま書き戻す。</summary>
        public static void WriteAllTextWith(string path, string text, Encoding encoding)
        {
            File.WriteAllText(path, text, encoding);
        }

        /// <summary>削除文字列の入力欄(1行に1つ)を配列にする。空行は無視する。</summary>
        public static string[] SplitDeleteStrings(string text)
        {
            return text.Split(new[] { Environment.NewLine }, StringSplitOptions.RemoveEmptyEntries);
        }

        /// <summary>
        /// 書き換え前後の内容を行ごとに比べて、変わる行だけを返す(確認画面の表示用)。行番号は1から。
        /// </summary>
        public static List<LineChange> GetChangedLines(string before, string after)
        {
            // DeleteStringFromContentは改行コードを残したまま行の中身だけを変えるので、同じ区切り方をすれば行が対応する
            string[] beforeLines = Regex.Split(before, "\r\n|\n|\r");
            string[] afterLines = Regex.Split(after, "\r\n|\n|\r");

            List<LineChange> changes = new List<LineChange>();
            for (int i = 0; i < beforeLines.Length && i < afterLines.Length; i++)
            {
                if (beforeLines[i] != afterLines[i])
                {
                    changes.Add(new LineChange(i + 1, beforeLines[i], afterLines[i]));
                }
            }
            return changes;
        }

        /// <summary>
        /// ファイル内容(改行区切り)から、deleteStrings のいずれかを含む行を処理する。
        /// deleteWholeLine=true なら行ごと空行にする。false なら該当文字列だけ削除する。
        /// </summary>
        public static string DeleteStringFromContent(string fileData, string[] deleteStrings, bool caseSensitive, bool deleteWholeLine)
        {
            StringComparison comparison = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

            // 大文字小文字を区別しない削除用の正規表現は、行ごとに作り直さず最初に1回だけ作る
            Regex[] ignoreCaseRegexes = (caseSensitive || deleteWholeLine)
                ? null
                : deleteStrings.Select(s => new Regex(Regex.Escape(s), RegexOptions.IgnoreCase)).ToArray();

            // 以前はEnvironment.NewLine(CRLF)だけで分けていたため、LFだけのファイルは全体が1行扱いになり、
            // 行ごと削除で「どこか1か所でも一致したらファイルの中身が丸ごと消える」状態だった。
            // 改行コード(CRLF/LF/CR、混在も可)を問わず行に分け、区切りの改行コードは捕捉して元のまま連結し直す
            // (Regex.Splitの捕捉グループで、偶数番目が行・奇数番目が改行コードになる)
            string[] lines = Regex.Split(fileData, "(\r\n|\n|\r)");

            for (int j = 0; j < lines.Length; j += 2)
            {
                for (int k = 0; k < deleteStrings.Length && lines[j] != string.Empty; k++)
                {
                    //削除対象の行か判別
                    if (lines[j].IndexOf(deleteStrings[k], comparison) == -1)
                    {
                        continue;
                    }

                    if (deleteWholeLine)
                    {
                        // 一行削除&空行追加
                        lines[j] = "";
                    }
                    else if (caseSensitive)
                    {
                        // 文字だけ削除ならReplace
                        lines[j] = lines[j].Replace(deleteStrings[k], "");
                    }
                    else
                    {
                        lines[j] = ignoreCaseRegexes[k].Replace(lines[j], "");
                    }
                }
            }

            return string.Concat(lines);
        }
    }
}
