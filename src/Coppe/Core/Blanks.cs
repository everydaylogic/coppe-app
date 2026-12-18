using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Coppe.Core
{
    /// <summary>
    /// 登録したものの穴埋め。{{宛名}} のように書いた所を、貼り付ける前に聞く。
    /// 日本語入力のまま打てるよう、全角の ｛｛ ｝｝ も同じに扱う。
    /// </summary>
    public static class Blanks
    {
        private static readonly Regex Pattern = new Regex(@"(?:\{\{|｛｛)([^{}｛｝\r\n]{1,40})(?:\}\}|｝｝)", RegexOptions.CultureInvariant);

        public struct Part
        {
            public string Text;     // そのままの文字。穴なら null
            public string Name;     // 穴の名前。文字なら null
        }

        /// <summary>穴の名前を、出てくる順に重ならないように返す。</summary>
        public static List<string> Names(string text)
        {
            var names = new List<string>();
            foreach (Part part in Split(text))
                if (part.Name != null && !names.Contains(part.Name)) names.Add(part.Name);
            return names;
        }

        public static bool Has(string text)
        {
            foreach (Part part in Split(text)) if (part.Name != null) return true;
            return false;
        }

        public static List<Part> Split(string text)
        {
            var parts = new List<Part>();
            int start = 0;
            foreach (Match m in Pattern.Matches(text))
            {
                string name = m.Groups[1].Value.Trim();
                if (name.Length == 0) continue;     // 空白だけなら、穴ではなくただの文字
                if (m.Index > start) parts.Add(new Part { Text = text.Substring(start, m.Index - start) });
                parts.Add(new Part { Name = name });
                start = m.Index + m.Length;
            }
            if (start < text.Length) parts.Add(new Part { Text = text.Substring(start) });
            return parts;
        }

        public static string Fill(string text, Func<string, string> value)
        {
            var result = new System.Text.StringBuilder();
            foreach (Part part in Split(text)) result.Append(part.Name == null ? part.Text : value(part.Name));
            return result.ToString();
        }

        /// <summary>日付など、聞かなくても分かるものは先に入れておく。それ以外は空。</summary>
        public static string Default(string name, DateTime now)
        {
            switch (name)
            {
                case "今日": case "日付": return Day(now);
                case "明日": return Day(now.AddDays(1));
                case "時刻": return now.ToString("H:mm", CultureInfo.InvariantCulture);
                default: return "";
            }
        }

        private static string Day(DateTime d)
        {
            return d.Month + "月" + d.Day + "日（" + "日月火水木金土"[(int)d.DayOfWeek] + "）";
        }
    }
}
