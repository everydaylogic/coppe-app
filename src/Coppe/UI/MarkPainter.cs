using System;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Coppe.Core;
using Coppe.Windows;

namespace Coppe.UI
{
    /// <summary>四角と矢印を描く。画面で見せるときと、画像に焼き付けるときで同じものを使い、見たとおりに仕上げる。</summary>
    internal static class MarkPainter
    {
        // 編集画面で見たときの太さ（px）。画面の一部を切り取った画像なら、仕上がりで2〜3pxになる。3 だと、画面全体の画像では太すぎた
        private const double Line = 2, Edge = 0.8;

        private static readonly Brush Red = Solid(0xE5, 0x28, 0x1F), Black = Solid(0x11, 0x11, 0x11), White = Solid(0xFF, 0xFF, 0xFF);

        private static Brush Solid(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }

        /// <summary>
        /// a と b は、描く先の座標。unit は太さの基準。どんな画像の上でも見えるよう、反対の明るさのふちを付ける。
        /// ふちは影（Effect）ではなく、太い線を下に重ねて描く。影は動かすたびに計算し直しになって重い。
        /// </summary>
        public static void Draw(DrawingContext dc, MarkTool kind, MarkColor color, Point a, Point b, double unit)
        {
            Brush ink = color == MarkColor.Red ? Red : color == MarkColor.Black ? Black : White, edge = color == MarkColor.White ? Black : White;
            if (kind == MarkTool.Box)
            {
                var box = new Rect(a, b);
                double round = Math.Min(3 * unit, Math.Min(box.Width, box.Height) / 2);
                dc.DrawRoundedRectangle(null, Stroke(edge, (Line + Edge * 2) * unit), box, round, round);
                dc.DrawRoundedRectangle(null, Stroke(ink, Line * unit), box, round, round);
                return;
            }
            Point[] shape = ImageEdit.ArrowShape(new Spot(a.X, a.Y), new Spot(b.X, b.Y), unit).Select(s => new Point(s.X, s.Y)).ToArray();
            var outline = new StreamGeometry();
            using (StreamGeometryContext g = outline.Open())
            {
                g.BeginFigure(shape[0], true, true);
                g.PolyLineTo(shape.Skip(1).ToList(), true, true);
            }
            outline.Freeze();
            dc.DrawGeometry(edge, Stroke(edge, Edge * 2 * unit), outline);
            dc.DrawGeometry(ink, null, outline);
        }

        private static Pen Stroke(Brush brush, double width)
        {
            var pen = new Pen(brush, width) { LineJoin = PenLineJoin.Round };
            pen.Freeze();
            return pen;
        }

        /// <summary>直した画像を作る。切り抜き、回し、縮めてから、仕上がりの大きさで描くので、線はぼやけない。</summary>
        public static BitmapSource Build(BitmapSource full, ImageEdit edit)
        {
            BitmapSource source = full;
            if (edit.Crop is Frame crop)
            {
                source = new CroppedBitmap(full, new Int32Rect((int)crop.Left, (int)crop.Top, (int)crop.Width, (int)crop.Height));
                source.Freeze();
            }
            int width = edit.OutWidth, height = edit.OutHeight;
            BitmapSource plain = ImageTools.TurnAndResize(source, edit.Turn, width, height);
            if (edit.Marks.Count == 0) return plain;

            Frame shown = edit.TurnedCrop;
            double sx = width / shown.Width, sy = height / shown.Height;
            Point At(Spot original)
            {
                Spot p = edit.ToTurned(original);
                return new Point((p.X - shown.Left) * sx, (p.Y - shown.Top) * sy);
            }
            var drawing = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(drawing, BitmapScalingMode.NearestNeighbor);
            using (DrawingContext dc = drawing.RenderOpen())
            {
                dc.DrawImage(plain, new Rect(0, 0, width, height));
                // うんと縮めても、線が見えなくならないように
                double unit = Math.Max(2 / Line, edit.Unit * Math.Min(sx, sy));
                foreach (Mark mark in edit.Marks) Draw(dc, mark.Kind, mark.Color, At(mark.A), At(mark.B), unit);
            }
            var whole = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            whole.Render(drawing);
            whole.Freeze();
            return ImageTools.TurnAndResize(whole, 0, width, height);      // メモリの中だけの、ふつうの形の画像にする
        }
    }
}
