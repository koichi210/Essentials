using System;
using System.IO;
using System.Text;
using Newtonsoft.Json;

namespace ZipTool
{
    /// <summary>圧縮率(.NET の CompressionLevel の3段階に対応)</summary>
    internal enum ZipLevel
    {
        Fast = 0,
        Normal = 1,
        Max = 2,
    }

    /// <summary>前回の設定(データ保存先フォルダのsettings.json。置き場はUserDataLocationが決める)</summary>
    internal sealed class AppSettings
    {
        public const string FileName = "settings.json";

        public ZipLevel Level { get; set; } = ZipLevel.Normal;
        /// <summary>複数選択したとき、1つのzipにまとめるか(false=個別)</summary>
        public bool Bundle { get; set; }
        /// <summary>圧縮の出力先を指定するか(false=元と同じ場所)</summary>
        public bool CompressToCustomFolder { get; set; }
        public string CompressFolder { get; set; } = "";
        /// <summary>解凍先を指定するか(false=zipと同じ場所)</summary>
        public bool ExtractToCustomFolder { get; set; }
        public string ExtractFolder { get; set; } = "";
        /// <summary>zip名のフォルダを作って展開するか</summary>
        public bool ExtractIntoNamedFolder { get; set; } = true;
        /// <summary>右クリックから開いたとき、処理が成功したら画面を閉じるか</summary>
        public bool CloseWhenDone { get; set; } = true;
        /// <summary>ビューアの右側のサムネイル(プレビュー)を出すか</summary>
        public bool ShowPreview { get; set; } = true;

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
