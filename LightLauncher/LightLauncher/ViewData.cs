using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Launcher.Services;

namespace LightLauncher
{
    /// <summary>魔法陣(MagicLauncher の circles)。セクション(タグ)をまとめる一番外の入れ物</summary>
    internal sealed class CircleView
    {
        public string Name { get; init; }

        /// <summary>「最初の魔法陣」(置き場所が空欄のタグ・タグなしの項目が入る)か</summary>
        public bool IsFirst { get; init; }

        public List<SectionView> Sections { get; } = new List<SectionView>();
    }

    /// <summary>セクション(=タグ。MagicLauncher の Node)。項目は先頭のタグのセクションに並ぶ</summary>
    internal sealed class SectionView
    {
        /// <summary>セクション名(=タグ名)。タグなしのまとめは「タグなし」</summary>
        public string Name { get; init; }

        /// <summary>開閉状態を覚えるときの名前(タグ名。タグなしは MagicLauncher と同じ仮の名前)</summary>
        public string Key { get; init; }

        /// <summary>タグの付いていない項目をまとめた仮のセクションか(名前変更・削除・並べ替えはできない)</summary>
        public bool IsUntagged { get; init; }

        public Color Color { get; init; }

        public bool IsExpanded { get; set; } = true;

        public CircleView Circle { get; set; }

        public List<ItemView> Items { get; } = new List<ItemView>();
    }

    /// <summary>ランチャーに登録する1項目(設定ファイルの items の1つ)</summary>
    internal sealed class ItemView
    {
        public string Id { get; init; }

        /// <summary>設定ファイルに書かれている名前(空のこともある)</summary>
        public string Name { get; init; }

        public string Path { get; init; }

        public IReadOnlyList<string> Tags { get; init; }

        public string Emoji { get; init; }

        public string Note { get; init; }

        /// <summary>画面に出す名前(名前が空なら、URL はホスト名、パスは末尾の名前)</summary>
        public string Title { get; init; }

        public SectionView Section { get; set; }

        public string ToolTipText => string.IsNullOrWhiteSpace(Note) ? Path : Path + "\n\n" + Note;
    }

    /// <summary>
    /// 設定ファイルの中身から「魔法陣 → セクション(タグ) → 項目」を組み立てる。
    /// 並べ方は WPF 版 Launcher の ViewBuilder・MagicLauncher の画面(public/launcher.js の buildView)と同じ:
    /// ・魔法陣は「最初の魔法陣」→ circles の順 → タグに書かれた順
    /// ・セクションは tags のキーの順(数字だけのキーが先)。置く魔法陣(circle)が空欄なら最初の魔法陣
    /// ・項目は先頭のタグのセクションに並ぶ。タグの無い項目は最初の魔法陣の「タグなし」へ
    /// ・MagicLauncher と違い、まだ項目の無いタグもセクションとして出す(作ったばかりのセクションに項目を足せるように)
    /// </summary>
    internal static class ViewData
    {
        /// <summary>タグなしの項目をまとめる仮のタグ(MagicLauncher の UNTAGGED と同じ)</summary>
        public const string UntaggedKey = "\u0000untagged";

        private static readonly Color _fallbackColor = Color.FromArgb(0x7f, 0xb0, 0xff);
        private static readonly Color _untaggedColor = Color.FromArgb(0x8a, 0xa4, 0xc8);

        public static List<CircleView> Build(JsonObject source, Func<string, bool> isExpanded)
        {
            // 手で書き足したタグにも(ファイルには書かずに)色を付けて見せる
            JsonObject data = (JsonObject)source.DeepClone();
            ConfigService.EnsureTags(data);
            JsonObject tags = (JsonObject)data["tags"];
            JsonArray rawItems = data["items"] as JsonArray ?? new JsonArray();

            string first = ConfigService.FirstCircleName(data);
            var circleOrder = new List<string>();
            void AddCircle(string name)
            {
                if (!circleOrder.Contains(name))
                {
                    circleOrder.Add(name);
                }
            }
            AddCircle(first);
            ConfigService.CleanTags(data["circles"]).ForEach(AddCircle);

            var sections = new Dictionary<string, (SectionView Section, string Circle)>();
            var sectionOrder = new List<string>();
            foreach (var pair in JsJson.JsOrder(tags))
            {
                string circle = ConfigService.Str(pair.Value?["circle"]).Trim();
                if (circle.Length == 0)
                {
                    circle = first;
                }
                AddCircle(circle);
                sections[pair.Key] = (new SectionView
                {
                    Name = pair.Key,
                    Key = pair.Key,
                    Color = ParseColor(ConfigService.Str(pair.Value?["color"])) ?? _fallbackColor,
                    IsExpanded = isExpanded(pair.Key),
                }, circle);
                sectionOrder.Add(pair.Key);
            }

            List<string> ids = ConfigService.ItemIds(rawItems);
            for (int i = 0; i < rawItems.Count; i++)
            {
                if (!ConfigService.IsValidItem(rawItems[i]))
                {
                    continue;
                }
                JsonObject raw = (JsonObject)rawItems[i];
                List<string> itemTags = ConfigService.CleanTags(raw["tags"]);
                string path = ConfigService.StripQuotes(ConfigService.Str(raw["path"]));
                string name = ConfigService.Str(raw["name"]);
                var item = new ItemView
                {
                    Id = ids[i],
                    Name = name,
                    Path = path,
                    Tags = itemTags,
                    Emoji = EmojiFor(ConfigService.Str(raw["emoji"]), path),
                    Note = ConfigService.Str(raw["note"]),
                    Title = name.Trim().Length > 0 ? name.Trim() : DerivedName(path),
                };
                string key = itemTags.Count > 0 ? itemTags[0] : UntaggedKey;
                if (!sections.ContainsKey(key))
                {
                    sections[key] = (new SectionView
                    {
                        Name = "タグなし",
                        Key = UntaggedKey,
                        IsUntagged = true,
                        Color = _untaggedColor,
                        IsExpanded = isExpanded(UntaggedKey),
                    }, first);
                    sectionOrder.Add(key);
                }
                item.Section = sections[key].Section;
                sections[key].Section.Items.Add(item);
            }

            var circles = circleOrder.Select(n => new CircleView { Name = n, IsFirst = n == first }).ToList();
            foreach (string key in sectionOrder)
            {
                var (section, circleName) = sections[key];
                CircleView circle = circles.First(c => c.Name == circleName);
                section.Circle = circle;
                circle.Sections.Add(section);
            }
            // セクションの無い魔法陣は出さない(最初の魔法陣だけは、セクションを足せるよう残す)
            return circles.Where(c => c.IsFirst || c.Sections.Count > 0).ToList();
        }

        /// <summary>名前が空なら、URL はホスト名、パスは末尾の名前(MagicLauncher の derivedName と同じ)</summary>
        public static string DerivedName(string path)
        {
            string p = ConfigService.StripQuotes(path);
            if (p.Length == 0)
            {
                return "";
            }
            if (ConfigService.IsUrl(p))
            {
                if (Uri.TryCreate(p, UriKind.Absolute, out Uri uri) && !string.IsNullOrEmpty(uri.Host))
                {
                    return uri.Host;
                }
                string rest = Regex.Replace(p, @"\A[a-zA-Z0-9+.-]+:/*", "").Split('/', '?', '#')[0];
                return rest.Length > 0 ? rest : p;
            }
            string trimmed = p.TrimEnd('\\', '/');
            string last = trimmed.Split('\\', '/').Last();
            return last.Length > 0 ? last : p;
        }

        // 絵文字が登録されていなければ、URL は種類の絵文字(ファイル・フォルダの区別はネットワークパスで固まらないよう調べない)
        private static string EmojiFor(string emoji, string path)
        {
            if (!string.IsNullOrWhiteSpace(emoji))
            {
                return emoji.Trim();
            }
            if (ConfigService.IsUrl(path))
            {
                return Regex.IsMatch(path, @"\Ahttps?:", RegexOptions.IgnoreCase) ? "🌐" : "🔗";
            }
            return "";
        }

        private static Color? ParseColor(string hex)
        {
            if (!ConfigService.IsHexColor(hex))
            {
                return null;
            }
            return Color.FromArgb(int.Parse(hex.Substring(1), NumberStyles.HexNumber) | unchecked((int)0xFF000000));
        }
    }
}
