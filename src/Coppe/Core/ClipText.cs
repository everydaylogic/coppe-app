using System;
using System.Collections.Generic;
using System.Text;

namespace Coppe.Core
{
    /// <summary>文字の判定、一覧用の短縮、検索。</summary>
    public static class ClipText
    {
        private static readonly char[] FoldTable = BuildFoldTable();

        public static bool IsUrl(string text)
        {
            string t = text.Trim();
            if (t.Length < 10 || t.Length > 2048) return false;
            if (!t.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !t.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return false;
            foreach (char c in t)
                if (char.IsWhiteSpace(c) || char.IsControl(c)) return false;
            return Uri.TryCreate(t, UriKind.Absolute, out Uri uri) && uri.Host.Length > 0;
        }

        /// <summary>先頭から空でない行を最大 count 行、一覧に出せる長さで返す。</summary>
        public static List<string> PreviewLines(string text, int count, int maxLength = 120)
        {
            var lines = new List<string>(count);
            var sb = new StringBuilder();
            bool space = false;
            for (int i = 0; i <= text.Length && lines.Count < count; i++)
            {
                bool end = i == text.Length || text[i] == '\n' || text[i] == '\r';
                if (end)
                {
                    if (sb.Length > 0) lines.Add(sb.ToString());
                    sb.Clear();
                    space = false;
                }
                else if (char.IsWhiteSpace(text[i]) || char.IsControl(text[i]))
                {
                    space = sb.Length > 0;
                }
                else if (sb.Length < maxLength || (sb.Length == maxLength && char.IsLowSurrogate(text[i])))   // 絵文字を半分に切らない
                {
                    if (space) sb.Append(' ');
                    space = false;
                    sb.Append(text[i]);
                }
                else
                {
                    // 長い行は残りを読み飛ばす
                    int next = text.IndexOf('\n', i);
                    i = (next < 0 ? text.Length : next) - 1;
                }
            }
            return lines;
        }

        /// <summary>先頭から length 文字まで。絵文字を半分に切らない。</summary>
        public static string Head(string text, int length)
        {
            if (text.Length <= length) return text;
            return text.Substring(0, char.IsHighSurrogate(text[length - 1]) ? length - 1 : length);
        }

        /// <summary>いつのことかを、ふだんの言葉で。「10分前に」「きのう」など。</summary>
        public static string Ago(DateTime time, DateTime now)
        {
            if (time.Date == now.Date || now - time < TimeSpan.FromHours(1))
            {
                int minutes = (int)(now - time).TotalMinutes;
                return minutes < 3 ? "さっき" : minutes < 60 ? minutes + "分前に" : minutes / 60 + "時間前に";
            }
            if (time.Date == now.Date.AddDays(-1)) return "きのう";
            return (time.Year == now.Year ? "" : time.Year + "年") + time.Month + "月" + time.Day + "日に";
        }

        /// <summary>一覧の右端に出す、コピーした時。今／5分／3時間／昨日／12/18／2025/11/30。</summary>
        public static string Short(DateTime time, DateTime now)
        {
            TimeSpan ago = now - time;
            if (ago < TimeSpan.FromMinutes(1)) return "今";       // 時計が戻ったときも
            if (ago < TimeSpan.FromHours(1)) return (int)ago.TotalMinutes + "分";
            if (time.Date == now.Date) return (int)ago.TotalHours + "時間";
            if (time.Date == now.Date.AddDays(-1)) return "昨日";
            return (time.Year == now.Year ? "" : time.Year + "/") + time.Month + "/" + time.Day;
        }

        /// <summary>検索語を空白で区切る。</summary>
        public static string[] Terms(string query)
        {
            string[] parts = query.Split(new[] { ' ', '　', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++) parts[i] = Fold(parts[i]);
            return parts;
        }

        /// <summary>
        /// 大文字と小文字、全角と半角、ひらがなとカタカナを区別せずに探す。
        /// foldedTerm は Terms の結果を渡す。
        /// </summary>
        public static bool Contains(string text, string foldedTerm)
        {
            return IndexOf(text, foldedTerm, 0) >= 0;
        }

        public static int IndexOf(string text, string foldedTerm, int start)
        {
            if (foldedTerm.Length == 0) return start;
            char[] table = FoldTable;
            char first = foldedTerm[0];
            int last = text.Length - foldedTerm.Length;
            for (int i = start; i <= last; i++)
            {
                if (table[text[i]] != first) continue;
                int j = 1;
                while (j < foldedTerm.Length && table[text[i + j]] == foldedTerm[j]) j++;
                if (j == foldedTerm.Length) return i;
            }
            return -1;
        }

        /// <summary>見つかった場所のまわりを、一覧に出せる1行にする。なければ空。</summary>
        public static string Excerpt(string text, string foldedTerm)
        {
            const int before = 12;
            int hit = IndexOf(text, foldedTerm, 0);
            if (hit < 0) return "";
            int lineStart = hit;
            while (lineStart > 0 && hit - lineStart < 200 && text[lineStart - 1] != '\n' && text[lineStart - 1] != '\r') lineStart--;
            bool cut = hit - lineStart > before * 2;
            int start = cut ? hit - before : lineStart;
            List<string> line = PreviewLines(text.Substring(start, Math.Min(400, text.Length - start)), 1);
            return line.Count == 0 ? "" : (cut ? "…" : "") + line[0];
        }

        /// <summary>
        /// 何行かまとめて見せる分。はじめから、検索語が後ろの方にあるときはその行から、lines 行か length 文字まで。行が残っていれば「…」を付ける。
        /// </summary>
        public static string Part(string text, string[] foldedTerms, int lines, int length)
        {
            int start = 0;
            while (start < text.Length && char.IsWhiteSpace(text[start])) start++;
            int first = start, hit = int.MaxValue;
            foreach (string term in foldedTerms)
            {
                int at = IndexOf(text, term, 0);
                if (at >= 0 && at < hit) hit = at;
            }
            if (hit != int.MaxValue && hit > start && (hit - start > length / 2 || text.Substring(start, hit - start).Split('\n').Length > lines))
            {
                start = hit;
                while (start > first && hit - start < 60 && text[start - 1] != '\n') start--;
                if (char.IsLowSurrogate(text[start])) start--;
            }
            string part = Head(text.Substring(start, Math.Min(text.Length - start, length + 1)), length).Replace("\r\n", "\n");
            int end = -1;
            for (int i = 0; i < lines; i++)
            {
                end = part.IndexOf('\n', end + 1);
                if (end < 0) break;
            }
            return (start > first ? "…" : "") + (end < 0 ? part.TrimEnd() : part.Substring(0, end).TrimEnd() + (part.Substring(end).Trim().Length > 0 ? " …" : ""));
        }

        /// <summary>検索語に当たる範囲を、重なりをまとめて前から順に返す。Key が開始、Value が終わり。</summary>
        public static List<KeyValuePair<int, int>> Matches(string text, string[] foldedTerms)
        {
            var hits = new List<KeyValuePair<int, int>>();
            foreach (string term in foldedTerms)
                for (int i = IndexOf(text, term, 0); i >= 0 && term.Length > 0; i = IndexOf(text, term, i + term.Length))
                    hits.Add(new KeyValuePair<int, int>(i, i + term.Length));
            hits.Sort((a, b) => a.Key.CompareTo(b.Key));

            var merged = new List<KeyValuePair<int, int>>();
            foreach (KeyValuePair<int, int> hit in hits)
            {
                int last = merged.Count - 1;
                if (last >= 0 && hit.Key <= merged[last].Value)
                    merged[last] = new KeyValuePair<int, int>(merged[last].Key, Math.Max(merged[last].Value, hit.Value));
                else merged.Add(hit);
            }
            return merged;
        }

        public static string Fold(string text)
        {
            var chars = new char[text.Length];
            for (int i = 0; i < chars.Length; i++) chars[i] = FoldTable[text[i]];
            return new string(chars);
        }

        private static char[] BuildFoldTable()
        {
            const string halfKana = "ｦｧｨｩｪｫｬｭｮｯｰｱｲｳｴｵｶｷｸｹｺｻｼｽｾｿﾀﾁﾂﾃﾄﾅﾆﾇﾈﾉﾊﾋﾌﾍﾎﾏﾐﾑﾒﾓﾔﾕﾖﾗﾘﾙﾚﾛﾜﾝ";
            const string hiragana = "をぁぃぅぇぉゃゅょっーあいうえおかきくけこさしすせそたちつてとなにぬねのはひふへほまみむめもやゆよらりるれろわん";

            var table = new char[char.MaxValue + 1];
            for (int i = 0; i < table.Length; i++)
            {
                char c = (char)i;
                if (c >= '！' && c <= '～') c = (char)(c - 0xFEE0);      // 全角英数記号
                else if (c >= 'ァ' && c <= 'ヶ') c = (char)(c - 0x60);   // カタカナ
                table[i] = char.ToLowerInvariant(c);
            }
            for (int i = 0; i < halfKana.Length; i++) table[halfKana[i]] = hiragana[i];
            return table;
        }
    }
}
