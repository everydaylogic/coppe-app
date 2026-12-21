using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using Microsoft.Win32;
using Coppe.Core;
using Coppe.Windows;

namespace Coppe.UI
{
    /// <summary>画像として保存。右クリックの「画像として保存…」から。</summary>
    internal partial class PanelWindow
    {
        /// <summary>
        /// 「画像として保存」の画面を開いている間。この間に Alt+V や常駐アイコンを押しても、パネルを閉じたり開き直したりしない。
        /// （_staying は続けて貼っている間にも立つので、別に持つ）
        /// </summary>
        private bool _savingImage;

        /// <summary>保存の画面を開いているなら、それを前に出して true。押したキーは、そのためだけに使う。</summary>
        private bool FrontSaveDialog()
        {
            if (!_savingImage) return false;
            IntPtr dialog = GetLastActivePopup(_hwnd);
            if (dialog != IntPtr.Zero && dialog != _hwnd) ForegroundWindow.Activate(dialog);
            return true;
        }

        [DllImport("user32.dll")] private static extern IntPtr GetLastActivePopup(IntPtr owner);

        private void SaveImage(Clip clip)
        {
            if (clip == null || clip.Kind != ClipKind.Image) return;
            if (_mode == Mode.Hold) KeepOpen();
            string folder = Directory.Exists(_settings.ImageFolder) ? _settings.ImageFolder : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
            var dialog = new SaveFileDialog
            {
                Title = "画像を保存する場所を選ぶ",
                Filter = "PNG 画像 (*.png)|*.png",
                DefaultExt = ".png",
                AddExtension = true,
                FileName = "coppe " + DateTime.Now.ToString("yyyy-MM-dd HHmm") + ".png",
                InitialDirectory = folder,
            };
            // 保存先を選んでいる間は、パネルが後ろに回っても閉じない
            IInputElement focused = System.Windows.Input.Keyboard.FocusedElement;
            _staying = _savingImage = true;
            bool chosen;
            try { chosen = dialog.ShowDialog(this) == true; }
            finally { _staying = _savingImage = false; }
            if (chosen)
            {
                bool saved = false;
                try
                {
                    File.WriteAllBytes(dialog.FileName, _store.ReadImage(clip));
                    saved = true;
                }
                catch (Exception e)
                {
                    Log.Write(e);
                    _notify("保存できませんでした", e is UnauthorizedAccessException ? "このフォルダには保存できません。別の場所を選んでください。" : e.Message);
                }
                finally { ImageTools.ReleaseMemoryLater(); }
                // 保存したフォルダを覚える。覚えられなくても、画像は保存できているので知らせない
                if (saved)
                {
                    try
                    {
                        _settings.ImageFolder = Path.GetDirectoryName(dialog.FileName) ?? "";
                        _saveSettings();
                    }
                    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Log.Write(e); }
                }
            }
            if (_mode == Mode.Open) { ActivatePanel(); FocusField(focused as FrameworkElement ?? ListFocus); }
        }
    }
}
