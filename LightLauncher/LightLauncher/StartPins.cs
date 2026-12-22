using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Launcher.Services;

namespace LightLauncher
{
    /// <summary>スタートメニューにピン留めされている1件</summary>
    internal sealed class StartPin
    {
        public string Name { get; init; }

        /// <summary>launcher.json に書くリンク先(ショートカットのパス。%VAR% 入りのまま / ストアアプリは shell:AppsFolder\…)</summary>
        public string Path { get; init; }

        /// <summary>リンク先が見つからない(アンインストール済みなど)</summary>
        public bool IsMissing { get; init; }
    }

    /// <summary>
    /// スタートメニューのピン留めを読む。ピン留めの保存ファイル(start2.bin)は暗号化されているので直接は読まず、
    /// Windows 標準の Export-StartLayout が書き出す JSON(Windows 11)を使う。
    /// </summary>
    internal static class StartPins
    {
        private const string AppsFolder = @"shell:AppsFolder\";
        private const int ExportTimeoutMs = 60 * 1000;

        /// <summary>ピン留めの一覧を読む(数秒かかる)。読めなければ理由付きの ConfigException</summary>
        public static List<StartPin> Load()
        {
            return Parse(Export()).Select(Resolve).ToList();
        }

        /// <summary>Export-StartLayout の JSON から、リンク先を並び順どおりに取り出す(同じものは1回だけ)</summary>
        public static List<string> Parse(string json)
        {
            JsonNode root;
            try
            {
                root = JsonNode.Parse(json);
            }
            catch (JsonException)
            {
                // Windows 10 は XML で書き出す
                throw new ConfigException("ピン留めの一覧を読み取れませんでした（Windows 11 で使える機能です）。");
            }
            var paths = new List<string>();
            Collect(root, paths);
            return paths.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        // フォルダにまとめたピン留めなど、入れ子になっていても拾えるように全体をたどる
        private static void Collect(JsonNode node, List<string> paths)
        {
            if (node is JsonArray array)
            {
                foreach (JsonNode child in array)
                {
                    Collect(child, paths);
                }
            }
            else if (node is JsonObject obj)
            {
                foreach (var pair in obj)
                {
                    string value = pair.Value is JsonValue ? ConfigService.Str(pair.Value).Trim() : "";
                    if (value.Length == 0)
                    {
                        Collect(pair.Value, paths);
                    }
                    else if (pair.Key == "desktopAppLink")
                    {
                        paths.Add(value);
                    }
                    else if (pair.Key == "packagedAppId" || pair.Key == "desktopAppId")
                    {
                        paths.Add(AppsFolder + value);
                    }
                }
            }
        }

        /// <summary>登録済みかどうかを比べるための形(%VAR% を展開し、前後の "..." を外す)</summary>
        public static string Normalize(string path)
        {
            return ConfigService.ExpandEnv(ConfigService.StripQuotes(path)).TrimEnd('\\').ToUpperInvariant();
        }

        /// <summary>エクスプローラーに出る名前を調べる(「電卓」など)</summary>
        public static StartPin Resolve(string path)
        {
            string name = DisplayName(ConfigService.ExpandEnv(path));
            return new StartPin
            {
                Path = path,
                Name = StripLinkExtension(name ?? path.Split('\\').Last()),
                IsMissing = name == null,
            };
        }

        private static string StripLinkExtension(string name)
        {
            foreach (string ext in new[] { ".lnk", ".url" })
            {
                if (name.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                {
                    return name.Substring(0, name.Length - ext.Length);
                }
            }
            return name;
        }

        private static string Export()
        {
            string file = Path.Combine(Path.GetTempPath(), "LightLauncher-start-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                var info = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
                info.ArgumentList.Add("-NoProfile");
                info.ArgumentList.Add("-NonInteractive");
                info.ArgumentList.Add("-Command");
                info.ArgumentList.Add("$ErrorActionPreference='Stop'; Export-StartLayout -Path '" + file.Replace("'", "''") + "'");
                using Process process = Process.Start(info);
                if (!process.WaitForExit(ExportTimeoutMs))
                {
                    process.Kill();
                    process.WaitForExit(3000);
                    throw new ConfigException("Windows からピン留めの一覧が返ってきませんでした。少し待ってから、もう一度試してください。");
                }
                if (process.ExitCode != 0 || !File.Exists(file))
                {
                    throw new ConfigException("Windows からピン留めの一覧を書き出せませんでした。");
                }
                return File.ReadAllText(file);
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                throw new ConfigException("ピン留めの一覧を書き出せませんでした: " + ex.Message);
            }
            finally
            {
                try
                {
                    File.Delete(file); // 上で名前を決めた、自分の一時ファイルだけ
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    // 一時ファイルが残っても困らない
                }
            }
        }

        private static string DisplayName(string target)
        {
            if (SHParseDisplayName(target, IntPtr.Zero, out IntPtr pidl, 0, out _) != 0)
            {
                return null;
            }
            try
            {
                if (SHGetNameFromIDList(pidl, 0, out IntPtr text) != 0) // 0 = SIGDN_NORMALDISPLAY
                {
                    return null;
                }
                string name = Marshal.PtrToStringUni(text);
                Marshal.FreeCoTaskMem(text);
                return string.IsNullOrWhiteSpace(name) ? null : name;
            }
            finally
            {
                Marshal.FreeCoTaskMem(pidl);
            }
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHParseDisplayName(string name, IntPtr bindContext, out IntPtr pidl, uint attributesIn, out uint attributesOut);

        [DllImport("shell32.dll")]
        private static extern int SHGetNameFromIDList(IntPtr pidl, uint form, out IntPtr name);
    }
}
