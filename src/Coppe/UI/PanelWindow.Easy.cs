using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Coppe.Core;
using Coppe.Windows;

namespace Coppe.UI
{
    // かんたんモードの、登録と設定の画面。
    internal partial class PanelWindow
    {
        private void CloseEasyViews()
        {
            EasyEditView.Visibility = EasyAskView.Visibility = EasySettingsView.Visibility = Visibility.Collapsed;
            SetText(EasyNameBox, "");
            SetText(EasyBodyBox, "");
            EasyBodyImage.Source = null;
        }

        /// <summary>かんたんモードの画面で使うキー。使ったら true。</summary>
        private bool OnEasyKey(KeyEventArgs e, bool ctrl)
        {
            if (EasySettingsView.IsVisible)
            {
                if (e.Key == Key.Escape) CloseEasySettings();
            }
            else if (EasyAskView.IsVisible)
            {
                if (e.Key == Key.Escape) KeepEasy();
                else return true;       // Tab や Enter は、ボタンの操作に使う
            }
            else if (EasyEditView.IsVisible)
            {
                if (e.Key == Key.Escape) CancelEasy();
                else if (e.Key == Key.Enter && ctrl) SaveEasy();
                else if (e.Key == Key.Enter && EasyNameBox.IsKeyboardFocused) FocusField(EasyBodyBox.IsVisible ? EasyBodyBox : (FrameworkElement)EasyEditOk);
                else return true;
            }
            else return false;
            e.Handled = true;
            return true;
        }

        // ---- 登録する、編集 ----

        private void OnEasyAdd(object sender, RoutedEventArgs e) => EditEasy(new Clip { IsSnippet = true });
        private void OnEasyFix(object sender, RoutedEventArgs e) => EditEasy(((ClipRow)((FrameworkElement)sender).DataContext).Clip);

        private void EditEasy(Clip clip)
        {
            bool fresh = !_store.Snippets.Contains(clip), image = clip.Kind == ClipKind.Image;
            _keys.Stop();
            _mode = Mode.Edit;
            _viewTick = Environment.TickCount;
            _editing = clip;
            _editingSnippet = true;
            EasyEditTitle.Text = fresh ? "よく使うものを登録" : "登録したものを編集";
            EasyEditOk.Content = fresh ? "登録する" : "保存する";
            EasyDelete.Visibility = fresh ? Visibility.Collapsed : Visibility.Visible;
            SetText(EasyNameBox, clip.Title);
            _easyNamed = false;
            EasyNameNote.Visibility = Visibility.Collapsed;
            SetText(EasyBodyBox, image ? "" : clip.Text);
            _startTitle = EasyNameBox.Text;
            _startBody = EasyBodyBox.Text;
            EasyBodyBox.Visibility = image ? Visibility.Collapsed : Visibility.Visible;
            EasyBodyExample.Opacity = image ? 0 : 1;
            EasyPaste.Visibility = !image && Copied() != null ? Visibility.Visible : Visibility.Collapsed;
            EasyBodyImage.Visibility = image ? Visibility.Visible : Visibility.Collapsed;
            EasyBodyImage.Source = image ? new ClipRow(clip, _store).Thumb : null;
            EasyEditView.Visibility = Visibility.Visible;
            ActivatePanel();
            FocusField(EasyNameBox);
            EasyNameBox.CaretIndex = EasyNameBox.Text.Length;
            // 名前も内容も、ふつうは日本語で書く
            InputMethod.Current.ImeState = InputMethodState.On;
        }

        /// <summary>一番新しくコピーした文字。</summary>
        private Clip Copied() => _store.Clips.FirstOrDefault(c => IsText(c) && c.Text.Length <= MaxEditLength);

        private void OnEasyPaste(object sender, RoutedEventArgs e)
        {
            Clip copied = Copied();
            if (copied == null) return;
            EasyBodyBox.Text = copied.Text;
            FocusField(EasyBodyBox);
            EasyBodyBox.CaretIndex = EasyBodyBox.Text.Length;
        }

        private void OnEasyEditCancel(object sender, RoutedEventArgs e) => CancelEasy();

        /// <summary>直したのに戻ろうとしたら、確かめる。うっかり押して、打った文が消えないように。</summary>
        private void CancelEasy()
        {
            if (EasyNameBox.Text == _startTitle && EasyBodyBox.Text == _startBody) { BackToList(); return; }
            bool fresh = !_store.Snippets.Contains(_editing);
            EasyAsk("変更を保存せずに戻りますか？", null, fresh ? "入力した内容は、保存されません。" : "直した内容は、保存されません。",
                "編集を続ける", "保存せずに戻る", "保存せずに戻る", BackToList);
        }
        private void OnEasyEditOk(object sender, RoutedEventArgs e) => SaveEasy();

        /// <summary>同じ名前があったので、名前を確かめてもらった後。</summary>
        private bool _easyNamed;

        private void SaveEasy()
        {
            Clip clip = _editing;
            if (clip.Kind != ClipKind.Image)
            {
                string text = EasyBodyBox.Text;
                if (string.IsNullOrWhiteSpace(text)) { FocusField(EasyBodyBox); return; }
                if (TooLong(text)) { FocusField(EasyBodyBox); return; }
                clip.Text = text;
                clip.Kind = ClipText.IsUrl(text) ? ClipKind.Url : ClipKind.Text;
            }
            // 同じ名前がもうあれば、「〜 2」を入れて、もう一度押してもらう（ふつうの画面と同じ決まり）
            if (!_easyNamed && NameTaken(EasyNameBox.Text, clip.Folder, clip))
            {
                _easyNamed = true;
                EasyNameBox.Text = FreeName(EasyNameBox.Text, clip.Folder, false, clip);
                EasyNameNote.Visibility = Visibility.Visible;
                FocusField(EasyNameBox);
                EasyNameBox.SelectAll();
                return;
            }
            clip.Title = EasyNameBox.Text.Trim();
            _store.SaveSnippet(clip);
            BackToList();
            Reload(ClipFilter.Snippets, clip);
        }

        // ---- 消す ----

        private void OnEasyDelete(object sender, RoutedEventArgs e)
        {
            EasyAsk("消しますか？", new ClipRow(_editing, _store), "消すと、元には戻せません。", "消さない", "消す", "本当に消す", () =>
            {
                Clip clip = _editing;
                BackToList();
                _store.Delete(clip);
                Reload(ClipFilter.Snippets);
            });
        }

        // ---- 確かめる ----

        private Action _easyYes;

        /// <summary>かんたんモードの確かめ。画面いっぱいに大きく出す。最初は「しない方」を選んでおく。</summary>
        private void EasyAsk(string title, ClipRow item, string note, string keep, string go, string goName, Action yes)
        {
            EasyAskTitle.Text = title;
            EasyAskItem.Visibility = item == null ? Visibility.Collapsed : Visibility.Visible;
            if (item != null)
            {
                EasyAskName.Text = item.EasyPrimary;
                EasyAskBody.Text = item.EasySecondary;
                EasyAskBody.Visibility = item.EasySecondary.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            EasyAskNote.Text = note;
            EasyKeep.Content = keep;
            EasyGo.Content = go;
            AutomationProperties.SetName(EasyGo, goName);
            _easyYes = yes;
            EasyAskView.Visibility = Visibility.Visible;
            FocusField(EasyKeep);       // うっかり Enter を押しても、何も起きない
        }

        private void OnEasyKeep(object sender, RoutedEventArgs e) => KeepEasy();

        private void KeepEasy()
        {
            EasyAskView.Visibility = Visibility.Collapsed;
            _easyYes = null;
            FocusField(EasyNameBox);
        }

        private void OnEasyGo(object sender, RoutedEventArgs e)
        {
            Action yes = _easyYes;
            EasyAskView.Visibility = Visibility.Collapsed;
            _easyYes = null;
            yes?.Invoke();
        }

        // ---- 設定 ----

        private void OnEasySettings(object sender, RoutedEventArgs e)
        {
            _loading = true;
            EasySizeNormal.IsChecked = !_settings.EasyLarge;
            EasySizeLarge.IsChecked = _settings.EasyLarge;
            bool start = AutoStart.IsEnabled;
            EasyStartYes.IsChecked = start;
            EasyStartNo.IsChecked = !start;
            _loading = false;
            _viewTick = Environment.TickCount;
            EasySettingsView.Visibility = Visibility.Visible;
        }

        private void OnEasySize(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            _settings.EasyLarge = EasySizeLarge.IsChecked == true;
            _saveSettings();
            ApplyEasy();
            PlaceAgain();
        }

        private void OnEasyStart(object sender, RoutedEventArgs e)
        {
            if (!_loading) AutoStart.Set(EasyStartYes.IsChecked == true);
        }

        private void OnEasySettingsClose(object sender, RoutedEventArgs e) => CloseEasySettings();

        private void CloseEasySettings()
        {
            EasySettingsView.Visibility = Visibility.Collapsed;
            _viewTick = Environment.TickCount;
            FocusField(ListFocus);
        }

        private void OnEasyMoreSettings(object sender, RoutedEventArgs e) => OnSettingsButton(sender, e);
    }
}
