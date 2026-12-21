using System;
using System.IO;
using System.Text;
using Newtonsoft.Json;

namespace MoviePlayer
{
    /// <summary>前回の設定(データ保存先フォルダのsettings.json。置き場はUserDataLocationが決める)</summary>
    internal sealed class AppSettings
    {
        public const string FileName = "settings.json";

        public bool Loop { get; set; }
        public double Speed { get; set; } = 1.0;
        public double Volume { get; set; } = 80;
        public string LastFolder { get; set; } = "";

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
