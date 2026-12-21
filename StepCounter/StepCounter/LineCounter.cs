using System;
using System.Text;

namespace StepCounter
{
    // 1ファイル分の行数。Total = Code + Comment + Blank
    public sealed class LineCount
    {
        public int Total;
        public int Code;
        public int Comment;
        public int Blank;

        public void Add(LineCount other)
        {
            Total += other.Total;
            Code += other.Code;
            Comment += other.Comment;
            Blank += other.Blank;
        }
    }

    // 文字を頭から1回なぞって、各行を「空行／コード行／コメント行」に分ける。
    //   空行     : 空白だけの行(複数行コメントや複数行文字列の中でも、空白だけなら空行)
    //   コード行 : コードが1文字でもある行(行末コメント付きの行・/* */ の前後にコードがある行も含む)
    //   コメント行: コメントだけの行(複数行コメントの中の行を含む)
    // 文字列の中の // や /* はコメントにしない。Python の「行頭から始まる """...""」は docstring としてコメント扱い。
    // 正規表現リテラル(/"/ など)・C# の $"{x["a"]}" のような入れ子の引用符は見分けない(ずれても、改行で立て直る)。
    public static class LineCounter
    {
        public static LineCount Count(string text, LanguageDef language)
        {
            LineCount result = new LineCount();
            int n = text.Length;
            int i = 0;

            Opener current = null;          // いま中にいるコメント／文字列。外なら null
            int depth = 0;                  // 入れ子のブロックコメントの深さ
            bool currentIsComment = false;  // 中にいる文字列が docstring(コメント扱い)か

            bool lineStarted = false;       // この行にもう1文字以上あるか(最後の改行なしの行を数えるため)
            bool nonWhite = false;          // この行に空白以外があるか
            bool hasCode = false;
            bool hasComment = false;

            while (i < n)
            {
                char c = text[i];

                if (c == '\r' || c == '\n')
                {
                    if (c == '\r' && i + 1 < n && text[i + 1] == '\n')
                    {
                        i++;
                    }
                    i++;
                    EndLine(result, nonWhite, hasCode);
                    nonWhite = false;
                    hasCode = false;
                    hasComment = false;
                    lineStarted = false;
                    // 改行をまたげない文字列と、行コメントは、ここで終わる
                    if (current != null
                        && (current.Kind == TokenKind.LineComment || (current.Kind == TokenKind.String && !current.Multiline)))
                    {
                        current = null;
                    }
                    continue;
                }

                lineStarted = true;
                bool white = c == ' ' || c == '\t' || char.IsWhiteSpace(c);

                if (current == null)
                {
                    if (white)
                    {
                        i++;
                        continue;
                    }
                    Opener hit = FindOpener(text, i, language, nonWhite);
                    if (hit == null)
                    {
                        nonWhite = true;
                        hasCode = true;
                        i++;
                        continue;
                    }
                    bool atLineStart = !nonWhite;
                    nonWhite = true;
                    current = hit;
                    i += hit.Open.Length;
                    switch (hit.Kind)
                    {
                        case TokenKind.LineComment:
                            hasComment = true;
                            break;
                        case TokenKind.BlockComment:
                            hasComment = true;
                            depth = 1;
                            break;
                        default:
                            currentIsComment = hit.DocComment && atLineStart;
                            if (currentIsComment)
                            {
                                hasComment = true;
                            }
                            else
                            {
                                hasCode = true;
                            }
                            break;
                    }
                    continue;
                }

                switch (current.Kind)
                {
                    case TokenKind.LineComment:
                        if (!white)
                        {
                            nonWhite = true;
                        }
                        i++;
                        break;

                    case TokenKind.BlockComment:
                        if (current.Nested && StartsWith(text, i, current.Open, false))
                        {
                            depth++;
                            nonWhite = true;
                            hasComment = true;
                            i += current.Open.Length;
                        }
                        else if (StartsWith(text, i, current.Close, false))
                        {
                            depth--;
                            nonWhite = true;
                            hasComment = true;
                            i += current.Close.Length;
                            if (depth == 0)
                            {
                                current = null;
                            }
                        }
                        else
                        {
                            if (!white)
                            {
                                nonWhite = true;
                                hasComment = true;
                            }
                            i++;
                        }
                        break;

                    default: // 文字列
                        if (current.Escape != '\0' && c == current.Escape && i + 1 < n)
                        {
                            nonWhite = true;
                            MarkString(currentIsComment, ref hasCode, ref hasComment);
                            char next = text[i + 1];
                            // 行末のエスケープ(行の継続)は、改行を次の周で処理する
                            i += (next == '\r' || next == '\n') ? 1 : 2;
                        }
                        else if (current.DoubleClose && StartsWith(text, i, current.Close, false)
                                 && StartsWith(text, i + current.Close.Length, current.Close, false))
                        {
                            nonWhite = true;
                            MarkString(currentIsComment, ref hasCode, ref hasComment);
                            i += current.Close.Length * 2;
                        }
                        else if (StartsWith(text, i, current.Close, false))
                        {
                            nonWhite = true;
                            MarkString(currentIsComment, ref hasCode, ref hasComment);
                            i += current.Close.Length;
                            current = null;
                            currentIsComment = false;
                        }
                        else
                        {
                            if (!white)
                            {
                                nonWhite = true;
                                MarkString(currentIsComment, ref hasCode, ref hasComment);
                            }
                            i++;
                        }
                        break;
                }
            }

            // 最後の改行がないファイルの、最後の行
            if (lineStarted)
            {
                EndLine(result, nonWhite, hasCode);
            }
            return result;
        }

        private static void MarkString(bool isComment, ref bool hasCode, ref bool hasComment)
        {
            if (isComment)
            {
                hasComment = true;
            }
            else
            {
                hasCode = true;
            }
        }

        private static void EndLine(LineCount result, bool nonWhite, bool hasCode)
        {
            result.Total++;
            if (!nonWhite)
            {
                result.Blank++;
            }
            else if (hasCode)
            {
                result.Code++;
            }
            else
            {
                result.Comment++;
            }
        }

        private static Opener FindOpener(string text, int i, LanguageDef language, bool nonWhiteSoFar)
        {
            foreach (Opener o in language.Openers)
            {
                if (!StartsWith(text, i, o.Open, o.IgnoreCase))
                {
                    continue;
                }
                if (o.StartOnly && nonWhiteSoFar)
                {
                    continue;
                }
                if (o.PrecededBySpace && i > 0 && !char.IsWhiteSpace(text[i - 1]) && text[i - 1] != ';')
                {
                    continue;
                }
                if (o.CheckPrevChar && i > 0 && char.IsLetterOrDigit(text[i - 1]))
                {
                    continue;
                }
                return o;
            }
            return null;
        }

        private static bool StartsWith(string text, int i, string token, bool ignoreCase)
        {
            if (i + token.Length > text.Length)
            {
                return false;
            }
            return string.Compare(text, i, token, 0, token.Length,
                ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) == 0;
        }

        // ファイルの中身を文字列にする。バイナリ(NUL を含む)なら null。
        // BOM があればそれに従い、なければ UTF-8(厳密)を試して、だめなら Shift_JIS(CP932)
        public static string ReadText(string path)
        {
            byte[] bytes = System.IO.File.ReadAllBytes(path);
            int probe = Math.Min(bytes.Length, 8000);
            if (bytes.Length >= 2 && ((bytes[0] == 0xFF && bytes[1] == 0xFE) || (bytes[0] == 0xFE && bytes[1] == 0xFF)))
            {
                return (bytes[0] == 0xFF ? Encoding.Unicode : Encoding.BigEndianUnicode).GetString(bytes, 2, bytes.Length - 2);
            }
            for (int k = 0; k < probe; k++)
            {
                if (bytes[k] == 0)
                {
                    return null;
                }
            }
            int start = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
            try
            {
                return new UTF8Encoding(false, true).GetString(bytes, start, bytes.Length - start);
            }
            catch (ArgumentException)
            {
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                return Encoding.GetEncoding(932).GetString(bytes, start, bytes.Length - start);
            }
        }
    }
}
