using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace EpubImageConverter
{
    internal enum PageKind
    {
        // 画像1枚だけのページ。中の画像を元の解像度のまま取り出す
        Image,
        // 文字の流れるページ(リフロー)。決めたページの大きさで組版して、何ページかに分けて撮る
        Flowing,
        // 固定レイアウトのページ。そのページが決めている大きさ(viewport)で1枚だけ撮る
        Fixed,
    }

    internal sealed class EpubPage
    {
        // 読む順(spine)のページのzip内パス(例: OEBPS/text/p-001.xhtml)
        public string ContentPath { get; set; }
        public PageKind Kind { get; set; }
        // Kind=Image のとき、取り出す画像のzip内パス
        public string ImagePath { get; set; }
        // Kind=Fixed のとき、ページの大きさ(わからなければ0)
        public int ViewportWidth { get; set; }
        public int ViewportHeight { get; set; }
    }

    /// <summary>
    /// EPUB(中身はzip)の読む順(spine)をたどって、各ページを「画像だけのページ」「文字のページ」「固定レイアウトのページ」に振り分ける。
    /// 画像だけのページは中の画像を取り出せば元の画質のまま1ページになるので、描画しない。
    /// XHTMLとして読めないページは、中身を推測せず「文字のページ」としてブラウザに任せる
    /// </summary>
    internal sealed class EpubBook
    {
        private const string _opfNamespace = "http://www.idpf.org/2007/opf";
        private const string _xlinkNamespace = "http://www.w3.org/1999/xlink";

        // 「文字がない」とみなす空白(全角スペース・改行なしスペースを含む)
        private static readonly char[] _blankChars = { ' ', '\t', '\r', '\n', '　', ' ', '​', '﻿' };
        private static readonly Regex _viewportPattern = new Regex(@"(width|height)\s*=\s*(\d+)", RegexOptions.IgnoreCase);

        public string Title { get; private set; }
        public List<EpubPage> Pages { get; } = new List<EpubPage>();

        public static EpubBook Read(ZipArchive zip)
        {
            var entries = new ZipLookup(zip);
            string opfPath = FindPackagePath(entries);
            XDocument opf = LoadXml(entries.Get(opfPath));
            if (opf == null)
            {
                throw new InvalidDataException("目次ファイル(" + opfPath + ")が読めません");
            }

            string opfFolder = GetFolder(opfPath);
            XElement package = opf.Root;
            var book = new EpubBook
            {
                Title = package.Descendants().FirstOrDefault(e => e.Name.LocalName == "title")?.Value.Trim(),
            };

            bool bookIsFixed = IsFixedLayoutBook(package);
            var manifest = new Dictionary<string, ManifestItem>(StringComparer.Ordinal);
            XElement manifestElement = package.Elements().FirstOrDefault(e => e.Name.LocalName == "manifest");
            if (manifestElement != null)
            {
                foreach (XElement item in manifestElement.Elements().Where(e => e.Name.LocalName == "item"))
                {
                    string id = (string)item.Attribute("id");
                    string href = (string)item.Attribute("href");
                    if (id == null || href == null || manifest.ContainsKey(id))
                    {
                        continue;
                    }
                    manifest.Add(id, new ManifestItem
                    {
                        Path = ResolvePath(opfFolder, href),
                        MediaType = ((string)item.Attribute("media-type") ?? "").Trim().ToLowerInvariant(),
                    });
                }
            }

            XElement spine = package.Elements().FirstOrDefault(e => e.Name.LocalName == "spine");
            if (spine == null)
            {
                throw new InvalidDataException("読む順(spine)が書かれていません");
            }
            foreach (XElement itemref in spine.Elements().Where(e => e.Name.LocalName == "itemref"))
            {
                ManifestItem item;
                string idref = (string)itemref.Attribute("idref");
                if (idref == null || !manifest.TryGetValue(idref, out item) || entries.Get(item.Path) == null)
                {
                    continue;
                }

                string properties = (string)itemref.Attribute("properties") ?? "";
                bool isFixed = bookIsFixed;
                if (properties.Contains("rendition:layout-pre-paginated"))
                {
                    isFixed = true;
                }
                else if (properties.Contains("rendition:layout-reflowable"))
                {
                    isFixed = false;
                }
                book.Pages.Add(ClassifyPage(entries, item, isFixed));
            }

            if (book.Pages.Count == 0)
            {
                throw new InvalidDataException("ページが1つもありません");
            }
            return book;
        }

        private static EpubPage ClassifyPage(ZipLookup entries, ManifestItem item, bool isFixed)
        {
            // パスはzipの中の実際の綴り(大文字小文字)にそろえておく
            string contentPath = entries.Get(item.Path).FullName;
            var page = new EpubPage { ContentPath = contentPath, Kind = isFixed ? PageKind.Fixed : PageKind.Flowing };

            // 読む順に画像ファイルが直接並んでいる本もある
            if (item.MediaType.StartsWith("image/") && item.MediaType != "image/svg+xml")
            {
                page.Kind = PageKind.Image;
                page.ImagePath = contentPath;
                return page;
            }

            XDocument document = LoadXml(entries.Get(contentPath));
            if (document == null)
            {
                return page;
            }

            XElement head = document.Root.Elements().FirstOrDefault(e => e.Name.LocalName == "head");
            if (head != null)
            {
                ReadViewport(head, page);
            }

            XElement body = document.Root.Elements().FirstOrDefault(e => e.Name.LocalName == "body") ?? document.Root;
            string contentFolder = GetFolder(contentPath);
            var images = new List<string>();
            foreach (XElement element in body.DescendantsAndSelf())
            {
                string localName = element.Name.LocalName;
                string href = null;
                if (localName == "img")
                {
                    href = (string)element.Attribute("src");
                }
                else if (localName == "image")
                {
                    href = (string)element.Attribute(XName.Get("href", _xlinkNamespace)) ?? (string)element.Attribute("href");
                }
                else if (localName == "video" || localName == "audio" || localName == "object" || localName == "iframe" || localName == "canvas")
                {
                    // 画像以外の部品があるページは、取り出しでは足りないので描画に回す
                    return page;
                }
                if (href != null)
                {
                    images.Add(href);
                }
            }

            string text = string.Concat(body.DescendantNodes().OfType<XText>().Select(t => t.Value));
            bool hasText = text.Trim(_blankChars).Length > 0;
            if (images.Count != 1 || hasText || images[0].StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                return page;
            }

            ZipArchiveEntry imageEntry = entries.Get(ResolvePath(contentFolder, images[0]));
            if (imageEntry == null)
            {
                return page;
            }
            page.Kind = PageKind.Image;
            page.ImagePath = imageEntry.FullName;
            return page;
        }

        // <meta name="viewport" content="width=1443, height=2048"/>
        private static void ReadViewport(XElement head, EpubPage page)
        {
            XElement viewport = head.Elements().FirstOrDefault(e =>
                e.Name.LocalName == "meta" && string.Equals((string)e.Attribute("name"), "viewport", StringComparison.OrdinalIgnoreCase));
            if (viewport == null)
            {
                return;
            }
            foreach (Match match in _viewportPattern.Matches((string)viewport.Attribute("content") ?? ""))
            {
                int value;
                if (!int.TryParse(match.Groups[2].Value, out value) || value <= 0 || value > 20000)
                {
                    continue;
                }
                if (string.Equals(match.Groups[1].Value, "width", StringComparison.OrdinalIgnoreCase))
                {
                    page.ViewportWidth = value;
                }
                else
                {
                    page.ViewportHeight = value;
                }
            }
        }

        // EPUB3の rendition:layout と、Kindle系の変換でよく付く fixed-layout の両方を見る
        private static bool IsFixedLayoutBook(XElement package)
        {
            XElement metadata = package.Elements().FirstOrDefault(e => e.Name.LocalName == "metadata");
            if (metadata == null)
            {
                return false;
            }
            foreach (XElement meta in metadata.Descendants().Where(e => e.Name.LocalName == "meta"))
            {
                string property = (string)meta.Attribute("property");
                if (property == "rendition:layout" && meta.Value.Trim() == "pre-paginated")
                {
                    return true;
                }
                string name = (string)meta.Attribute("name");
                if (name == "fixed-layout" && string.Equals(((string)meta.Attribute("content") ?? "").Trim(), "true", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        private static string FindPackagePath(ZipLookup entries)
        {
            XDocument container = LoadXml(entries.Get("META-INF/container.xml"));
            string path = container?.Descendants()
                .Where(e => e.Name.LocalName == "rootfile")
                .Select(e => (string)e.Attribute("full-path"))
                .FirstOrDefault(p => !string.IsNullOrEmpty(p));
            if (path != null && entries.Get(path) != null)
            {
                return entries.Get(path).FullName;
            }

            // container.xml が壊れていても、.opf が1つだけならそれを使う
            List<ZipArchiveEntry> opfs = entries.All.Where(e => e.FullName.EndsWith(".opf", StringComparison.OrdinalIgnoreCase)).ToList();
            if (opfs.Count == 1)
            {
                return opfs[0].FullName;
            }
            throw new InvalidDataException("EPUBではありません(META-INF/container.xml が読めません)");
        }

        private static XDocument LoadXml(ZipArchiveEntry entry)
        {
            if (entry == null)
            {
                return null;
            }
            // DOCTYPE(外部DTD)は読みに行かない。&nbsp; などHTMLの名前付き文字は読めないので、そのページは描画に任せる
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Ignore,
                XmlResolver = null,
                IgnoreComments = true,
            };
            try
            {
                using (Stream stream = entry.Open())
                using (XmlReader reader = XmlReader.Create(stream, settings))
                {
                    return XDocument.Load(reader);
                }
            }
            catch (XmlException)
            {
                return null;
            }
        }

        public static string GetFolder(string path)
        {
            int slash = path.LastIndexOf('/');
            return slash < 0 ? "" : path.Substring(0, slash);
        }

        /// <summary>
        /// ページの中のリンク(相対パス・%エンコード・#や?付き)を、zipの中のパスに直す。
        /// zipの外を指すもの(../が多すぎる・http:など)は null
        /// </summary>
        public static string ResolvePath(string baseFolder, string href)
        {
            if (string.IsNullOrWhiteSpace(href))
            {
                return null;
            }
            string target = href.Trim();
            int cut = target.IndexOfAny(new[] { '#', '?' });
            if (cut >= 0)
            {
                target = target.Substring(0, cut);
            }
            if (target.Length == 0 || Regex.IsMatch(target, @"^[a-zA-Z][a-zA-Z0-9+.\-]*:"))
            {
                return null;
            }
            target = Uri.UnescapeDataString(target).Replace('\\', '/');

            var parts = new List<string>();
            IEnumerable<string> segments = target.StartsWith("/")
                ? target.Split('/')
                : (baseFolder + "/" + target).Split('/');
            foreach (string segment in segments)
            {
                if (segment.Length == 0 || segment == ".")
                {
                    continue;
                }
                if (segment == "..")
                {
                    if (parts.Count == 0)
                    {
                        return null;
                    }
                    parts.RemoveAt(parts.Count - 1);
                    continue;
                }
                parts.Add(segment);
            }
            return parts.Count == 0 ? null : string.Join("/", parts);
        }

        private sealed class ManifestItem
        {
            public string Path { get; set; }
            public string MediaType { get; set; }
        }

        // zipの中のパスは大文字小文字が本のリンクと食い違っていることがある(Windowsで作られた本)ので、合わなければ大小無視で探す
        private sealed class ZipLookup
        {
            private readonly Dictionary<string, ZipArchiveEntry> _exact = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
            private readonly Dictionary<string, ZipArchiveEntry> _ignoreCase = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);

            public ZipLookup(ZipArchive zip)
            {
                All = zip.Entries.ToList();
                foreach (ZipArchiveEntry entry in All)
                {
                    string name = entry.FullName.Replace('\\', '/');
                    if (!_exact.ContainsKey(name))
                    {
                        _exact.Add(name, entry);
                    }
                    if (!_ignoreCase.ContainsKey(name))
                    {
                        _ignoreCase.Add(name, entry);
                    }
                }
            }

            public List<ZipArchiveEntry> All { get; }

            public ZipArchiveEntry Get(string path)
            {
                if (path == null)
                {
                    return null;
                }
                ZipArchiveEntry entry;
                if (_exact.TryGetValue(path, out entry) || _ignoreCase.TryGetValue(path, out entry))
                {
                    return entry;
                }
                return null;
            }
        }
    }
}
