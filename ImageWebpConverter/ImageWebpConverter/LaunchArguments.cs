using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ImageWebpConverter
{
    /// <summary>
    /// 右クリックメニュー(ShellMenu.json)から呼ばれたときの引数。
    /// ImageWebpConverter.exe open|towebp|topng "パス" "パス"…。引数なしは普通に起動する。
    /// open は画面を開いてパスを変換元に並べるだけ、towebp・topng は画面を開いて、確認なしですぐ変換を始める
    /// </summary>
    internal sealed class LaunchArguments
    {
        public const string Open = "open";
        public const string ToWebp = "towebp";
        public const string ToPng = "topng";

        /// <summary>open・towebp・topng。右クリックからでなければ null</summary>
        public string Verb { get; private set; }
        public List<string> Paths { get; set; } = new List<string>();

        public bool FromContextMenu
        {
            get { return Verb != null; }
        }

        public static bool IsVerb(string text)
        {
            return text == Open || text == ToWebp || text == ToPng;
        }

        public static LaunchArguments Parse(string[] args)
        {
            var result = new LaunchArguments();
            if (args != null && args.Length > 0 && IsVerb(args[0]))
            {
                result.Verb = args[0];
                result.Paths = args.Skip(1).Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
            }
            return result;
        }

        /// <summary>
        /// 変換の向き。towebp・topng は名前どおり。open は渡されたファイルから決める
        /// (WebP だけなら PNG へ、PNG/JPEG があれば WebP へ。フォルダ・zip だけなら決められないので null =前回の設定のまま)
        /// </summary>
        public ConvertMode? ResolveMode()
        {
            if (Verb == ToWebp)
            {
                return ConvertMode.ToWebp;
            }
            if (Verb == ToPng)
            {
                return ConvertMode.ToPng;
            }

            List<string> files = Paths.Where(p => !Directory.Exists(p) && !ImageConverter.IsZip(p)).ToList();
            if (files.Any(p => ImageConverter.IsImage(p, ConvertMode.ToWebp)))
            {
                return ConvertMode.ToWebp;
            }
            if (files.Any(p => ImageConverter.IsImage(p, ConvertMode.ToPng)))
            {
                return ConvertMode.ToPng;
            }
            return null;
        }

        /// <summary>画面を開いたらすぐ変換を始めるか</summary>
        public bool StartsImmediately
        {
            get { return Verb == ToWebp || Verb == ToPng; }
        }
    }
}
