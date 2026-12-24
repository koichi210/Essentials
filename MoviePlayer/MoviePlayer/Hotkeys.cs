using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;

namespace MoviePlayer
{
    /// <summary>ホットキーで動かせる操作</summary>
    internal enum PlayerAction
    {
        PlayPause,
        Reverse,
        SeekForwardShort,
        SeekBackShort,
        SeekForwardMiddle,
        SeekBackMiddle,
        SeekForwardLong,
        SeekBackLong,
        StepForward,
        StepBack,
        StepForward10,
        StepBack10,
        GoToStart,
        GoToEnd,
        SpeedReset,
        SpeedDown,
        SpeedUp,
        SpeedPresetUp,
        SpeedPresetDown,
        VolumeUp,
        VolumeDown,
        Mute,
        Loop,
        SaveSnapshot,
        CopyImage,
        Fullscreen,
        ExitFullscreen,
        Scale50,
        Scale100,
        Scale200,
        ZoomIn,
        ZoomOut,
        OpenFile,
        OpenSettings,
    }

    /// <summary>キー1つ、またはマウスホイール1目盛りの操作(Ctrl・Alt・Shiftとの組み合わせつき)</summary>
    internal struct Hotkey : IEquatable<Hotkey>
    {
        public const string WheelUpName = "ホイール↑";
        public const string WheelDownName = "ホイール↓";

        public Hotkey(ModifierKeys modifiers, Key key)
        {
            Modifiers = modifiers;
            Key = key;
            Wheel = 0;
        }

        private Hotkey(ModifierKeys modifiers, int wheel)
        {
            Modifiers = modifiers;
            Key = Key.None;
            Wheel = wheel;
        }

        public ModifierKeys Modifiers { get; }
        public Key Key { get; }
        /// <summary>1 = 上へ回す、-1 = 下へ回す、0 = ホイールではない</summary>
        public int Wheel { get; }

        public static Hotkey FromWheel(ModifierKeys modifiers, bool up)
        {
            return new Hotkey(modifiers, up ? 1 : -1);
        }

        /// <summary>設定ファイルに書く形(例: Ctrl+Shift+C、Alt+Right、WheelUp)</summary>
        public string ToSetting()
        {
            return Prefix() + (Wheel > 0 ? "WheelUp" : Wheel < 0 ? "WheelDown" : Key.ToString());
        }

        /// <summary>画面に出す形(例: Ctrl+Shift+C、Alt+→、ホイール↑)</summary>
        public override string ToString()
        {
            return Prefix() + (Wheel > 0 ? WheelUpName : Wheel < 0 ? WheelDownName : KeyName(Key));
        }

        private string Prefix()
        {
            return ((Modifiers & ModifierKeys.Control) != 0 ? "Ctrl+" : "")
                + ((Modifiers & ModifierKeys.Alt) != 0 ? "Alt+" : "")
                + ((Modifiers & ModifierKeys.Shift) != 0 ? "Shift+" : "");
        }

        private static string KeyName(Key key)
        {
            switch (key)
            {
                case Key.Right: return "→";
                case Key.Left: return "←";
                case Key.Up: return "↑";
                case Key.Down: return "↓";
                case Key.Space: return "スペース";
                case Key.Escape: return "Esc";
                case Key.Return: return "Enter";
                case Key.Back: return "BackSpace";
                case Key.PageDown: return "PageDown";
                case Key.OemComma: return ",";
                case Key.OemPeriod: return ".";
                case Key.OemPlus: return ";";
                case Key.OemMinus: return "-";
                case Key.OemQuestion: return "/";
            }
            if (key >= Key.D0 && key <= Key.D9)
            {
                return ((int)(key - Key.D0)).ToString();
            }
            if (key >= Key.NumPad0 && key <= Key.NumPad9)
            {
                return "テンキー" + (int)(key - Key.NumPad0);
            }
            return key.ToString();
        }

        public static bool TryParse(string text, out Hotkey hotkey)
        {
            hotkey = default(Hotkey);
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }
            string[] parts = text.Split('+');
            var modifiers = ModifierKeys.None;
            for (int i = 0; i < parts.Length - 1; i++)
            {
                switch (parts[i].Trim())
                {
                    case "Ctrl": modifiers |= ModifierKeys.Control; break;
                    case "Alt": modifiers |= ModifierKeys.Alt; break;
                    case "Shift": modifiers |= ModifierKeys.Shift; break;
                    default: return false;
                }
            }
            string name = parts[parts.Length - 1].Trim();
            if (name == "WheelUp" || name == "WheelDown")
            {
                hotkey = FromWheel(modifiers, name == "WheelUp");
                return true;
            }
            if (!Enum.TryParse(name, out Key key) || !IsUsable(key))
            {
                return false;
            }
            hotkey = new Hotkey(modifiers, key);
            return true;
        }

        /// <summary>ホットキーの本体にできるキーか(Ctrl や Shift だけ、などはできない)</summary>
        public static bool IsUsable(Key key)
        {
            switch (key)
            {
                case Key.None:
                case Key.LeftCtrl:
                case Key.RightCtrl:
                case Key.LeftShift:
                case Key.RightShift:
                case Key.LeftAlt:
                case Key.RightAlt:
                case Key.LWin:
                case Key.RWin:
                case Key.System:
                case Key.ImeProcessed:
                case Key.DeadCharProcessed:
                    return false;
            }
            return Enum.IsDefined(typeof(Key), key);
        }

        /// <summary>押されたキーを取り出す(Altつきや、日本語入力がオンのときは、別の場所に本当のキーが入っている)</summary>
        public static Key RealKey(KeyEventArgs e)
        {
            return e.Key == Key.System ? e.SystemKey : e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key;
        }

        public bool Equals(Hotkey other)
        {
            return Modifiers == other.Modifiers && Key == other.Key && Wheel == other.Wheel;
        }

        public override bool Equals(object obj) { return obj is Hotkey other && Equals(other); }
        public override int GetHashCode() { return ((int)Key * 397) ^ ((int)Modifiers * 31) ^ Wheel; }
    }

    /// <summary>操作とホットキーの対応表。1つの操作に2つまで割り当てられる</summary>
    internal sealed class HotkeyMap
    {
        public const int SlotCount = 2;

        private static readonly Dictionary<PlayerAction, string[]> _defaults = new Dictionary<PlayerAction, string[]>
        {
            { PlayerAction.PlayPause, new[] { "Space" } },
            { PlayerAction.Reverse, new[] { "R" } },
            { PlayerAction.SeekForwardShort, new[] { "Right" } },
            { PlayerAction.SeekBackShort, new[] { "Left" } },
            { PlayerAction.SeekForwardMiddle, new[] { "Ctrl+Right" } },
            { PlayerAction.SeekBackMiddle, new[] { "Ctrl+Left" } },
            { PlayerAction.SeekForwardLong, new[] { "Alt+Right" } },
            { PlayerAction.SeekBackLong, new[] { "Alt+Left" } },
            { PlayerAction.StepForward, new[] { "Shift+Right", "Shift+WheelDown" } },
            { PlayerAction.StepBack, new[] { "Shift+Left", "Shift+WheelUp" } },
            { PlayerAction.StepForward10, new[] { "Ctrl+Shift+Right" } },
            { PlayerAction.StepBack10, new[] { "Ctrl+Shift+Left" } },
            { PlayerAction.GoToStart, new[] { "Home" } },
            { PlayerAction.GoToEnd, new[] { "End" } },
            { PlayerAction.SpeedReset, new[] { "Z" } },
            { PlayerAction.SpeedDown, new[] { "X" } },
            { PlayerAction.SpeedUp, new[] { "C" } },
            { PlayerAction.SpeedPresetUp, new[] { "Up" } },
            { PlayerAction.SpeedPresetDown, new[] { "Down" } },
            { PlayerAction.VolumeUp, new[] { "WheelUp" } },
            { PlayerAction.VolumeDown, new[] { "WheelDown" } },
            { PlayerAction.Mute, new[] { "M" } },
            { PlayerAction.Loop, new[] { "L" } },
            { PlayerAction.SaveSnapshot, new[] { "Ctrl+Shift+C" } },
            { PlayerAction.CopyImage, new[] { "Ctrl+C" } },
            { PlayerAction.Fullscreen, new[] { "F", "F11" } },
            { PlayerAction.ExitFullscreen, new[] { "Escape" } },
            { PlayerAction.Scale50, new[] { "D5", "NumPad5" } },
            { PlayerAction.Scale100, new[] { "D1", "NumPad1" } },
            { PlayerAction.Scale200, new[] { "D2", "NumPad2" } },
            { PlayerAction.ZoomIn, new[] { "Ctrl+WheelUp" } },
            { PlayerAction.ZoomOut, new[] { "Ctrl+WheelDown" } },
            { PlayerAction.OpenFile, new[] { "Ctrl+O" } },
            { PlayerAction.OpenSettings, new string[0] },
        };

        private readonly Dictionary<PlayerAction, Hotkey?[]> _keys = new Dictionary<PlayerAction, Hotkey?[]>();

        /// <summary>初期値の対応表を作る</summary>
        public HotkeyMap()
        {
            foreach (KeyValuePair<PlayerAction, string[]> pair in _defaults)
            {
                _keys[pair.Key] = Parse(pair.Value);
            }
        }

        public static IEnumerable<PlayerAction> Actions => _defaults.Keys;

        /// <summary>設定ファイルの内容から作る。書かれていない操作は初期値、空の一覧なら「割り当てなし」</summary>
        public static HotkeyMap FromSettings(IDictionary<string, List<string>> saved)
        {
            var map = new HotkeyMap();
            if (saved == null)
            {
                return map;
            }
            var written = new List<PlayerAction>();
            foreach (KeyValuePair<string, List<string>> pair in saved)
            {
                if (pair.Value != null && Enum.TryParse(pair.Key, out PlayerAction action) && _defaults.ContainsKey(action))
                {
                    map._keys[action] = Parse(pair.Value);
                    written.Add(action);
                }
            }
            // 新しい版で増えた操作の初期値が、すでに使われているキーと重なったら、設定してあるほうを残す
            foreach (PlayerAction action in Actions.Except(written))
            {
                for (int i = 0; i < SlotCount; i++)
                {
                    if (map._keys[action][i] is Hotkey key && written.Any(w => map._keys[w].Contains(key)))
                    {
                        map._keys[action][i] = null;
                    }
                }
            }
            return map;
        }

        public Dictionary<string, List<string>> ToSettings()
        {
            return _keys.ToDictionary(p => p.Key.ToString(),
                p => p.Value.Where(k => k.HasValue).Select(k => k.Value.ToSetting()).ToList());
        }

        private static Hotkey?[] Parse(IEnumerable<string> texts)
        {
            var keys = new Hotkey?[SlotCount];
            int n = 0;
            foreach (string text in texts)
            {
                if (n < SlotCount && Hotkey.TryParse(text, out Hotkey key))
                {
                    keys[n++] = key;
                }
            }
            return keys;
        }

        public Hotkey? Get(PlayerAction action, int slot)
        {
            return _keys[action][slot];
        }

        /// <summary>割り当てる。同じキーが別の場所で使われていたら、そちらは外して、その操作を返す(1つのキーで2つ動かないように)</summary>
        public PlayerAction? Set(PlayerAction action, int slot, Hotkey? key)
        {
            PlayerAction? taken = null;
            if (key.HasValue)
            {
                foreach (KeyValuePair<PlayerAction, Hotkey?[]> pair in _keys)
                {
                    for (int i = 0; i < SlotCount; i++)
                    {
                        if (Nullable.Equals(pair.Value[i], key))
                        {
                            pair.Value[i] = null;
                            if (pair.Key != action)
                            {
                                taken = pair.Key;
                            }
                        }
                    }
                }
            }
            _keys[action][slot] = key;
            return taken;
        }

        public bool TryFind(Hotkey key, out PlayerAction action)
        {
            foreach (KeyValuePair<PlayerAction, Hotkey?[]> pair in _keys)
            {
                if (pair.Value.Contains(key))
                {
                    action = pair.Key;
                    return true;
                }
            }
            action = default(PlayerAction);
            return false;
        }

        /// <summary>画面の案内に出す文字(例: 「F / F11」)。割り当てがなければ空</summary>
        public string Describe(PlayerAction action)
        {
            return string.Join(" / ", _keys[action].Where(k => k.HasValue).Select(k => k.Value.ToString()));
        }
    }
}
