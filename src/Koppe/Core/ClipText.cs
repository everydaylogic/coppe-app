using System;
using System.Collections.Generic;
using System.Text;

namespace Koppe.Core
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
                else if (sb.Length < maxLength)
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
            if (foldedTerm.Length == 0) return true;
            char[] table = FoldTable;
            char first = foldedTerm[0];
            int last = text.Length - foldedTerm.Length;
            for (int i = 0; i <= last; i++)
            {
                if (table[text[i]] != first) continue;
                int j = 1;
                while (j < foldedTerm.Length && table[text[i + j]] == foldedTerm[j]) j++;
                if (j == foldedTerm.Length) return true;
            }
            return false;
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
