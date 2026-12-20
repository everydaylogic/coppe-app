using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Coppe.Core
{
    /// <summary>画面の色。</summary>
    public enum ThemeChoice
    {
        System,     // Windows に合わせる
        Light,
        Dark,
    }

    /// <summary>設定。settings.ini に「名前=値」で保存する。</summary>
    public sealed class Settings
    {
        // Windows の RegisterHotKey の値と同じ
        public const int ModAlt = 1;
        public const int ModCtrl = 2;
        public const int ModShift = 4;

        public static readonly string[] DefaultExcludedApps =
        {
            "1Password", "Bitwarden", "KeePass", "KeePassXC", "LastPass", "Dashlane",
            "NordPass", "Proton Pass", "ProtonPass", "Keeper", "RoboForm", "Enpass",
        };

        public int Modifiers { get; set; } = ModAlt;
        public char Key { get; set; } = 'V';
        public int RetentionDays { get; set; } = 30;
        public List<string> ExcludedApps { get; set; } = DefaultExcludedApps.ToList();
        public PanelPosition Position { get; set; } = PanelPosition.Auto;

        /// <summary>かんたんモード。大きな文字で、押すだけで貼り付ける。</summary>
        public bool Easy { get; set; }

        /// <summary>かんたんモードの文字を、もっと大きくする。</summary>
        public bool EasyLarge { get; set; }

        public ThemeChoice Theme { get; set; } = ThemeChoice.System;

        /// <summary>パネルの文字を大きくする（かんたんモードでないとき）。</summary>
        public bool BigText { get; set; }

        /// <summary>
        /// お試し。アイコンの見せ方を 1〜5 から選ぶ。決まったら消す。
        /// 1 行だけ色付き、2 行だけ色なし、3 タブも行も色付き、4 タブ色なし・行色付き、5 タブも行も色なし。
        /// </summary>
        public int IconLook { get; set; } = 1;

        /// <summary>行のアイコンを色なしにする。</summary>
        public bool PlainRowIcons => IconLook == 2 || IconLook == 5;

        /// <summary>タブにアイコンを出す。0 出さない、1 色なし、2 色付き。</summary>
        public int TabIcons => IconLook == 3 ? 2 : IconLook >= 4 ? 1 : 0;
        public bool Welcomed { get; set; }

        public string HotkeyText => ModifierText + "+" + Key;

        /// <summary>「Altを押したまま V」</summary>
        public string HoldText => ModifierText + "を押したまま " + Key;

        private string ModifierText
        {
            get
            {
                var names = new List<string>();
                if ((Modifiers & ModCtrl) != 0) names.Add("Ctrl");
                if ((Modifiers & ModAlt) != 0) names.Add("Alt");
                if ((Modifiers & ModShift) != 0) names.Add("Shift");
                return string.Join("+", names);
            }
        }

        /// <summary>除外アプリか。プロセス名が登録名で始まれば対象（1Password と 1Password-BrowserSupport など）。</summary>
        public bool IsExcluded(string processName)
        {
            if (string.IsNullOrEmpty(processName)) return false;
            return ExcludedApps.Any(a => a.Length > 0 && processName.StartsWith(a, StringComparison.OrdinalIgnoreCase));
        }

        public static Settings Load(string path)
        {
            var s = new Settings();
            if (!File.Exists(path)) return s;
            foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
            {
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string name = line.Substring(0, eq).Trim();
                string value = line.Substring(eq + 1).Trim();
                switch (name)
                {
                    case "Modifiers":
                        if (int.TryParse(value, out int mods) && (mods & (ModAlt | ModCtrl)) != 0 && mods < 8) s.Modifiers = mods;
                        break;
                    case "Key":
                        if (value.Length == 1 && value[0] >= 'A' && value[0] <= 'Z') s.Key = value[0];
                        break;
                    case "RetentionDays":
                        if (int.TryParse(value, out int days) && days >= 0) s.RetentionDays = days;
                        break;
                    case "ExcludedApps":
                        s.ExcludedApps = ParseApps(value.Split('|'));
                        break;
                    case "Position":
                        if (Enum.TryParse(value, out PanelPosition position) && Enum.IsDefined(typeof(PanelPosition), position)) s.Position = position;
                        break;
                    case "Easy":
                        s.Easy = value == "1";
                        break;
                    case "EasyLarge":
                        s.EasyLarge = value == "1";
                        break;
                    case "Theme":
                        if (Enum.TryParse(value, out ThemeChoice theme) && Enum.IsDefined(typeof(ThemeChoice), theme)) s.Theme = theme;
                        break;
                    case "BigText":
                        s.BigText = value == "1";
                        break;
                    case "IconLook":
                        if (int.TryParse(value, out int look) && look >= 1 && look <= 5) s.IconLook = look;
                        break;
                    case "Welcomed":
                        s.Welcomed = value == "1";
                        break;
                }
            }
            return s;
        }

        public void Save(string path)
        {
            string temp = path + ".tmp";
            File.WriteAllLines(temp, new[]
            {
                "Modifiers=" + Modifiers,
                "Key=" + Key,
                "RetentionDays=" + RetentionDays,
                "ExcludedApps=" + string.Join("|", ExcludedApps),
                "Position=" + Position,
                "Easy=" + (Easy ? "1" : "0"),
                "EasyLarge=" + (EasyLarge ? "1" : "0"),
                "Theme=" + Theme,
                "BigText=" + (BigText ? "1" : "0"),
                "IconLook=" + IconLook,
                "Welcomed=" + (Welcomed ? "1" : "0"),
            }, new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }

        /// <summary>入力されたアプリ名を整える。空行と重複を除き、末尾の .exe を外す。</summary>
        public static List<string> ParseApps(IEnumerable<string> lines)
        {
            return lines
                .Select(l => l.Replace("|", "").Trim())
                .Select(l => l.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? l.Substring(0, l.Length - 4) : l)
                .Where(l => l.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }
}
