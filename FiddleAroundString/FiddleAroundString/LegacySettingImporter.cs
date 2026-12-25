using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using StandardTemplate;

namespace FiddleAroundString
{
    /// <summary>
    /// タブ別に分かれていた頃の設定(ファイル抽出・HTML抽出)を、全タブ共通の形式にして取り込む。
    ///
    /// ・取り込むのは、データ保存先の直下に設定(*.json)がまだ1つも無いときだけ。
    /// ・読む場所はタブごとに、データ保存先の「TrimFileData」「TrimHtmlData」フォルダ。そこに無ければ
    ///   旧アプリの既定の保存先(%LOCALAPPDATA%\TrimFileData\ と %LOCALAPPDATA%\TrimHtmlData\)。
    /// ・キーの「Common|」をタブ名に置き換える。2つのタブの既定の設定は FiddleAroundString.json の1つにまとめ、
    ///   名前を付けた設定は同じ相対パスで作る(両方のタブに同じ名前があれば、それもまとめる)。
    /// ・元のファイルは読むだけで、消したり書き換えたりしない。
    /// </summary>
    internal static class LegacySettingImporter
    {
        public const String TrimFileDataSection = "TrimFileData";
        public const String TrimHtmlDataSection = "TrimHtmlData";

        private const String _oldSection = "Common";

        // 旧アプリの既定の保存先(%LOCALAPPDATA%\<旧アプリ名>)
        public static String GetLegacyDefaultFolder(String legacyAppName)
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), legacyAppName);
        }

        // プロファイル一覧の名前(データ保存先からの相対パス)が、タブ別フォルダの中のものか
        public static Boolean IsTabFolderProfile(String profileName)
        {
            return profileName.StartsWith(TrimFileDataSection + "\\", StringComparison.OrdinalIgnoreCase)
                || profileName.StartsWith(TrimHtmlDataSection + "\\", StringComparison.OrdinalIgnoreCase);
        }

        // getOldAppFolderは旧アプリの保存先を返す処理(nullなら旧アプリの保存先は見ない)。作った設定ファイルの数を返す
        public static int ImportIfNoSettings(String dataFolder, Func<String, String> getOldAppFolder)
        {
            try
            {
                if (Directory.Exists(dataFolder) && GetJsonFiles(dataFolder, SearchOption.TopDirectoryOnly).Length > 0)
                {
                    return 0;
                }

                // 作る設定ファイル(相対パス) → 中身
                var profiles = new Dictionary<String, GenericProfile>(StringComparer.OrdinalIgnoreCase);
                foreach (String section in new[] { TrimFileDataSection, TrimHtmlDataSection })
                {
                    String folder = Path.Combine(dataFolder, section);
                    if ((!Directory.Exists(folder) || GetJsonFiles(folder, SearchOption.AllDirectories).Length == 0) && getOldAppFolder != null)
                    {
                        folder = getOldAppFolder(section);
                    }
                    if (Directory.Exists(folder))
                    {
                        AddProfiles(profiles, folder, section);
                    }
                }

                foreach (KeyValuePair<String, GenericProfile> profile in profiles)
                {
                    String path = Path.Combine(dataFolder, profile.Key);
                    if (File.Exists(path))
                    {
                        continue;
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    JsonFileStorage.Save(path, profile.Value);
                }
                return profiles.Count;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
            {
                // 取り込めなくても起動は止めない
                return 0;
            }
        }

        // 検索パターン"*.json"は".jsonx"のような長い拡張子にも一致することがあるので、拡張子は自分で確かめる
        private static String[] GetJsonFiles(String folder, SearchOption option)
        {
            return Directory.GetFiles(folder, "*.json", option)
                .Where(path => Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase))
                .ToArray();
        }

        private static void AddProfiles(Dictionary<String, GenericProfile> profiles, String folder, String section)
        {
            int prefixLength = Path.GetFullPath(folder).TrimEnd('\\').Length + 1;
            foreach (String sourcePath in GetJsonFiles(folder, SearchOption.AllDirectories))
            {
                GenericProfile source = JsonFileStorage.Load<GenericProfile>(sourcePath);
                if (source == null)
                {
                    continue;
                }

                String name = Path.GetFullPath(sourcePath).Substring(prefixLength);
                // タブの既定の設定(TrimFileData.json等)は、アプリの既定の設定にする
                if (name.Equals(section + ".json", StringComparison.OrdinalIgnoreCase))
                {
                    name = MainWindow.SettingFileName;
                }

                GenericProfile destination;
                if (!profiles.TryGetValue(name, out destination))
                {
                    destination = new GenericProfile();
                    profiles.Add(name, destination);
                }

                String oldPrefix = GenericProfile.MakeKey(_oldSection, "");
                foreach (KeyValuePair<String, String> value in source.Values)
                {
                    if (value.Key.StartsWith(oldPrefix, StringComparison.Ordinal))
                    {
                        destination.Values[GenericProfile.MakeKey(section, value.Key.Substring(oldPrefix.Length))] = value.Value;
                    }
                }
            }
        }
    }
}
