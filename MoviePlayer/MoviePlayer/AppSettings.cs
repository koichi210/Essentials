using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json;

namespace MoviePlayer
{
    /// <summary>前回の設定(データ保存先フォルダのsettings.json。置き場はUserDataLocationが決める)</summary>
    internal sealed class AppSettings
    {
        public const string FileName = "settings.json";
        public const double MaxVolume = 200;
        public const int DefaultSeekShort = 10;
        public const int DefaultSeekMiddle = 30;
        public const int DefaultSeekLong = 300;

        public bool Loop { get; set; }
        public double Speed { get; set; } = 1.0;
        /// <summary>音量(%)。100を超えると、元の音より大きくする</summary>
        public double Volume { get; set; } = 80;
        public string LastFolder { get; set; } = "";
        /// <summary>送り・戻しで動く秒数(短い・中くらい・長い)</summary>
        public int SeekShortSeconds { get; set; } = DefaultSeekShort;
        public int SeekMiddleSeconds { get; set; } = DefaultSeekMiddle;
        public int SeekLongSeconds { get; set; } = DefaultSeekLong;
        /// <summary>スナップショットの保存先。空なら動画と同じフォルダ</summary>
        public string SnapshotFolder { get; set; } = "";
        /// <summary>ホットキー(操作の名前 → キーの一覧)。null なら全部初期値</summary>
        public Dictionary<string, List<string>> Hotkeys { get; set; }

        public static AppSettings Load(string filePath)
        {
            try
            {
                if (File.Exists(filePath))
                {
                    return JsonConvert.DeserializeObject<AppSettings>(File.ReadAllText(filePath, Encoding.UTF8)) ?? new AppSettings();
                }
            }
            catch (Exception ex) when (ex is IOException || ex is JsonException || ex is UnauthorizedAccessException)
            {
                // 壊れていたら既定値で起動する(設定は次回終了時に上書きされる)
            }
            return new AppSettings();
        }

        public void Save(string filePath)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(filePath));
            File.WriteAllText(filePath, JsonConvert.SerializeObject(this, Formatting.Indented), Encoding.UTF8);
        }
    }
}
