using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Koppe.Core;
using Koppe.Windows;

namespace Koppe.UI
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
                if (e.Key == Key.Escape) KeepSnippet();
                else return true;       // Tab や Enter は、ボタンの操作に使う
            }
            else if (EasyEditView.IsVisible)
            {
                if (e.Key == Key.Escape) BackToList();
                else if (e.Key == Key.Enter && ctrl) SaveEasy();
                else if (e.Key == Key.Enter && EasyNameBox.IsKeyboardFocused) FocusField(EasyBodyBox.IsVisible ? EasyBodyBox : (FrameworkElement)EasyEditOk);
                else return true;
            }
            else return false;
            e.Handled = true;
            return true;
        }

        // ---- 登録する、直す ----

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
            EasyEditTitle.Text = fresh ? "よく使うものを登録" : "登録したものを直す";
            EasyEditOk.Content = fresh ? "登録する" : "保存する";
            EasyDelete.Visibility = fresh ? Visibility.Collapsed : Visibility.Visible;
            SetText(EasyNameBox, clip.Title);
            SetText(EasyBodyBox, image ? "" : clip.Text);
            EasyBodyBox.Visibility = image ? Visibility.Collapsed : Visibility.Visible;
            EasyBodyExample.Opacity = image ? 0 : 1;
            EasyPaste.Visibility = !image && Copied() != null ? Visibility.Visible : Visibility.Collapsed;
            EasyBodyImage.Visibility = image ? Visibility.Visible : Visibility.Collapsed;
            EasyBodyImage.Source = image ? new ClipRow(clip, _store, 0).Thumb : null;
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

        private void OnEasyEditCancel(object sender, RoutedEventArgs e) => BackToList();
        private void OnEasyEditOk(object sender, RoutedEventArgs e) => SaveEasy();

        private void SaveEasy()
        {
            Clip clip = _editing;
            if (clip.Kind != ClipKind.Image)
            {
                string text = EasyBodyBox.Text;
                if (string.IsNullOrWhiteSpace(text)) { FocusField(EasyBodyBox); return; }
                clip.Text = text;
                clip.Kind = ClipText.IsUrl(text) ? ClipKind.Url : ClipKind.Text;
            }
            clip.Title = EasyNameBox.Text.Trim();
            _store.SaveSnippet(clip);
            BackToList();
            Reload(ClipFilter.Snippets, clip);
        }

        // ---- 消す ----

        private void OnEasyDelete(object sender, RoutedEventArgs e)
        {
            var row = new ClipRow(_editing, _store, 0);
            EasyAskName.Text = row.EasyPrimary;
            EasyAskBody.Text = row.EasySecondary;
            EasyAskBody.Visibility = row.EasySecondary.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            EasyAskView.Visibility = Visibility.Visible;
            FocusField(EasyKeep);       // うっかり Enter を押しても消えない
        }

        private void OnEasyKeep(object sender, RoutedEventArgs e) => KeepSnippet();

        private void KeepSnippet()
        {
            EasyAskView.Visibility = Visibility.Collapsed;
            FocusField(EasyNameBox);
        }

        private void OnEasyDeleteOk(object sender, RoutedEventArgs e)
        {
            Clip clip = _editing;
            BackToList();
            _store.Delete(clip);
            Reload(ClipFilter.Snippets);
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
