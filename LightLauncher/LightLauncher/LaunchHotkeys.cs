using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Launcher.Services;

namespace LightLauncher
{
    /// <summary>ホットキー1つ分: どのアプリを使っていても Key を押したら Path(exe・bat・そのほか開けるもの)を起動する</summary>
    internal sealed record LaunchHotkey(string Key, string Path);

    /// <summary>
    /// 「ホットキー」の登録と起動。Windows の RegisterHotKey を使うので、押したキーは下のアプリには届かない。
    /// 窓のハンドルが要るので LauncherForm が持つ。
    /// </summary>
    internal sealed class LaunchHotkeys
    {
        // 出し入れのショートカットキー(id 1)とぶつからない番号から
        private const int FirstId = 100;
        private const int TestId = 99;

        private readonly Dictionary<int, LaunchHotkey> _registered = new Dictionary<int, LaunchHotkey>();
        private readonly List<LaunchHotkey> _unavailable = new List<LaunchHotkey>();

        /// <summary>登録できなかったもの(ほかのアプリが使っている・キーが読めない)</summary>
        public IReadOnlyList<LaunchHotkey> Unavailable => _unavailable;

        public void Register(IntPtr window, IEnumerable<LaunchHotkey> hotkeys)
        {
            Unregister(window);
            _unavailable.Clear();
            int id = FirstId;
            foreach (LaunchHotkey hotkey in hotkeys)
            {
                if (LauncherForm.TryParseHotkey(hotkey.Key, out uint modifiers, out uint key)
                    && Native.RegisterHotKey(window, id, modifiers | Native.MOD_NOREPEAT, key))
                {
                    _registered[id] = hotkey;
                }
                else
                {
                    _unavailable.Add(hotkey);
                }
                id++;
            }
        }

        public void Unregister(IntPtr window)
        {
            foreach (int id in _registered.Keys)
            {
                Native.UnregisterHotKey(window, id);
            }
            _registered.Clear();
        }

        /// <summary>WM_HOTKEY の番号に当たるもの。無ければ null</summary>
        public LaunchHotkey Find(int id) => _registered.TryGetValue(id, out LaunchHotkey hotkey) ? hotkey : null;

        /// <summary>
        /// そのキーを使えるか試す。使えるなら null、使えないなら理由。
        /// 自分のキーは全部外してある前提なので、ぶつかる相手を名前で言えるよう others・showHotkey と先に比べる
        /// </summary>
        public static string Check(IntPtr window, string text, IEnumerable<LaunchHotkey> others, string showHotkey)
        {
            if (!LauncherForm.TryParseHotkey(text, out uint modifiers, out uint key))
            {
                return "Ctrl・Alt・Shift・Win のどれかと、ほかのキー1つを押してください。";
            }
            if (SameKey(text, showHotkey))
            {
                return $"{text} は、LightLauncher を出すショートカットキーに使っています。別のキーにしてください。";
            }
            LaunchHotkey same = others.FirstOrDefault(o => SameKey(text, o.Key));
            if (same != null)
            {
                return $"{text} は、もう「{DisplayName(same.Path)}」に使っています。別のキーにしてください。";
            }
            if (!Native.RegisterHotKey(window, TestId, modifiers | Native.MOD_NOREPEAT, key))
            {
                return $"{text} は、ほかのアプリか Windows がもう使っています。別のキーにしてください。";
            }
            Native.UnregisterHotKey(window, TestId);
            return null;
        }

        /// <summary>書き方が違っても(Shift+Ctrl+A と Ctrl+Shift+A)同じキーか</summary>
        public static bool SameKey(string a, string b)
        {
            return LauncherForm.TryParseHotkey(a, out uint ma, out uint ka)
                && LauncherForm.TryParseHotkey(b, out uint mb, out uint kb)
                && ma == mb && ka == kb;
        }

        public static string DisplayName(string path)
        {
            string name = Path.GetFileName(ConfigService.StripQuotes(path).TrimEnd('\\', '/'));
            return name.Length == 0 ? path : name;
        }

        /// <summary>
        /// 起動する。ファイルなら、エクスプローラーでダブルクリックしたときと同じく、そのファイルのあるフォルダを作業フォルダにする
        /// (bat が隣のファイルを相対パスで使えるように)
        /// </summary>
        public static void Launch(string path)
        {
            string target = ConfigService.ExpandEnv(ConfigService.StripQuotes(path));
            var info = new ProcessStartInfo { FileName = target, UseShellExecute = true };
            if (File.Exists(target))
            {
                info.WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(target)) ?? "";
            }
            using Process process = Process.Start(info);
        }
    }
}
