using System;

namespace Coppe.Core
{
    /// <summary>
    /// マウスポインターの設定が、Windows の標準のままかを見分ける。
    /// 大きさや色を変えている人には、自作のカーソルを出さない（そこだけ小さくなったり、色が違ったりして見失うため）。
    /// </summary>
    public static class PointerLook
    {
        /// <summary>
        /// baseSize は「マウスポインターのサイズ」（標準は 32。設定がなければ null）、arrow は使っている矢印のファイル（設定がなければ空）。
        /// 大きさや色を変えると、Windows は矢印を別のファイルに差し替える。
        /// </summary>
        public static bool IsStandard(object baseSize, string arrow)
        {
            if (baseSize is int size && size > 0 && size != 32) return false;
            if (string.IsNullOrWhiteSpace(arrow)) return true;
            string name = arrow.Trim().Trim('"');
            name = name.Substring(name.LastIndexOfAny(new[] { '\\', '/' }) + 1);
            return name.Equals("aero_arrow.cur", StringComparison.OrdinalIgnoreCase);
        }
    }
}
