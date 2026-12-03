using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Media;

namespace Snapix.Editor
{
    public enum TextStyleKind { Outline = 0, Background = 1, Plain = 2 }

    /// <summary>Base class of every annotation. Coordinates are in image pixels.</summary>
    [JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
    [JsonDerivedType(typeof(RectShape), "rect")]
    [JsonDerivedType(typeof(EllipseShape), "ellipse")]
    [JsonDerivedType(typeof(LineShape), "line")]
    [JsonDerivedType(typeof(ArrowShape), "arrow")]
    [JsonDerivedType(typeof(FreehandShape), "freehand")]
    [JsonDerivedType(typeof(HighlightShape), "highlight")]
    [JsonDerivedType(typeof(BlurShape), "blur")]
    [JsonDerivedType(typeof(PixelateShape), "pixelate")]
    [JsonDerivedType(typeof(TextShape), "text")]
    [JsonDerivedType(typeof(BubbleShape), "bubble")]
    [JsonDerivedType(typeof(StepShape), "step")]
    [JsonDerivedType(typeof(StickerShape), "sticker")]
    public abstract class Shape
    {
        public string Color { get; set; } = "#FFE53935";
        public double Thickness { get; set; } = 4;

        [JsonIgnore] public bool IsEditing { get; set; }

        // Cache for effect shapes (blur, pixelate, highlight).
        [JsonIgnore] internal string CacheKey;
        [JsonIgnore] internal ImageSource CacheImage;
        [JsonIgnore] internal Rect CacheRect;

        public abstract Rect Bounds { get; }
        public abstract void Move(double dx, double dy);

        public virtual bool HitTest(Point p, double tol)
        {
            var b = Bounds;
            b.Inflate(tol, tol);
            return b.Contains(p);
        }

        /// <summary>Handles for resizing; id is passed back to <see cref="MoveHandle"/>.</summary>
        public virtual IEnumerable<(int id, Point pos)> Handles() => Enumerable.Empty<(int, Point)>();
        public virtual void MoveHandle(int id, Point p, bool constrain) { }

        /// <summary>Whether the shape is too small to keep after creation.</summary>
        public virtual bool IsDegenerate => Bounds.Width < 3 && Bounds.Height < 3;

        public virtual Shape Clone() => (Shape)MemberwiseClone();

        [JsonIgnore]
        public Color MediaColor
        {
            get
            {
                try { return (Color)ColorConverter.ConvertFromString(Color); }
                catch { return Colors.Red; }
            }
        }

        public static double Dist(Point a, Point b) => (a - b).Length;

        public static double DistToSegment(Point p, Point a, Point b)
        {
            var ab = b - a;
            double len2 = ab.LengthSquared;
            if (len2 < 1e-9) return Dist(p, a);
            double t = Math.Max(0, Math.Min(1, Vector.Multiply(p - a, ab) / len2));
            return Dist(p, a + t * ab);
        }

        private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = false };

        public static string Serialize(IEnumerable<Shape> shapes) => JsonSerializer.Serialize(shapes.ToList(), JsonOpts);

        public static List<Shape> Deserialize(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new List<Shape>();
            try { return JsonSerializer.Deserialize<List<Shape>>(json, JsonOpts) ?? new List<Shape>(); }
            catch { return new List<Shape>(); }
        }
    }

    /// <summary>Shape defined by a rectangle (X, Y, W, H, always normalized).</summary>
    public abstract class BoxShape : Shape
    {
        public double X { get; set; }
        public double Y { get; set; }
        public double W { get; set; }
        public double H { get; set; }

        [JsonIgnore] public Rect Rect => new Rect(X, Y, Math.Max(0, W), Math.Max(0, H));
        public override Rect Bounds => Rect;

        public override void Move(double dx, double dy) { X += dx; Y += dy; }

        public void SetFromPoints(Point a, Point b, bool square)
        {
            if (square)
            {
                double d = Math.Max(Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y));
                b = new Point(a.X + Math.Sign(b.X - a.X == 0 ? 1 : b.X - a.X) * d, a.Y + Math.Sign(b.Y - a.Y == 0 ? 1 : b.Y - a.Y) * d);
            }
            X = Math.Min(a.X, b.X);
            Y = Math.Min(a.Y, b.Y);
            W = Math.Abs(b.X - a.X);
            H = Math.Abs(b.Y - a.Y);
        }

        // Handles: 0 TL, 1 T, 2 TR, 3 R, 4 BR, 5 B, 6 BL, 7 L
        public override IEnumerable<(int id, Point pos)> Handles()
        {
            var r = Rect;
            yield return (0, r.TopLeft);
            yield return (1, new Point(r.Left + r.Width / 2, r.Top));
            yield return (2, r.TopRight);
            yield return (3, new Point(r.Right, r.Top + r.Height / 2));
            yield return (4, r.BottomRight);
            yield return (5, new Point(r.Left + r.Width / 2, r.Bottom));
            yield return (6, r.BottomLeft);
            yield return (7, new Point(r.Left, r.Top + r.Height / 2));
        }

        public override void MoveHandle(int id, Point p, bool constrain)
        {
            double l = X, t = Y, r = X + W, b = Y + H;
            switch (id)
            {
                case 0: l = p.X; t = p.Y; break;
                case 1: t = p.Y; break;
                case 2: r = p.X; t = p.Y; break;
                case 3: r = p.X; break;
                case 4: r = p.X; b = p.Y; break;
                case 5: b = p.Y; break;
                case 6: l = p.X; b = p.Y; break;
                case 7: l = p.X; break;
                default: return;
            }
            X = Math.Min(l, r); W = Math.Abs(r - l);
            Y = Math.Min(t, b); H = Math.Abs(b - t);
        }
    }

    public class RectShape : BoxShape
    {
        public bool Filled { get; set; }

        public override bool HitTest(Point p, double tol)
        {
            var outer = Rect; outer.Inflate(tol + Thickness / 2, tol + Thickness / 2);
            if (!outer.Contains(p)) return false;
            if (Filled) return true;
            var inner = Rect; inner.Inflate(-(tol + Thickness / 2), -(tol + Thickness / 2));
            return inner.IsEmpty || !inner.Contains(p);
        }
    }

    public class EllipseShape : BoxShape
    {
        public bool Filled { get; set; }

        public override bool HitTest(Point p, double tol)
        {
            var r = Rect;
            double cx = r.Left + r.Width / 2, cy = r.Top + r.Height / 2;
            double extra = tol + Thickness / 2;
            double ro = Norm(p, cx, cy, r.Width / 2 + extra, r.Height / 2 + extra);
            if (ro > 1) return false;
            if (Filled) return true;
            double ix = r.Width / 2 - extra, iy = r.Height / 2 - extra;
            if (ix <= 0 || iy <= 0) return true;
            return Norm(p, cx, cy, ix, iy) >= 1;
        }

        private static double Norm(Point p, double cx, double cy, double rx, double ry)
        {
            double dx = (p.X - cx) / rx, dy = (p.Y - cy) / ry;
            return dx * dx + dy * dy;
        }
    }

    public class HighlightShape : BoxShape
    {
        public HighlightShape() { Color = "#FFFFEB3B"; }
    }

    public class BlurShape : BoxShape { }

    public class PixelateShape : BoxShape { }

    public class LineShape : Shape
    {
        public double X1 { get; set; }
        public double Y1 { get; set; }
        public double X2 { get; set; }
        public double Y2 { get; set; }

        [JsonIgnore] public Point P1 { get => new Point(X1, Y1); set { X1 = value.X; Y1 = value.Y; } }
        [JsonIgnore] public Point P2 { get => new Point(X2, Y2); set { X2 = value.X; Y2 = value.Y; } }

        public override Rect Bounds => new Rect(P1, P2);
        public override void Move(double dx, double dy) { X1 += dx; Y1 += dy; X2 += dx; Y2 += dy; }

        public override bool HitTest(Point p, double tol) => DistToSegment(p, P1, P2) <= tol + Thickness / 2 + 2;

        public override bool IsDegenerate => Dist(P1, P2) < 4;

        public override IEnumerable<(int id, Point pos)> Handles()
        {
            yield return (0, P1);
            yield return (1, P2);
        }

        public override void MoveHandle(int id, Point p, bool constrain)
        {
            if (id == 0) P1 = constrain ? Snap45(P2, p) : p;
            else if (id == 1) P2 = constrain ? Snap45(P1, p) : p;
        }

        public static Point Snap45(Point origin, Point p)
        {
            var v = p - origin;
            double angle = Math.Atan2(v.Y, v.X);
            double snapped = Math.Round(angle / (Math.PI / 4)) * (Math.PI / 4);
            double len = v.Length;
            return new Point(origin.X + Math.Cos(snapped) * len, origin.Y + Math.Sin(snapped) * len);
        }
    }

    public class ArrowShape : LineShape { }

    public class FreehandShape : Shape
    {
        public List<double> Points { get; set; } = new();

        public IEnumerable<Point> GetPoints()
        {
            for (int i = 0; i + 1 < Points.Count; i += 2)
                yield return new Point(Points[i], Points[i + 1]);
        }

        public void Add(Point p) { Points.Add(p.X); Points.Add(p.Y); }

        public override Rect Bounds
        {
            get
            {
                if (Points.Count < 2) return Rect.Empty;
                double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
                foreach (var p in GetPoints())
                {
                    minX = Math.Min(minX, p.X); minY = Math.Min(minY, p.Y);
                    maxX = Math.Max(maxX, p.X); maxY = Math.Max(maxY, p.Y);
                }
                return new Rect(minX, minY, maxX - minX, maxY - minY);
            }
        }

        public override void Move(double dx, double dy)
        {
            for (int i = 0; i + 1 < Points.Count; i += 2) { Points[i] += dx; Points[i + 1] += dy; }
        }

        public override bool HitTest(Point p, double tol)
        {
            var pts = GetPoints().ToList();
            if (pts.Count == 1) return Dist(p, pts[0]) <= tol + Thickness;
            for (int i = 1; i < pts.Count; i++)
                if (DistToSegment(p, pts[i - 1], pts[i]) <= tol + Thickness / 2 + 2) return true;
            return false;
        }

        public override bool IsDegenerate => Points.Count < 2;

        public override Shape Clone()
        {
            var c = (FreehandShape)MemberwiseClone();
            c.Points = new List<double>(Points);
            return c;
        }
    }

    public class TextShape : Shape
    {
        public double X { get; set; }
        public double Y { get; set; }
        public string Text { get; set; } = "";
        public double FontSize { get; set; } = 24;
        public TextStyleKind Style { get; set; } = TextStyleKind.Outline;

        public override Rect Bounds
        {
            get
            {
                var ft = Renderer.MakeText(string.IsNullOrEmpty(Text) ? " " : Text, FontSize, Brushes.Black);
                double pad = Style == TextStyleKind.Background ? Renderer.TextPadding(FontSize) : 0;
                return new Rect(X, Y, ft.WidthIncludingTrailingWhitespace + pad * 2, ft.Height + pad * 2);
            }
        }

        public override void Move(double dx, double dy) { X += dx; Y += dy; }
        public override bool IsDegenerate => string.IsNullOrWhiteSpace(Text);
    }

    public class BubbleShape : BoxShape
    {
        public string Text { get; set; } = "";
        public double FontSize { get; set; } = 20;
        public double TailX { get; set; }
        public double TailY { get; set; }

        [JsonIgnore] public Point Tail { get => new Point(TailX, TailY); set { TailX = value.X; TailY = value.Y; } }

        public override Rect Bounds
        {
            get
            {
                var r = Rect;
                r.Union(Tail);
                return r;
            }
        }

        public override bool HitTest(Point p, double tol)
        {
            var r = Rect; r.Inflate(tol, tol);
            return r.Contains(p) || Shape.DistToSegment(p, new Point(X + W / 2, Y + H / 2), Tail) < tol + 6;
        }

        public override void Move(double dx, double dy) { base.Move(dx, dy); TailX += dx; TailY += dy; }

        public override IEnumerable<(int id, Point pos)> Handles()
        {
            foreach (var h in base.Handles()) yield return h;
            yield return (100, Tail);
        }

        public override void MoveHandle(int id, Point p, bool constrain)
        {
            if (id == 100) Tail = p;
            else base.MoveHandle(id, p, constrain);
        }

        public override bool IsDegenerate => W < 10 || H < 10;
    }

    public class StepShape : Shape
    {
        public double X { get; set; }
        public double Y { get; set; }
        public double Radius { get; set; } = 18;

        public override Rect Bounds => new Rect(X - Radius, Y - Radius, Radius * 2, Radius * 2);
        public override void Move(double dx, double dy) { X += dx; Y += dy; }
        public override bool HitTest(Point p, double tol) => Dist(p, new Point(X, Y)) <= Radius + tol;
        public override bool IsDegenerate => false;
    }

    /// <summary>Color emoji sticker, like ShareX's sticker tool.</summary>
    public class StickerShape : BoxShape
    {
        public string Emoji { get; set; } = "😀";
        public override bool IsDegenerate => W < 8 || H < 8;
    }
}
