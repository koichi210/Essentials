using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Launcher.Services;
using LightLauncher.Gesture;

namespace LightLauncher
{
    /// <summary>
    /// この PC だけの設定(共有の launcher.json には MagicLauncher に無い値を書き足さないので、別のファイルに置く)。
    /// 置き場: %LOCALAPPDATA%\LightLauncher\settings.json(環境変数 LIGHTLAUNCHER_DATA があればその下。動作確認用)。
    /// 手で書き換えてもよい。知らない値はそのまま残す。
    /// </summary>
    internal sealed class LocalSettings
    {
        public const string DefaultHotkey = "Ctrl+Alt+Space";

        private readonly string _filePath;
        private JsonObject _data;

        public LocalSettings() : this(Path.Combine(DataDir, "settings.json"))
        {
        }

        public LocalSettings(string filePath)
        {
            _filePath = filePath;
            try
            {
                _data = JsonNode.Parse(File.ReadAllText(_filePath, Encoding.UTF8).TrimStart('﻿')) as JsonObject;
            }
            catch (Exception)
            {
                // 無い・壊れている → 既定値から
            }
            _data ??= new JsonObject();
        }

        public static string DataDir
        {
            get
            {
                string env = Environment.GetEnvironmentVariable("LIGHTLAUNCHER_DATA");
                return string.IsNullOrEmpty(env)
                    ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LightLauncher")
                    : env;
            }
        }

        public string FilePath => _filePath;

        /// <summary>まだファイルが無ければ、手で書き換えられるよう既定値を書いておく</summary>
        public void WriteDefaultsIfMissing()
        {
            if (File.Exists(_filePath))
            {
                return;
            }
            _data["gesture"] = Gesture;
            _data["hideOnDeactivate"] = HideOnDeactivate;
            _data["hideAfterLaunch"] = HideAfterLaunch;
            _data["hotkey"] = Hotkey;
            _data["gestureExcludeProcesses"] = new JsonArray(GestureExcludeProcesses.Select(p => (JsonNode)p).ToArray());
            Save();
        }

        /// <summary>右ボタンでジェスチャー(時計回りの円・記録した形)を描いたら出す</summary>
        public bool Gesture
        {
            get => GetBool("gesture", true);
            set => Set("gesture", value);
        }

        /// <summary>ほかの窓をクリックしたら隠す</summary>
        public bool HideOnDeactivate
        {
            get => GetBool("hideOnDeactivate", true);
            set => Set("hideOnDeactivate", value);
        }

        /// <summary>項目を起動したら隠す(Ctrl を押しながらだと隠さない)</summary>
        public bool HideAfterLaunch
        {
            get => GetBool("hideAfterLaunch", true);
            set => Set("hideAfterLaunch", value);
        }

        /// <summary>出し入れのショートカットキー(例: Ctrl+Alt+Space。空なら使わない)。管理者のアプリの上などジェスチャーが届かない所用</summary>
        public string Hotkey
        {
            get => _data.TryGetPropertyValue("hotkey", out JsonNode v) ? ConfigService.Str(v).Trim() : DefaultHotkey;
            set => Set("hotkey", value ?? "");
        }

        /// <summary>ホットキー(どのアプリを使っていても、キーで exe・bat を起動する)。ファイルには [ { "key": 押すキー, "path": 起動するもの }, … ] で書く</summary>
        public IReadOnlyList<LaunchHotkey> LaunchHotkeys
        {
            get
            {
                var result = new List<LaunchHotkey>();
                if (_data["launchHotkeys"] is JsonArray array)
                {
                    foreach (JsonObject obj in array.OfType<JsonObject>())
                    {
                        string path = ConfigService.Str(obj["path"]).Trim();
                        if (path.Length > 0)
                        {
                            result.Add(new LaunchHotkey(ConfigService.Str(obj["key"]).Trim(), path));
                        }
                    }
                }
                return result;
            }
            set => Set("launchHotkeys", new JsonArray(value.Select(h => (JsonNode)new JsonObject { ["key"] = h.Key, ["path"] = h.Path }).ToArray()));
        }

        /// <summary>この exe 名(例: game.exe)の窓の上ではジェスチャーを見ない</summary>
        public List<string> GestureExcludeProcesses
        {
            get => ConfigService.CleanTags(_data["gestureExcludeProcesses"]);
        }

        /// <summary>
        /// 記録したジェスチャー。null なら時計回りの円。
        /// ファイルには { "closed": 閉じた形か, "samples": [ "x,y x,y …", … ] }(1回分を1行の文字に)で書く
        /// </summary>
        public StrokeTemplate GestureStroke
        {
            get
            {
                if (_data["gestureStroke"] is not JsonObject obj || obj["samples"] is not JsonArray array)
                {
                    return null;
                }
                var samples = new List<PointF[]>();
                foreach (JsonNode node in array)
                {
                    PointF[] sample = StrokeTemplate.Parse(ConfigService.Str(node));
                    if (sample != null)
                    {
                        samples.Add(sample);
                    }
                }
                bool closed = obj["closed"] is JsonValue c && c.GetValueKind() == JsonValueKind.True;
                return samples.Count == 0 ? null : new StrokeTemplate(samples, closed);
            }
            set
            {
                if (value == null || value.Samples.Count == 0)
                {
                    if (_data.Remove("gestureStroke"))
                    {
                        Save();
                    }
                    return;
                }
                Set("gestureStroke", new JsonObject
                {
                    ["closed"] = value.Closed,
                    ["samples"] = new JsonArray(value.Samples.Select(s => (JsonNode)StrokeTemplate.Format(s)).ToArray()),
                });
            }
        }

        /// <summary>窓の大きさ(96dpi のときのピクセル。0 なら既定)</summary>
        public int Width
        {
            get => GetInt("width", 0);
            set => Set("width", value);
        }

        public int Height
        {
            get => GetInt("height", 0);
            set => Set("height", value);
        }

        // ---------------------------------------------------------------- セクションの開閉

        public bool IsExpanded(string key) => !Collapsed().Contains(key);

        public void SetExpanded(string key, bool expanded)
        {
            List<string> collapsed = Collapsed();
            bool changed = expanded ? collapsed.Remove(key) : !collapsed.Contains(key);
            if (!changed)
            {
                return;
            }
            if (!expanded)
            {
                collapsed.Add(key);
            }
            Set("collapsed", new JsonArray(collapsed.OrderBy(k => k, StringComparer.Ordinal).Select(k => (JsonNode)k).ToArray()));
        }

        /// <summary>セクションの名前を変えたとき、閉じている状態を引き継ぐ</summary>
        public void Rename(string from, string to)
        {
            if (!IsExpanded(from))
            {
                SetExpanded(from, true);
                SetExpanded(to, false);
            }
        }

        // タグなしの仮の名前(\u0000 入り)もそのまま覚える
        private List<string> Collapsed()
        {
            var result = new List<string>();
            if (_data["collapsed"] is JsonArray array)
            {
                foreach (JsonNode node in array)
                {
                    if (node is JsonValue v && v.GetValueKind() == JsonValueKind.String && !result.Contains(v.GetValue<string>()))
                    {
                        result.Add(v.GetValue<string>());
                    }
                }
            }
            return result;
        }

        // ---------------------------------------------------------------- 読み書き

        private bool GetBool(string key, bool fallback)
        {
            return _data[key] is JsonValue v && (v.GetValueKind() == JsonValueKind.True || v.GetValueKind() == JsonValueKind.False)
                ? v.GetValue<bool>()
                : fallback;
        }

        private int GetInt(string key, int fallback)
        {
            return _data[key] is JsonValue v && v.TryGetValue(out int n) ? n : fallback;
        }

        private void Set(string key, JsonNode value)
        {
            _data[key] = value;
            Save();
        }

        private void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_filePath));
                File.WriteAllText(_filePath, JsJson.StringifyIndented(_data) + "\n", new UTF8Encoding(false));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // 覚えられないだけなので、画面の操作は止めない
            }
        }
    }
}
