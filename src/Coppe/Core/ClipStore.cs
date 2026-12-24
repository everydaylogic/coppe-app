using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Coppe.Core
{
    public enum ClipFilter
    {
        All,
        Text,
        Image,
        Url,
        Files,
        Snippets,
    }

    /// <summary>
    /// 履歴と登録したものの保存場所。文字はメモリに載せて検索し、変更は暗号化して history.dat に追記する。
    /// 画像は1枚ずつ暗号化したファイルにし、必要なときだけ読む。
    /// UIスレッドからだけ呼ぶこと（EncryptImage と ReadImage 系は例外で、どのスレッドからでも呼べる）。
    /// </summary>
    public sealed class ClipStore : IDisposable
    {
        public const int MaxTextLength = 1000000;
        public const int MaxImages = 500;

        private const byte OpPut = 1;
        private const byte OpDelete = 2;
        private const int MaxRecordLength = 64 * 1024 * 1024;

        private readonly string _dir;
        private readonly string _logPath;
        private readonly string _imageDir;
        private readonly RecordCrypto _crypto;
        private readonly List<Clip> _clips = new List<Clip>();      // 新しい順
        private readonly List<Clip> _snippets = new List<Clip>();   // 登録順
        private FileStream _log;
        private int _staleRecords;

        /// <summary>読み込み時に壊れた記録があり、退避したファイルの場所。なければ null。</summary>
        public string BrokenFileBackup { get; private set; }

        public ClipStore(string directory, byte[] key)
        {
            _dir = directory;
            _logPath = Path.Combine(directory, "history.dat");
            _imageDir = Path.Combine(directory, "images");
            _crypto = new RecordCrypto(key);
            Directory.CreateDirectory(_imageDir);
            Load();
        }

        /// <summary>履歴をすべて消す直前。</summary>
        public event Action Clearing;

        public IReadOnlyList<Clip> Clips => _clips;
        public IReadOnlyList<Clip> Snippets => _snippets;

        public IEnumerable<string> Folders =>
            _snippets.Select(s => s.Folder).Where(f => f.Length > 0).Distinct().OrderBy(f => f, StringComparer.CurrentCulture);

        // ---- 追加と変更 ----

        /// <summary>文字やファイルを履歴の先頭に入れる。同じ内容があれば先頭へ移す。</summary>
        public Clip AddText(ClipKind kind, string text, DateTime utcNow)
        {
            return AddOrRaise(new Clip { Kind = kind, Text = text, Hash = HashText(kind, text), CopiedUtc = utcNow }, null, null);
        }

        /// <summary>同じ文字が、もう履歴にあるか。</summary>
        public bool HasText(ClipKind kind, string text)
        {
            string hash = HashText(kind, text);
            return _clips.Any(c => c.Kind == kind && c.Hash == hash);
        }

        /// <summary>直した文字を先頭に入れて、元のものは消す。ピン留めは引き継ぐ。</summary>
        public Clip ReplaceText(Clip old, ClipKind kind, string text, DateTime utcNow)
        {
            Clip clip = AddText(kind, text, utcNow);
            if (clip == old) return clip;
            if (old.Pinned) SetPinned(clip, true);
            Delete(old);
            return clip;
        }

        /// <summary>
        /// 1つだけコピーした画像ファイルを、サムネイル付きで履歴の先頭に入れる。thumb は EncryptImage の結果を渡す。
        /// 同じファイルがあれば先頭へ移し、中身が変わっているかもしれないので、サムネイルと大きさを新しくする。
        /// </summary>
        public Clip AddImageFile(string path, int width, int height, byte[] encryptedThumb, DateTime utcNow)
        {
            var clip = new Clip { Kind = ClipKind.Files, Text = path, Hash = HashText(ClipKind.Files, path), Width = width, Height = height, CopiedUtc = utcNow };
            return AddOrRaise(clip, null, encryptedThumb);
        }

        /// <summary>画像を履歴の先頭に入れる。png と thumb は EncryptImage の結果を渡す。</summary>
        public Clip AddImage(string hash, int width, int height, byte[] encryptedPng, byte[] encryptedThumb, DateTime utcNow)
        {
            var clip = new Clip { Kind = ClipKind.Image, Hash = hash, Width = width, Height = height, CopiedUtc = utcNow };
            clip = AddOrRaise(clip, encryptedPng, encryptedThumb);

            foreach (Clip old in _clips.Where(c => c.Kind == ClipKind.Image && !c.Pinned).Skip(MaxImages).ToList())
                Delete(old);
            return clip;
        }

        private Clip AddOrRaise(Clip clip, byte[] png, byte[] thumb)
        {
            int index = _clips.FindIndex(c => c.Hash == clip.Hash && c.Kind == clip.Kind);
            if (index >= 0)
            {
                Clip existing = _clips[index];
                // 書けないときに一覧から消えたままにならないよう、書いてから動かす
                if (existing.Kind == ClipKind.Files && thumb != null)
                {
                    File.WriteAllBytes(ThumbPath(existing.Id), thumb);
                    existing.Width = clip.Width;
                    existing.Height = clip.Height;
                }
                _clips.RemoveAt(index);
                // 保存をやり直したときなど、後のコピーが先に入っていることがある。新しい方に合わせる
                if (clip.CopiedUtc > existing.CopiedUtc) existing.CopiedUtc = clip.CopiedUtc;
                InsertByTime(existing);
                _staleRecords++;
                Append(OpPut, existing);
                return existing;
            }

            try
            {
                if (png != null) File.WriteAllBytes(ImagePath(clip.Id), png);
                if (thumb != null) File.WriteAllBytes(ThumbPath(clip.Id), thumb);
            }
            catch (Exception)
            {
                DeleteImageFiles(clip);     // やり直すたびに、書きかけがたまらないように
                throw;
            }
            InsertByTime(clip);
            Append(OpPut, clip);
            return clip;
        }

        /// <summary>大きな画像は処理に時間がかかる。その間に別のコピーがあっても、コピーした順に並べる。</summary>
        private void InsertByTime(Clip clip)
        {
            int index = 0;
            while (index < _clips.Count && _clips[index].CopiedUtc > clip.CopiedUtc) index++;
            _clips.Insert(index, clip);
        }

        public void SetPinned(Clip clip, bool pinned)
        {
            if (clip.IsSnippet || clip.Pinned == pinned) return;
            clip.Pinned = pinned;
            _staleRecords++;
            Append(OpPut, clip);
        }

        /// <summary>まだ中の文字を読んでいない画像。新しいものから。</summary>
        public Clip NextUnreadImage(Predicate<Clip> skip)
        {
            return _clips.Concat(_snippets).FirstOrDefault(c => c.Kind == ClipKind.Image && c.Text.Length == 0 && !skip(c));
        }

        /// <summary>画像の中から読み取った文字を、検索できるように覚える。</summary>
        public void SetImageText(Clip clip, string text)
        {
            // 読んでいる間に消されたかもしれない
            if (!_clips.Contains(clip) && !_snippets.Contains(clip)) return;
            clip.Text = string.IsNullOrWhiteSpace(text) ? " " : ClipText.Head(text, MaxTextLength);
            _staleRecords++;
            Append(OpPut, clip);
        }

        /// <summary>登録したものを保存する。新しい Clip なら追加、既存なら上書き。</summary>
        public void SaveSnippet(Clip snippet)
        {
            snippet.IsSnippet = true;
            snippet.Pinned = false;
            if (snippet.CopiedUtc == default(DateTime)) snippet.CopiedUtc = DateTime.UtcNow;
            if (snippet.Kind != ClipKind.Image) snippet.Hash = HashText(snippet.Kind, snippet.Text);
            if (_snippets.Contains(snippet)) _staleRecords++;
            else _snippets.Add(snippet);
            Append(OpPut, snippet);
        }

        /// <summary>
        /// 登録したものの並びを変える。moving を target の前（after なら後ろ）へ動かす。
        /// 並びは保存ファイルの中の順番なので、書き直して残す。書き直せなければ、次に整理するときに残る。
        /// </summary>
        public bool MoveSnippet(Clip moving, Clip target, bool after)
        {
            if (moving == null || target == null || moving == target || !_snippets.Contains(moving) || !_snippets.Contains(target)) return false;
            _snippets.Remove(moving);
            _snippets.Insert(_snippets.IndexOf(target) + (after ? 1 : 0), moving);
            try { Compact(); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { _staleRecords += 1; }
            return true;
        }

        /// <summary>履歴の1件を登録したもの用に複製する。保存は SaveSnippet で行う。</summary>
        public Clip ToSnippet(Clip source)
        {
            Clip copy = source.Copy();
            copy.Id = Guid.NewGuid();
            copy.IsSnippet = true;
            copy.Pinned = false;
            copy.CopiedUtc = default(DateTime);
            if (source.Kind == ClipKind.Image)
            {
                File.Copy(ImagePath(source.Id), ImagePath(copy.Id));
                File.Copy(ThumbPath(source.Id), ThumbPath(copy.Id));
            }
            return copy;
        }

        /// <summary>直した画像から、登録したもの用の1件を作る。画像は書き込むが、保存は SaveSnippet で行う。</summary>
        public Clip NewImageSnippet(string hash, int width, int height, byte[] encryptedPng, byte[] encryptedThumb)
        {
            var clip = new Clip { Kind = ClipKind.Image, Text = "", Hash = hash, Width = width, Height = height, IsSnippet = true };
            File.WriteAllBytes(ImagePath(clip.Id), encryptedPng);
            File.WriteAllBytes(ThumbPath(clip.Id), encryptedThumb);
            return clip;
        }

        /// <summary>登録した画像を、直した画像に置き換える。読み取った文字は、新しい画像から読み直す。保存は SaveSnippet で行う。</summary>
        public void ReplaceImage(Clip snippet, string hash, int width, int height, byte[] encryptedPng, byte[] encryptedThumb)
        {
            File.WriteAllBytes(ImagePath(snippet.Id), encryptedPng);
            File.WriteAllBytes(ThumbPath(snippet.Id), encryptedThumb);
            snippet.Hash = hash;
            snippet.Width = width;
            snippet.Height = height;
            snippet.Text = "";
        }

        /// <summary>ToSnippet で作ったものを保存せずにやめる。</summary>
        public void DiscardSnippet(Clip snippet)
        {
            if (!_snippets.Contains(snippet) && !_clips.Contains(snippet)) DeleteImageFiles(snippet);
        }

        // ---- 引っ越し ----

        /// <summary>書き出すものの一覧。ほかの操作で変わらないよう、写しを返す。</summary>
        public List<Clip> ToExport(bool withHistory)
        {
            // 読み込む側は古い順に入れる
            return _snippets.Concat(Enumerable.Reverse(_clips).Where(c => c.Pinned || withHistory)).Select(c => c.Copy()).ToList();
        }

        /// <summary>同じものがすでにあれば返す。なければ null。</summary>
        private Clip FindSame(Clip clip)
        {
            return clip.IsSnippet
                ? _snippets.Find(s => s.Kind == clip.Kind && s.Hash == clip.Hash && s.Title == clip.Title && s.Folder == clip.Folder)
                : _clips.Find(c => c.Kind == clip.Kind && c.Hash == clip.Hash);
        }

        /// <summary>
        /// 書き出したものを1件取り込む。今あるものは消さずに足す。同じものがあれば足さずに false を返す。
        /// png と thumb は EncryptImage の結果を渡す。
        /// </summary>
        public bool Import(Clip source, byte[] encryptedPng, byte[] encryptedThumb)
        {
            Clip same = FindSame(source);
            if (same != null)
            {
                if (!source.Pinned || same.Pinned) return false;
                SetPinned(same, true);
                return true;
            }
            Clip clip = source.Copy();
            clip.Id = Guid.NewGuid();
            if (clip.Kind == ClipKind.Image)
            {
                if (encryptedPng == null || encryptedThumb == null) return false;
                File.WriteAllBytes(ImagePath(clip.Id), encryptedPng);
                File.WriteAllBytes(ThumbPath(clip.Id), encryptedThumb);
            }
            else if (clip.IsImageFile)
            {
                // サムネイルがなければ、ふつうのファイルとして入れる
                if (encryptedThumb == null) clip.Width = clip.Height = 0;
                else File.WriteAllBytes(ThumbPath(clip.Id), encryptedThumb);
            }
            if (clip.IsSnippet) _snippets.Add(clip);
            else InsertByTime(clip);
            Append(OpPut, clip);
            return true;
        }

        /// <summary>消したものを、元に戻すために取っておいたもの。画像は暗号化したまま持つ。</summary>
        public sealed class Removed
        {
            internal Clip Clip;
            internal byte[] Png, Thumb;
            internal int SnippetIndex;

            /// <summary>消したもの（読むだけに使う）。</summary>
            public Clip What => Clip;
        }

        /// <summary>消して、元に戻せるように取っておく。消せなかったときは null。</summary>
        public Removed DeleteForUndo(Clip clip)
        {
            if (!_clips.Contains(clip) && !_snippets.Contains(clip)) return null;
            var removed = new Removed { Clip = clip, SnippetIndex = _snippets.IndexOf(clip) };
            if (clip.Kind == ClipKind.Image)
            {
                try
                {
                    removed.Png = File.ReadAllBytes(ImagePath(clip.Id));
                    removed.Thumb = File.ReadAllBytes(ThumbPath(clip.Id));
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    removed.Png = removed.Thumb = null;     // 画像が読めなければ、戻せない
                }
            }
            else if (clip.IsImageFile)
            {
                try { removed.Thumb = File.ReadAllBytes(ThumbPath(clip.Id)); }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { removed.Thumb = null; }
            }
            Delete(clip);
            return removed;
        }

        /// <summary>
        /// 消したものを、元の場所に戻す。履歴はコピーした時刻の場所、登録したものは元の順番に入る。
        /// その間に同じものをコピーしていたら、そちらを返す（ピン留めは戻す）。戻せないときは null。
        /// </summary>
        public Clip Restore(Removed removed)
        {
            Clip clip = removed?.Clip;
            if (clip == null) return null;
            if (_clips.Contains(clip) || _snippets.Contains(clip)) return clip;
            if (!clip.IsSnippet)
            {
                Clip same = FindSame(clip);
                if (same != null)
                {
                    if (clip.Pinned) SetPinned(same, true);
                    return same;
                }
            }
            if (clip.Kind == ClipKind.Image)
            {
                if (removed.Png == null) return null;
                File.WriteAllBytes(ImagePath(clip.Id), removed.Png);
                File.WriteAllBytes(ThumbPath(clip.Id), removed.Thumb);
            }
            else if (clip.IsImageFile)
            {
                // サムネイルが読めなかったときは、ふつうのファイルとして戻す
                if (removed.Thumb == null) clip.Width = clip.Height = 0;
                else File.WriteAllBytes(ThumbPath(clip.Id), removed.Thumb);
            }
            if (clip.IsSnippet)
            {
                int index = Math.Min(Math.Max(removed.SnippetIndex, 0), _snippets.Count);
                _snippets.Insert(index, clip);
                // 途中に戻したときは、次に起動したときも同じ順番になるよう書き直す
                if (index < _snippets.Count - 1) { Compact(); return clip; }
            }
            else InsertByTime(clip);
            Append(OpPut, clip);
            return clip;
        }

        /// <summary>
        /// 消す。うっかりコピーしたパスワードなどを消したとき、ファイルの中にも残らないよう、消した印を足すのではなく書き直す。
        /// 書き直せなければ（ほかのソフトがつかんでいたなど）、消した印を足しておき、次に整理するときに消える。
        /// </summary>
        public void Delete(Clip clip)
        {
            if (!_clips.Remove(clip) && !_snippets.Remove(clip)) return;
            try { Compact(); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                _staleRecords += 2;
                Append(OpDelete, clip);
            }
            DeleteImageFiles(clip);
        }

        /// <summary>保存期間を過ぎた履歴を消す。ピン留めと登録したものは残す。</summary>
        public int Purge(int retentionDays, DateTime utcNow)
        {
            if (retentionDays <= 0) return 0;
            DateTime limit = utcNow.AddDays(-retentionDays);
            return RemoveAll(c => !c.Pinned && c.CopiedUtc < limit);
        }

        /// <summary>ピン留めと登録したもの以外の履歴をすべて消す。</summary>
        public int ClearHistory()
        {
            Clearing?.Invoke();
            int count = RemoveAll(c => !c.Pinned);
            // 消すものがなくても、前に直した文などの古い記録がファイルに残っていれば、書き直して消す
            if (count == 0 && _staleRecords > 0) Compact();
            // 壊れたときに取っておいた控えにも、消したい内容が入っている
            foreach (string backup in Directory.GetFiles(_dir, "history.dat.broken-*")) TryDelete(backup);
            return count;
        }

        private int RemoveAll(Predicate<Clip> match)
        {
            List<Clip> removed = _clips.FindAll(match);
            if (removed.Count == 0) return 0;
            _clips.RemoveAll(match);
            // 追記ではなく書き直すので、消した内容はファイルにも残らない
            Compact();
            foreach (Clip clip in removed) DeleteImageFiles(clip);
            return removed.Count;
        }

        // ---- 検索 ----

        /// <summary>
        /// 条件に合うものを表示順で返す。履歴はピン留めが先、その後に新しい順。
        /// 「すべて」で検索したときだけ、登録したものも後ろに付ける。
        /// </summary>
        public List<Clip> Find(ClipFilter filter, string query, string folder = null)
        {
            string[] terms = ClipText.Terms(query ?? "");
            var result = new List<Clip>();

            if (filter != ClipFilter.Snippets)
            {
                foreach (Clip c in _clips) if (c.Pinned && Matches(c, filter, terms)) result.Add(c);
                foreach (Clip c in _clips) if (!c.Pinned && Matches(c, filter, terms)) result.Add(c);
                if (filter != ClipFilter.All || terms.Length == 0) return result;
            }

            foreach (Clip s in _snippets)
                if ((folder == null || s.Folder == folder) && MatchesTerms(s, terms)) result.Add(s);
            return result;
        }

        private static bool Matches(Clip c, ClipFilter filter, string[] terms)
        {
            switch (filter)
            {
                case ClipFilter.Text: if (c.Kind != ClipKind.Text) return false; break;
                case ClipFilter.Image: if (!c.HasThumb) return false; break;     // 画像ファイルは、画像にもファイルにも出す
                case ClipFilter.Url: if (c.Kind != ClipKind.Url) return false; break;
                case ClipFilter.Files: if (c.Kind != ClipKind.Files) return false; break;
            }
            return MatchesTerms(c, terms);
        }

        private static bool MatchesTerms(Clip c, string[] terms)
        {
            foreach (string term in terms)
                if (!ClipText.Contains(c.Text, term) && !ClipText.Contains(c.Title, term) && !ClipText.Contains(c.Folder, term))
                    return false;
            return true;
        }

        // ---- 画像 ----

        public byte[] EncryptImage(byte[] png)
        {
            return _crypto.Encrypt(png);
        }

        public byte[] ReadImage(Clip clip)
        {
            return _crypto.Decrypt(File.ReadAllBytes(ImagePath(clip.Id)));
        }

        public byte[] ReadThumb(Clip clip)
        {
            return _crypto.Decrypt(File.ReadAllBytes(ThumbPath(clip.Id)));
        }

        private string ImagePath(Guid id) => Path.Combine(_imageDir, id.ToString("N") + ".img");
        private string ThumbPath(Guid id) => Path.Combine(_imageDir, id.ToString("N") + ".thumb");

        private void DeleteImageFiles(Clip clip)
        {
            if (!clip.HasThumb) return;
            TryDelete(ImagePath(clip.Id));
            TryDelete(ThumbPath(clip.Id));
        }

        private static void TryDelete(string path)
        {
            // 消せなくても、次回起動時に DeleteOrphanImages が片付ける
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private void DeleteOrphanImages()
        {
            var known = new HashSet<string>(
                _clips.Concat(_snippets).Where(c => c.HasThumb).Select(c => c.Id.ToString("N")));
            foreach (string file in Directory.GetFiles(_imageDir))
                if (!known.Contains(Path.GetFileNameWithoutExtension(file))) TryDelete(file);
        }

        // ---- ファイルの読み書き ----

        private void Load()
        {
            bool broken = false;
            if (File.Exists(_logPath))
            {
                var map = new Dictionary<Guid, Clip>();
                var order = new List<Guid>();
                using (var fs = new FileStream(_logPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var reader = new BinaryReader(fs))
                {
                    while (fs.Position < fs.Length)
                    {
                        if (fs.Length - fs.Position < 4) { broken = true; break; }
                        int length = reader.ReadInt32();
                        if (length <= 0 || length > MaxRecordLength || length > fs.Length - fs.Position) { broken = true; break; }
                        byte[] data = reader.ReadBytes(length);
                        try { Apply(_crypto.Decrypt(data), map, order); }
                        catch (Exception e) when (e is InvalidDataException || e is IOException || e is CryptographicException || e is ArgumentException)
                        {
                            broken = true;   // この1件だけ飛ばして続ける
                        }
                    }
                }

                foreach (Guid id in order)
                {
                    if (!map.TryGetValue(id, out Clip clip)) continue;
                    map.Remove(id);
                    if (clip.IsSnippet) _snippets.Add(clip);
                    else _clips.Add(clip);
                }
                List<Clip> sorted = _clips.OrderByDescending(c => c.CopiedUtc).ToList();
                _clips.Clear();
                _clips.AddRange(sorted);
            }

            if (broken)
            {
                BrokenFileBackup = _logPath + ".broken-" + DateTime.Now.ToString("yyyyMMddHHmmss");
                File.Copy(_logPath, BrokenFileBackup, true);
            }

            if (broken || _staleRecords > 0) Compact();
            else OpenLog();
            if (!broken) DeleteOrphanImages();
        }

        private void Apply(byte[] payload, Dictionary<Guid, Clip> map, List<Guid> order)
        {
            using (var r = new BinaryReader(new MemoryStream(payload), Encoding.UTF8))
            {
                byte op = r.ReadByte();
                if (op == OpPut)
                {
                    Clip clip = Clip.Read(r);
                    if (map.ContainsKey(clip.Id)) _staleRecords++;
                    else order.Add(clip.Id);
                    map[clip.Id] = clip;
                }
                else if (op == OpDelete)
                {
                    map.Remove(new Guid(r.ReadBytes(16)));
                    _staleRecords += 2;
                }
                else throw new InvalidDataException("不明な記録です: " + op);
            }
        }

        private void OpenLog()
        {
            _log = new FileStream(_logPath, FileMode.Append, FileAccess.Write, FileShare.Read);
        }

        private void Append(byte op, Clip clip)
        {
            long end = _log.Length;
            try
            {
                WriteRecord(_log, op, clip);
                _log.Flush();
            }
            catch (IOException)
            {
                // ディスクがいっぱいなどで途中まで書けた分が残ると、その後の記録まで読めなくなる
                DropPartialRecord(end);
                throw;
            }
            if (_staleRecords <= 200 || _staleRecords <= _clips.Count + _snippets.Count) return;
            try { Compact(); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                // 整理できなくても記録は済んでいる。しばらくしてからやり直す。
                _staleRecords = 0;
            }
        }

        private void DropPartialRecord(long end)
        {
            // FileStream は書けなかった分を抱えたままなので、開き直してから切り詰める
            try { _log.Dispose(); } catch (IOException) { }
            using (var fs = new FileStream(_logPath, FileMode.Open, FileAccess.Write, FileShare.Read))
                if (fs.Length > end) fs.SetLength(end);
            OpenLog();
        }

        private void WriteRecord(Stream stream, byte op, Clip clip)
        {
            byte[] plain;
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms, Encoding.UTF8))
            {
                w.Write(op);
                if (op == OpDelete) w.Write(clip.Id.ToByteArray());
                else clip.Write(w);
                w.Flush();
                plain = ms.ToArray();
            }
            byte[] data = _crypto.Encrypt(plain);
            stream.Write(BitConverter.GetBytes(data.Length), 0, 4);
            stream.Write(data, 0, data.Length);
        }

        /// <summary>今ある分だけを新しいファイルに書き、入れ替える。</summary>
        private void Compact()
        {
            _log?.Dispose();
            _log = null;
            try
            {
                string temp = _logPath + ".tmp";
                using (var fs = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    for (int i = _clips.Count - 1; i >= 0; i--) WriteRecord(fs, OpPut, _clips[i]);
                    foreach (Clip s in _snippets) WriteRecord(fs, OpPut, s);
                    fs.Flush(true);
                }
                if (File.Exists(_logPath)) File.Replace(temp, _logPath, null);
                else File.Move(temp, _logPath);
                _staleRecords = 0;
            }
            finally
            {
                OpenLog();
            }
        }

        public void Dispose()
        {
            _log?.Dispose();
            _log = null;
        }

        // ---- 共通 ----

        public static string HashBytes(byte[] data)
        {
            using (var sha = SHA256.Create()) return Convert.ToBase64String(sha.ComputeHash(data));
        }

        private static string HashText(ClipKind kind, string text)
        {
            return HashBytes(Encoding.UTF8.GetBytes((int)kind + ":" + text));
        }
    }
}
