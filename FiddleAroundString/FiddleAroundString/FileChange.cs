using System;
using System.Collections.Generic;
using System.Text;

namespace FiddleAroundString
{
    /// <summary>「ファイル加工」タブで書き換えることになる1ファイル分の内容。確定するまでファイルには書き込まない。</summary>
    internal class FileChange
    {
        public String FilePath { get; private set; }
        public String Name { get; private set; }
        public Encoding Encoding { get; private set; }
        public String Before { get; private set; }
        public String After { get; private set; }
        public List<LineChange> Lines { get; private set; }

        // 確認画面の一覧に出す文字列
        public String Summary
        {
            get { return Name + "（" + Lines.Count + "行）"; }
        }

        public FileChange(String filePath, String name, Encoding encoding, String before, String after)
        {
            FilePath = filePath;
            Name = name;
            Encoding = encoding;
            Before = before;
            After = after;
            Lines = ToyingFileLogic.GetChangedLines(before, after);
        }
    }

    /// <summary>変わる1行分。DataGridの列にバインドするのでプロパティにしてある。</summary>
    public class LineChange
    {
        public int LineNumber { get; private set; }
        public String Before { get; private set; }
        public String After { get; private set; }

        public LineChange(int lineNumber, String before, String after)
        {
            LineNumber = lineNumber;
            Before = before;
            After = after;
        }
    }
}
