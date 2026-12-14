using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;

namespace EpubImageConverter
{
    /// <summary>変換の向き</summary>
    internal enum ConvertDirection
    {
        // EPUB → 本ごとのフォルダのPNG
        EpubToImages,
        // 画像(PNG/JPEG)のフォルダ・zip → 1ファイルのEPUB
        ImagesToEpub,
    }

    /// <summary>前回の入力内容(データ保存先フォルダのsettings.json。置き場はUserDataLocationが決める)</summary>
    internal sealed class AppSettings
    {
        public const string FileName = "settings.json";

        [JsonConverter(typeof(StringEnumConverter))]
        public ConvertDirection Direction { get; set; } = ConvertDirection.EpubToImages;
        // EPUB → PNG の変換元と出力先(以前のEpubToPngの設定をそのまま引き継ぐため、名前は変えない)
        public List<string> Sources { get; set; } = new List<string>();
        public string OutputFolder { get; set; } = "";
        // 画像 → EPUB の変換元と出力先
        public List<string> ImageSources { get; set; } = new List<string>();
        public string EpubOutputFolder { get; set; } = "";
        public bool IncludeSubfolders { get; set; } = true;
        public bool Overwrite { get; set; }
        // 画像 → EPUB: 右から左に読む本(縦書き・漫画)にするか
        public bool RightToLeft { get; set; } = true;
        public int PageWidth { get; set; } = 1200;
        public int PageHeight { get; set; } = 1700;
        public int FontSize { get; set; } = 36;
        public int Margin { get; set; } = 72;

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
