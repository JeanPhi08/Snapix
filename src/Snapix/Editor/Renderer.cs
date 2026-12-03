using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Snapix.Editor
{
    /// <summary>Draws the base image and all annotations. Used both for display and export.</summary>
    public static class Renderer
    {
        private static readonly Typeface TextTypeface = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        private static readonly Typeface StepTypeface = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

        public static FormattedText MakeText(string text, double size, Brush brush, Typeface face = null)
        {
            return new FormattedText(text ?? "", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                face ?? TextTypeface, Math.Max(4, size), brush, 1.0);
        }

        public static double TextPadding(double fontSize) => Math.Max(4, fontSize * 0.3);

        public static Color Contrast(Color c)
        {
            double lum = (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0;
            return lum > 0.6 ? Colors.Black : Colors.White;
        }

        private static Brush Frozen(Brush b) { b.Freeze(); return b; }
        private static Pen FrozenPen(Pen p) { p.Freeze(); return p; }

        public static void Render(DrawingContext dc, BitmapSource baseImage, IList<Shape> shapes)
        {
            dc.DrawImage(baseImage, new Rect(0, 0, baseImage.PixelWidth, baseImage.PixelHeight));
            int step = 0;
            foreach (var s in shapes)
            {
                if (s is StepShape) step++;
                if (s.IsEditing) continue;
                DrawShape(dc, baseImage, s, step);
            }
        }

        public static BitmapSource RenderToBitmap(BitmapSource baseImage, IList<Shape> shapes)
        {
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
                Render(dc, baseImage, shapes);
            var rtb = new RenderTargetBitmap(baseImage.PixelWidth, baseImage.PixelHeight, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            return rtb;
        }

        public static void DrawShape(DrawingContext dc, BitmapSource baseImage, Shape s, int stepNumber)
        {
            var color = s.MediaColor;
            var brush = Frozen(new SolidColorBrush(color));

            switch (s)
            {
                case HighlightShape h:
                    DrawEffect(dc, baseImage, h, EffectKind.Highlight);
                    break;
                case BlurShape b:
                    DrawEffect(dc, baseImage, b, EffectKind.Blur);
                    break;
                case PixelateShape p:
                    DrawEffect(dc, baseImage, p, EffectKind.Pixelate);
                    break;
                case BubbleShape bubble:
                    DrawBubble(dc, bubble, color, brush);
                    break;
                case StickerShape sticker:
                {
                    var img = EmojiRenderer.Get(sticker.Emoji);
                    var r = sticker.Rect;
                    double side = Math.Min(r.Width, r.Height);
                    if (img == null || side < 1) break;
                    var target = new Rect(r.Left + (r.Width - side) / 2, r.Top + (r.Height - side) / 2, side, side);
                    var group = new DrawingGroup();
                    RenderOptions.SetBitmapScalingMode(group, BitmapScalingMode.HighQuality);
                    group.Children.Add(new ImageDrawing(img, target));
                    group.Freeze();
                    dc.DrawDrawing(group);
                    break;
                }
                case RectShape r:
                {
                    var pen = FrozenPen(new Pen(brush, r.Thickness) { LineJoin = PenLineJoin.Miter });
                    dc.DrawRectangle(r.Filled ? brush : null, r.Filled ? null : pen, r.Rect);
                    break;
                }
                case EllipseShape e:
                {
                    var pen = FrozenPen(new Pen(brush, e.Thickness));
                    var rect = e.Rect;
                    dc.DrawEllipse(e.Filled ? brush : null, e.Filled ? null : pen,
                        new Point(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2), rect.Width / 2, rect.Height / 2);
                    break;
                }
                case ArrowShape a:
                    DrawArrow(dc, a, brush);
                    break;
                case LineShape l:
                {
                    var pen = FrozenPen(new Pen(brush, l.Thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
                    dc.DrawLine(pen, l.P1, l.P2);
                    break;
                }
                case FreehandShape f:
                {
                    var pts = f.GetPoints().ToList();
                    if (pts.Count == 0) break;
                    var pen = FrozenPen(new Pen(brush, f.Thickness)
                    {
                        StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round
                    });
                    if (pts.Count == 1)
                    {
                        dc.DrawEllipse(brush, null, pts[0], f.Thickness / 2, f.Thickness / 2);
                        break;
                    }
                    var geo = new StreamGeometry();
                    using (var ctx = geo.Open())
                    {
                        ctx.BeginFigure(pts[0], false, false);
                        ctx.PolyLineTo(pts.Skip(1).ToList(), true, true);
                    }
                    geo.Freeze();
                    dc.DrawGeometry(null, pen, geo);
                    break;
                }
                case TextShape t:
                    DrawText(dc, t, color, brush);
                    break;
                case StepShape st:
                    DrawStep(dc, st, color, brush, stepNumber);
                    break;
            }
        }

        private static void DrawArrow(DrawingContext dc, ArrowShape a, Brush brush)
        {
            var p1 = a.P1; var p2 = a.P2;
            var v = p2 - p1;
            double len = v.Length;
            if (len < 0.5) return;
            v /= len;
            double headLen = Math.Min(len, Math.Max(12, a.Thickness * 4));
            double headWidth = headLen * 0.85;
            var baseCenter = p2 - v * headLen;
            var normal = new Vector(-v.Y, v.X);
            var left = baseCenter + normal * headWidth / 2;
            var right = baseCenter - normal * headWidth / 2;

            var pen = FrozenPen(new Pen(brush, a.Thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Flat });
            dc.DrawLine(pen, p1, p2 - v * headLen * 0.6);

            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(p2, true, true);
                ctx.LineTo(left, true, true);
                ctx.LineTo(baseCenter + v * headLen * 0.15, true, true);
                ctx.LineTo(right, true, true);
            }
            geo.Freeze();
            dc.DrawGeometry(brush, FrozenPen(new Pen(brush, 1) { LineJoin = PenLineJoin.Round }), geo);
        }

        private static void DrawText(DrawingContext dc, TextShape t, Color color, Brush brush)
        {
            if (string.IsNullOrEmpty(t.Text)) return;
            switch (t.Style)
            {
                case TextStyleKind.Background:
                {
                    var contrast = Frozen(new SolidColorBrush(Contrast(color)));
                    var ft = MakeText(t.Text, t.FontSize, contrast);
                    double pad = TextPadding(t.FontSize);
                    var rect = new Rect(t.X, t.Y, ft.WidthIncludingTrailingWhitespace + pad * 2, ft.Height + pad * 2);
                    dc.DrawRoundedRectangle(brush, null, rect, pad * 0.8, pad * 0.8);
                    dc.DrawText(ft, new Point(t.X + pad, t.Y + pad));
                    break;
                }
                case TextStyleKind.Plain:
                {
                    var ft = MakeText(t.Text, t.FontSize, brush);
                    dc.DrawText(ft, new Point(t.X, t.Y));
                    break;
                }
                default:
                {
                    var ft = MakeText(t.Text, t.FontSize, brush);
                    var geo = ft.BuildGeometry(new Point(t.X, t.Y));
                    var outline = Frozen(new SolidColorBrush(Contrast(color)));
                    var pen = FrozenPen(new Pen(outline, Math.Max(2.5, t.FontSize / 7)) { LineJoin = PenLineJoin.Round });
                    dc.DrawGeometry(null, pen, geo);
                    dc.DrawGeometry(brush, null, geo);
                    break;
                }
            }
        }

        private static void DrawBubble(DrawingContext dc, BubbleShape b, Color color, Brush brush)
        {
            var r = b.Rect;
            if (r.Width < 1 || r.Height < 1) return;
            double radius = Math.Min(16, Math.Min(r.Width, r.Height) / 4);
            Geometry body = new RectangleGeometry(r, radius, radius);

            var center = new Point(r.Left + r.Width / 2, r.Top + r.Height / 2);
            if (!r.Contains(b.Tail))
            {
                var dir = b.Tail - center;
                if (dir.Length > 0.5)
                {
                    dir.Normalize();
                    var normal = new Vector(-dir.Y, dir.X);
                    double baseHalf = Math.Max(6, Math.Min(r.Width, r.Height) * 0.18);
                    var tail = new StreamGeometry();
                    using (var ctx = tail.Open())
                    {
                        ctx.BeginFigure(center + normal * baseHalf, true, true);
                        ctx.LineTo(b.Tail, true, true);
                        ctx.LineTo(center - normal * baseHalf, true, true);
                    }
                    body = new CombinedGeometry(GeometryCombineMode.Union, body, tail);
                }
            }
            body.Freeze();
            var contrast = Contrast(color);
            dc.DrawGeometry(brush, FrozenPen(new Pen(Frozen(new SolidColorBrush(Color.FromArgb(90, contrast.R, contrast.G, contrast.B))), 1.5)), body);

            if (!string.IsNullOrEmpty(b.Text) && !b.IsEditing)
            {
                double pad = TextPadding(b.FontSize);
                var ft = MakeText(b.Text, b.FontSize, Frozen(new SolidColorBrush(contrast)));
                ft.MaxTextWidth = Math.Max(10, r.Width - pad * 2);
                ft.MaxTextHeight = Math.Max(10, r.Height - pad);
                ft.TextAlignment = TextAlignment.Center;
                ft.Trimming = TextTrimming.CharacterEllipsis;
                double y = r.Top + Math.Max(pad / 2, (r.Height - ft.Height) / 2);
                dc.DrawText(ft, new Point(r.Left + pad, y));
            }
        }

        private static void DrawStep(DrawingContext dc, StepShape s, Color color, Brush brush, int number)
        {
            var c = new Point(s.X, s.Y);
            var contrast = Contrast(color);
            dc.DrawEllipse(brush, FrozenPen(new Pen(Frozen(new SolidColorBrush(contrast)), Math.Max(1.5, s.Radius / 10))), c, s.Radius, s.Radius);
            var ft = MakeText(number.ToString(CultureInfo.InvariantCulture), s.Radius * 1.1, Frozen(new SolidColorBrush(contrast)), StepTypeface);
            dc.DrawText(ft, new Point(c.X - ft.Width / 2, c.Y - ft.Height / 2));
        }

        // ---------- Effects ----------
        private enum EffectKind { Blur, Pixelate, Highlight }

        private static void DrawEffect(DrawingContext dc, BitmapSource baseImage, BoxShape s, EffectKind kind)
        {
            var r = s.Rect;
            int x = (int)Math.Floor(Math.Max(0, r.Left));
            int y = (int)Math.Floor(Math.Max(0, r.Top));
            int x2 = (int)Math.Ceiling(Math.Min(baseImage.PixelWidth, r.Right));
            int y2 = (int)Math.Ceiling(Math.Min(baseImage.PixelHeight, r.Bottom));
            if (x2 - x < 1 || y2 - y < 1) return;
            var ir = new Int32Rect(x, y, x2 - x, y2 - y);

            string key = $"{kind}|{RuntimeHelpers.GetHashCode(baseImage)}|{ir}|{s.Thickness}|{s.Color}";
            if (s.CacheKey != key || s.CacheImage == null)
            {
                s.CacheImage = kind switch
                {
                    EffectKind.Blur => Effects.Blur(baseImage, ir, (int)Math.Round(3 + s.Thickness * 1.5)),
                    EffectKind.Pixelate => Effects.Pixelate(baseImage, ir, (int)Math.Round(4 + s.Thickness * 1.5)),
                    _ => Effects.Highlight(baseImage, ir, s.MediaColor),
                };
                s.CacheKey = key;
                s.CacheRect = new Rect(ir.X, ir.Y, ir.Width, ir.Height);
            }
            dc.DrawImage(s.CacheImage, s.CacheRect);
        }
    }
}
