using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace EpubImageConverter
{
    /// <summary>
    /// 右クリックメニュー(ShellMenu.json)から呼ばれたときの引数。
    /// EpubImageConverter.exe open|topng|toepub "パス" "パス"…。引数なしは普通に起動する。
    /// open は画面を開いてパスを変換元に並べるだけ、topng・toepub は画面を開いて、確認なしですぐ変換を始める。
    /// (コマンドラインの /toepub /topng /autorun などは、MainWindow.ApplyCommandLine が別に受け付ける)
    /// </summary>
    internal sealed class LaunchArguments
    {
        public const string Open = "open";
        public const string ToPng = "topng";
        public const string ToEpub = "toepub";

        /// <summary>open・topng・toepub。右クリックからでなければ null</summary>
        public string Verb { get; private set; }
        public List<string> Paths { get; set; } = new List<string>();

        public bool FromContextMenu
        {
            get { return Verb != null; }
        }

        public static bool IsVerb(string text)
        {
            return text == Open || text == ToPng || text == ToEpub;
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
        /// 変換の向き。topng・toepub は名前どおり。open は渡されたファイルから決める
        /// (.epub があれば EPUB → PNG、zip・cbz・画像があれば 画像 → EPUB。フォルダだけなら決められないので null =前回の向きのまま)
        /// </summary>
        public ConvertDirection? ResolveDirection()
        {
            if (Verb == ToPng)
            {
                return ConvertDirection.EpubToImages;
            }
            if (Verb == ToEpub)
            {
                return ConvertDirection.ImagesToEpub;
            }

            List<string> files = Paths.Where(p => !Directory.Exists(p)).ToList();
            if (files.Any(EpubConverter.IsEpub))
            {
                return ConvertDirection.EpubToImages;
            }
            if (files.Any(p => ImageEpubConverter.IsArchive(p) || ImageEpubConverter.IsImage(p)))
            {
                return ConvertDirection.ImagesToEpub;
            }
            return null;
        }

        /// <summary>画面を開いたらすぐ変換を始めるか</summary>
        public bool StartsImmediately
        {
            get { return Verb == ToPng || Verb == ToEpub; }
        }
    }
}
