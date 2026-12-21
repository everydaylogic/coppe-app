using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using Coppe.Core;
using Coppe.Windows;
using Microsoft.Win32;

namespace Coppe.UI
{
    /// <summary>登録したものなどをパスワード付きのファイルに書き出す、またはそこから読み込む。</summary>
    internal partial class BackupWindow : Window
    {
        private const string FileTypes = "coppe の書き出しファイル (*.coppe)|*.coppe";

        private readonly ClipStore _store;
        private readonly string _importFrom;    // 読み込むファイル。書き出しなら null
        private bool _working;
        private string _done;

        private BackupWindow(Window owner, ClipStore store, string importFrom)
        {
            InitializeComponent();
            Theme.Follow(this);
            Owner = owner;
            _store = store;
            _importFrom = importFrom;
            bool export = importFrom == null;
            Title = export ? "書き出す" : "読み込む";
            OkButton.Content = Title;
            ExportFields.Visibility = WarnBox.Visibility = export ? Visibility.Visible : Visibility.Collapsed;
            // 日本語は文字の途中で折り返されるので、言葉の切れ目で改行しておく
            IntroText.Text = export
                ? "登録したものとピン留めを、1つのファイルに\nまとめます。別のパソコンへの引っ越しや、\n控えに使えます。"
                : Path.GetFileName(importFrom) + " を読み込みます。\n今ある履歴や登録したものは、消えずに残ります。";
            PasswordLabel.Text = export ? "パスワード（" + Backup.MinPasswordLength + "文字以上）" : "書き出したときのパスワード";
            Loaded += (s, e) => PasswordField.Focus();
        }

        /// <returns>終わったことの知らせ。やめたときは null。</returns>
        public static string Export(Window owner, ClipStore store)
        {
            var window = new BackupWindow(owner, store, null);
            window.ShowDialog();
            return window._done;
        }

        /// <returns>終わったことの知らせ。やめたときは null。</returns>
        public static string Import(Window owner, ClipStore store)
        {
            var dialog = new OpenFileDialog { Filter = FileTypes, Title = "読み込むファイルを選ぶ" };
            if (dialog.ShowDialog(owner) != true) return null;
            var window = new BackupWindow(owner, store, dialog.FileName);
            window.ShowDialog();
            return window._done;
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            if (_working) e.Cancel = true;
            base.OnClosing(e);
        }

        private async void OnOk(object sender, RoutedEventArgs e)
        {
            string password = PasswordField.Password;
            ErrorText.Visibility = Visibility.Collapsed;
            string path = _importFrom;
            if (path == null)
            {
                if (password.Length < Backup.MinPasswordLength) { Fail("パスワードは" + Backup.MinPasswordLength + "文字以上にしてください。"); return; }
                if (password != AgainField.Password) { Fail("2つのパスワードが違います。"); return; }
                var dialog = new SaveFileDialog
                {
                    Filter = FileTypes, Title = "書き出す場所を選ぶ",
                    FileName = "coppe-" + DateTime.Now.ToString("yyyyMMdd") + ".coppe",
                };
                if (dialog.ShowDialog(this) != true) return;
                path = dialog.FileName;
            }

            SetWorking(true);
            string done = null;
            try
            {
                done = _importFrom == null
                    ? await ExportTo(path, password, HistoryBox.IsChecked == true)
                    : await ImportFrom(path, password);
            }
            catch (Backup.WrongPasswordException error) { Fail(error.Message); }
            catch (InvalidDataException error) { Fail(error.Message); }
            catch (Exception error)
            {
                Log.Write(error);
                Fail((_importFrom == null ? "書き出せませんでした。" : "最後まで読み込めませんでした。") + "\n" + error.Message);
            }
            finally { SetWorking(false); }
            if (done == null) return;
            _done = done;       // 設定の画面に、その場で出す
            Close();
        }

        private void Fail(string message)
        {
            ErrorText.Text = message;
            ErrorText.Visibility = Visibility.Visible;
            PasswordField.Focus();
            PasswordField.SelectAll();
        }

        private void SetWorking(bool working)
        {
            _working = working;
            OkButton.IsEnabled = CancelButton.IsEnabled = PasswordField.IsEnabled = ExportFields.IsEnabled = !working;
            OkButton.Content = working ? Title.Replace("す", "しています…").Replace("む", "んでいます…") : Title;
        }

        // ---- 書き出し ----

        private async Task<string> ExportTo(string path, string password, bool history)
        {
            List<Clip> clips = _store.ToExport(history);
            int missing = 0;
            int count = await Task.Run(() =>
            {
                // 途中で失敗しても、前からあるファイルを壊さないよう、別の名前で書いてから入れ替える
                string temp = path + ".tmp";
                try
                {
                    int written;
                    using (var fs = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        written = Backup.Write(fs, password, Items(clips, () => missing++));
                        fs.Flush(true);
                    }
                    // 先に消してから名前を変えると、名前を変えられなかったとき（同期ソフトがつかんでいたなど）に両方なくなる。入れ替えは一度に
                    if (File.Exists(path)) File.Replace(temp, path, null);
                    else File.Move(temp, path);
                    return written;
                }
                catch
                {
                    try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                    throw;
                }
            });
            ImageTools.ReleaseMemoryLater();
            return count + "件を書き出しました。" + (missing > 0 ? "\n" + missing + "件の画像は、読めなかったので入っていません。" : "");
        }

        private IEnumerable<Backup.Item> Items(List<Clip> clips, Action missing)
        {
            foreach (Clip clip in clips)
            {
                var item = new Backup.Item { Clip = clip };
                if (clip.Kind == ClipKind.Image)
                {
                    try
                    {
                        item.Png = _store.ReadImage(clip);
                        item.Thumb = _store.ReadThumb(clip);
                    }
                    catch (Exception e) when (e is IOException || e is InvalidDataException)
                    {
                        Log.Write(e);
                        missing();
                        continue;
                    }
                }
                else if (clip.IsImageFile)
                {
                    // 画像ファイルのサムネイル。読めなくても、ファイルとしては書き出せる
                    try { item.Thumb = _store.ReadThumb(clip); }
                    catch (Exception e) when (e is IOException || e is InvalidDataException || e is System.Security.Cryptography.CryptographicException) { Log.Write(e); }
                }
                yield return item;
            }
        }

        // ---- 読み込み ----

        private async Task<string> ImportFrom(string path, string password)
        {
            int added = 0;
            int count = await Task.Run(() =>
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    // 途中で壊れているファイルを半分だけ取り込まないよう、先に最後まで確かめる
                    Backup.Read(fs, password, item => { });
                    fs.Position = 0;
                    return Backup.Read(fs, password, item =>
                    {
                        byte[] png = item.Png == null ? null : _store.EncryptImage(item.Png);
                        byte[] thumb = item.Thumb == null ? null : _store.EncryptImage(item.Thumb);
                        Dispatcher.Invoke(() => { if (_store.Import(item.Clip, png, thumb)) added++; });
                    });
                }
            });
            ImageTools.ReleaseMemoryLater();
            if (count == 0) return "中身が空のファイルでした。";
            if (added == 0) return "すべて、すでに入っています。";
            return added + "件を読み込みました。" + (added < count ? "\nほかの" + (count - added) + "件は、すでに入っていました。" : "");
        }
    }
}
