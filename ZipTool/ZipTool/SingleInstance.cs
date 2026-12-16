using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Threading;

namespace ZipTool
{
    /// <summary>
    /// 右クリックメニュー(ShellMenu のシェル拡張)は、複数選択しても選んだものを全部まとめて1回の起動で渡すので、通常はここで集める必要はない。
    /// それでも exe が選んだ数だけ別々に起動された場合(each 指定、移行前に残った旧 verb 方式の登録など)の保険として、
    /// 最初の1つが他の起動からパスを受け取って、画面を1つにまとめる。
    /// </summary>
    internal static class SingleInstance
    {
        /// <summary>最後の受け取りから、これだけ待っても新しい起動が来なければ集め終わりにする</summary>
        private const int QuietMilliseconds = 700;

        /// <summary>
        /// 最初の起動なら、他の起動から届いたパスも足したリストを返す。
        /// 2つ目以降の起動なら、パスを最初の起動へ渡して null を返す(呼び出し側は終了する)。
        /// </summary>
        public static List<string> Collect(string verb, List<string> mine)
        {
            string mutexName = @"Local\MiraiZipTool.Mutex." + verb;
            string pipeName = "MiraiZipTool.Pipe." + verb;

            bool created;
            using (var mutex = new Mutex(true, mutexName, out created))
            {
                if (!created)
                {
                    return SendToFirst(pipeName, mine) ? null : mine;
                }

                try
                {
                    var all = new List<string>(mine);
                    ReceiveFromOthers(pipeName, all);
                    return all
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                        .ToList();
                }
                finally
                {
                    mutex.ReleaseMutex();
                }
            }
        }

        private static bool SendToFirst(string pipeName, List<string> paths)
        {
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    using (var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out))
                    {
                        client.Connect(1500);
                        using (var writer = new StreamWriter(client, new UTF8Encoding(false)))
                        {
                            foreach (string p in paths)
                            {
                                writer.WriteLine(p);
                            }
                        }
                        return true;
                    }
                }
                catch (Exception ex) when (ex is TimeoutException || ex is IOException)
                {
                    Thread.Sleep(100);
                }
            }
            return false; // 最初の起動が集め終わった後だった。自分で画面を出す
        }

        private static void ReceiveFromOthers(string pipeName, List<string> into)
        {
            using (var server = new NamedPipeServerStream(pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous))
            {
                while (true)
                {
                    IAsyncResult wait = server.BeginWaitForConnection(null, null);
                    if (!wait.AsyncWaitHandle.WaitOne(QuietMilliseconds))
                    {
                        return;
                    }
                    server.EndWaitForConnection(wait);
                    using (var reader = new StreamReader(server, new UTF8Encoding(false), false, 1024, true))
                    {
                        string line;
                        while ((line = reader.ReadLine()) != null)
                        {
                            if (line.Length > 0)
                            {
                                into.Add(line);
                            }
                        }
                    }
                    server.Disconnect();
                }
            }
        }
    }
}
