using System;
using System.IO;

namespace ZipTool
{
    /// <summary>.NET や SharpCompress の英語のエラー文を、何が起きたかわかる日本語にする</summary>
    internal static class FailureText
    {
        // Windows のエラー番号(HRESULT の下位16ビット)
        private const int ErrorSharingViolation = 32;
        private const int ErrorLockViolation = 33;
        private const int ErrorHandleDiskFull = 39;
        private const int ErrorDiskFull = 112;

        public static string Describe(Exception ex)
        {
            if (ex is InvalidDataException || ex is EndOfStreamException || ex is SharpCompress.Common.SharpCompressException)
            {
                return "壊れているか、zip・rar ではないため読めません";
            }
            if (ex is UnauthorizedAccessException)
            {
                return "読み書きする権限がありません";
            }
            if (ex is FileNotFoundException || ex is DirectoryNotFoundException)
            {
                return "ファイルかフォルダが見つかりません";
            }
            if (ex is PathTooLongException)
            {
                return "パスが長すぎます";
            }
            if (ex is IOException)
            {
                switch (ex.HResult & 0xFFFF)
                {
                    case ErrorSharingViolation:
                    case ErrorLockViolation:
                        return "ほかのアプリが使っているため、読み書きできません";
                    case ErrorHandleDiskFull:
                    case ErrorDiskFull:
                        return "ディスクの空きが足りません";
                }
            }
            return ex.Message;
        }
    }
}
