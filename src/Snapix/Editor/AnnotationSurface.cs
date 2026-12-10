using System;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Snapix.Editor
{
    public enum Tool { Select, Rect, Ellipse, Line, Arrow, Freehand, Highlight, Text, Bubble, Step, Blur, Pixelate, Crop, Picker, Sticker, Ocr }

    /// <summary>
    /// The drawing surface. Its coordinate space is the image pixel space; the parent applies the zoom.
    /// </summary>
    public class AnnotationSurface : FrameworkElement
    {
        private enum DragMode { None, Create, Move, Resize, Crop, Ocr }

        private EditorDocument _doc;
        private Shape _selected;
        private DragMode _mode = DragMode.None;
        private Point _start, _last;
        private int _handle = -1;
        private Shape _creating;
        private Rect _cropRect = Rect.Empty;
        private Rect _ocrFlash = Rect.Empty;
        private System.Windows.Threading.DispatcherTimer _flashTimer;
        private bool _moved;

        public static readonly Color DefaultHighlight = Color.FromRgb(0xFF, 0xEB, 0x3B);

        // Current style
        public Color CurrentColor { get; set; } = Color.FromRgb(0xE5, 0x39, 0x35);
        public double CurrentThickness { get; set; } = 4;
        public double CurrentFontSize { get; set; } = 24;
        public TextStyleKind CurrentTextStyle { get; set; } = TextStyleKind.Outline;
        public bool CurrentFilled { get; set; }
        public string CurrentEmoji { get; set; } = "😀";
        /// <summary>Side of a sticker placed with a simple click (image pixels); 0 = automatic.</summary>
        public double CurrentStickerSize { get; set; }

        /// <summary>DIPs per image pixel on screen (used to keep handles a constant size).</summary>
        public double ViewScale { get; set; } = 1;

        private Tool _tool = Tool.Rect;
        public Tool Tool
        {
            get => _tool;
            set
            {
                _tool = value;
                Cursor = value == Tool.Select ? Cursors.Arrow : Cursors.Cross;
                InvalidateVisual();
            }
        }

        public event Action SelectionChanged;
        public event Action DocumentChanged;
        public event Action<Shape, bool> TextEditRequested;
        public event Action<Color> ColorPicked;
        /// <summary>OCR requested on a region of the image (image pixels), or on the whole image when null.</summary>
        public event Action<Int32Rect?> OcrRequested;
        /// <summary>Raised when the user draws or resizes a sticker, with its new side, so the next one gets the same size.</summary>
        public event Action<double> StickerSized;

        public AnnotationSurface()
        {
            Focusable = true;
            ClipToBounds = false;
            Cursor = Cursors.Cross;
            SnapsToDevicePixels = true;
        }

        public EditorDocument Document
        {
            get => _doc;
            set
            {
                _doc = value;
                _selected = null;
                _mode = DragMode.None;
                InvalidateMeasure();
                InvalidateVisual();
                SelectionChanged?.Invoke();
            }
        }

        public Shape Selected
        {
            get => _selected;
            set
            {
                if (ReferenceEquals(_selected, value)) return;
                _selected = value;
                InvalidateVisual();
                SelectionChanged?.Invoke();
            }
        }

        public bool IsBusy => _mode != DragMode.None;

        public void Refresh()
        {
            if (_selected != null && _doc != null && !_doc.Shapes.Contains(_selected)) _selected = null;
            InvalidateMeasure();
            InvalidateVisual();
        }

        protected override Size MeasureOverride(Size availableSize)
            => _doc == null ? new Size(0, 0) : new Size(_doc.PixelWidth, _doc.PixelHeight);

        protected override Size ArrangeOverride(Size finalSize)
            => _doc == null ? new Size(0, 0) : new Size(_doc.PixelWidth, _doc.PixelHeight);

        private double Tol => 4 / Math.Max(0.05, ViewScale);
        private double HandleSize => 9 / Math.Max(0.05, ViewScale);

        // ---------------- Rendering ----------------
        protected override void OnRender(DrawingContext dc)
        {
            if (_doc == null) return;
            Renderer.Render(dc, _doc.Base, _doc.Shapes);

            if (_mode == DragMode.Crop && !_cropRect.IsEmpty)
            {
                var full = new Rect(0, 0, _doc.PixelWidth, _doc.PixelHeight);
                var outside = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(full), new RectangleGeometry(_cropRect));
                dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)), null, outside);
                var pen = new Pen(Brushes.White, 1.5 / ViewScale) { DashStyle = DashStyles.Dash };
                dc.DrawRectangle(null, pen, _cropRect);
                DrawSizeLabel(dc, _cropRect);
            }
            else if (_mode == DragMode.Ocr && !_cropRect.IsEmpty)
            {
                var accent = Color.FromRgb(0x3B, 0x82, 0xF6);
                dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(40, accent.R, accent.G, accent.B)),
                    new Pen(new SolidColorBrush(accent), 1.5 / ViewScale) { DashStyle = DashStyles.Dash }, _cropRect);
            }
            if (!_ocrFlash.IsEmpty)
            {
                var ok = Color.FromRgb(0x22, 0xC5, 0x5E);
                dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(50, ok.R, ok.G, ok.B)), new Pen(new SolidColorBrush(ok), 2 / ViewScale), _ocrFlash);
            }

            if (_selected != null && _doc.Shapes.Contains(_selected) && !_selected.IsEditing)
                DrawSelection(dc, _selected);
        }

        private void DrawSizeLabel(DrawingContext dc, Rect r)
        {
            var ft = Renderer.MakeText($"{(int)r.Width} × {(int)r.Height}", 12 / ViewScale, Brushes.White);
            var pos = new Point(r.Left, Math.Max(0, r.Top - ft.Height - 6 / ViewScale));
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(200, 0, 0, 0)), null,
                new Rect(pos.X, pos.Y, ft.Width + 8 / ViewScale, ft.Height + 4 / ViewScale));
            dc.DrawText(ft, new Point(pos.X + 4 / ViewScale, pos.Y + 2 / ViewScale));
        }

        private void DrawSelection(DrawingContext dc, Shape s)
        {
            double t = 1 / ViewScale;
            var b = s.Bounds;
            b.Inflate(3 * t, 3 * t);
            var dash = new Pen(new SolidColorBrush(Color.FromRgb(0x1E, 0x88, 0xE5)), t) { DashStyle = new DashStyle(new double[] { 4, 3 }, 0) };
            if (!(s is LineShape)) dc.DrawRectangle(null, dash, b);

            double hs = HandleSize;
            var fill = Brushes.White;
            var stroke = new Pen(new SolidColorBrush(Color.FromRgb(0x1E, 0x88, 0xE5)), 1.5 * t);
            foreach (var (id, pos) in s.Handles())
            {
                var r = new Rect(pos.X - hs / 2, pos.Y - hs / 2, hs, hs);
                if (id == 100) dc.DrawEllipse(Brushes.Orange, stroke, pos, hs / 2, hs / 2);
                else dc.DrawRectangle(fill, stroke, r);
            }
        }

        // ---------------- Hit testing ----------------
        private Shape HitShape(Point p)
        {
            if (_doc == null) return null;
            for (int i = _doc.Shapes.Count - 1; i >= 0; i--)
                if (_doc.Shapes[i].HitTest(p, Tol)) return _doc.Shapes[i];
            return null;
        }

        private int HitHandle(Shape s, Point p)
        {
            if (s == null) return -1;
            double hs = HandleSize * 0.8;
            foreach (var (id, pos) in s.Handles())
                if (Math.Abs(p.X - pos.X) <= hs && Math.Abs(p.Y - pos.Y) <= hs) return id;
            return -1;
        }

        private static Cursor CursorForHandle(Shape s, int id)
        {
            if (s is LineShape || id == 100) return Cursors.SizeAll;
            return id switch
            {
                0 or 4 => Cursors.SizeNWSE,
                2 or 6 => Cursors.SizeNESW,
                1 or 5 => Cursors.SizeNS,
                _ => Cursors.SizeWE,
            };
        }

        private Point Clamp(Point p)
        {
            if (_doc == null) return p;
            return new Point(Math.Clamp(p.X, 0, _doc.PixelWidth), Math.Clamp(p.Y, 0, _doc.PixelHeight));
        }

        // ---------------- Mouse ----------------
        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            if (_doc == null) return;
            Focus();
            var p = e.GetPosition(this);
            _start = _last = p;
            _moved = false;
            bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);

            // Double-click on text/bubble = edit
            if (e.ClickCount == 2)
            {
                var hitText = HitShape(p);
                if (hitText is TextShape || hitText is BubbleShape)
                {
                    Selected = hitText;
                    TextEditRequested?.Invoke(hitText, false);
                    e.Handled = true;
                    return;
                }
            }

            // Handles of the selected shape
            int h = HitHandle(_selected, p);
            if (h >= 0)
            {
                _doc.PushUndo();
                _mode = DragMode.Resize;
                _handle = h;
                CaptureMouse();
                e.Handled = true;
                return;
            }

            if (_tool == Tool.Picker)
            {
                var c = Effects.PixelAt(_doc.Base, (int)p.X, (int)p.Y);
                if (c.A > 0) ColorPicked?.Invoke(c);
                e.Handled = true;
                return;
            }

            // Move: any shape with the select tool, or the selected shape with any tool
            var hit = HitShape(p);
            if (hit != null && (_tool == Tool.Select || ReferenceEquals(hit, _selected)))
            {
                Selected = hit;
                _doc.PushUndo();
                _mode = DragMode.Move;
                CaptureMouse();
                e.Handled = true;
                return;
            }

            if (_tool == Tool.Text && hit is TextShape existingText)
            {
                Selected = existingText;
                TextEditRequested?.Invoke(existingText, false);
                e.Handled = true;
                return;
            }

            switch (_tool)
            {
                case Tool.Select:
                    Selected = null;
                    return;
                case Tool.Ocr:
                    Selected = null;
                    _mode = DragMode.Ocr;
                    _cropRect = new Rect(Clamp(p), Clamp(p));
                    CaptureMouse();
                    e.Handled = true;
                    return;
                case Tool.Crop:
                    Selected = null;
                    _mode = DragMode.Crop;
                    _cropRect = new Rect(Clamp(p), Clamp(p));
                    CaptureMouse();
                    e.Handled = true;
                    return;
                case Tool.Text:
                {
                    _doc.PushUndo();
                    var t = new TextShape
                    {
                        X = p.X, Y = p.Y - CurrentFontSize * 0.7, FontSize = CurrentFontSize, Style = CurrentTextStyle,
                        Color = ColorToString(CurrentColor), Thickness = CurrentThickness
                    };
                    _doc.Shapes.Add(t);
                    Selected = t;
                    TextEditRequested?.Invoke(t, true);
                    e.Handled = true;
                    return;
                }
                case Tool.Step:
                {
                    _doc.PushUndo();
                    var st = new StepShape { X = p.X, Y = p.Y, Radius = Math.Max(10, CurrentFontSize * 0.7), Color = ColorToString(CurrentColor) };
                    _doc.Shapes.Add(st);
                    Selected = st;
                    _mode = DragMode.Move;
                    CaptureMouse();
                    Changed();
                    e.Handled = true;
                    return;
                }
            }

            // Start creating a new shape
            _doc.PushUndo();
            _creating = CreateShape(_tool, Clamp(p));
            if (_creating == null) { _doc.DropLastUndo(); return; }
            _doc.Shapes.Add(_creating);
            Selected = null;
            _mode = DragMode.Create;
            CaptureMouse();
            e.Handled = true;
        }

        private Shape CreateShape(Tool tool, Point p)
        {
            string color = ColorToString(CurrentColor);
            Shape s = tool switch
            {
                Tool.Rect => new RectShape { X = p.X, Y = p.Y, Filled = CurrentFilled },
                Tool.Ellipse => new EllipseShape { X = p.X, Y = p.Y, Filled = CurrentFilled },
                Tool.Line => new LineShape { X1 = p.X, Y1 = p.Y, X2 = p.X, Y2 = p.Y },
                Tool.Arrow => new ArrowShape { X1 = p.X, Y1 = p.Y, X2 = p.X, Y2 = p.Y },
                Tool.Freehand => new FreehandShape(),
                Tool.Highlight => new HighlightShape { X = p.X, Y = p.Y },
                Tool.Blur => new BlurShape { X = p.X, Y = p.Y },
                Tool.Pixelate => new PixelateShape { X = p.X, Y = p.Y },
                Tool.Bubble => new BubbleShape { X = p.X, Y = p.Y, FontSize = CurrentFontSize },
                Tool.Sticker => new StickerShape { X = p.X, Y = p.Y, Emoji = CurrentEmoji },
                _ => null,
            };
            if (s == null) return null;
            s.Color = s is HighlightShape ? ColorToString(DefaultHighlight) : color;
            s.Thickness = CurrentThickness;
            if (s is FreehandShape f) f.Add(p);
            return s;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_doc == null) return;
            var p = e.GetPosition(this);
            bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);

            if (_mode == DragMode.None)
            {
                UpdateHoverCursor(p);
                return;
            }
            if ((p - _start).Length > 1) _moved = true;

            switch (_mode)
            {
                case DragMode.Create:
                {
                    var cp = Clamp(p);
                    switch (_creating)
                    {
                        case StickerShape sticker:
                            sticker.SetFromPoints(_start, cp, true);
                            break;
                        case BubbleShape bubble:
                            bubble.SetFromPoints(_start, cp, shift);
                            bubble.Tail = new Point(bubble.X + bubble.W * 0.25, bubble.Y + bubble.H + Math.Max(20, bubble.H * 0.5));
                            break;
                        case BoxShape box:
                            box.SetFromPoints(_start, cp, shift);
                            break;
                        case LineShape line:
                            line.P2 = shift ? LineShape.Snap45(line.P1, cp) : cp;
                            break;
                        case FreehandShape f:
                            if ((cp - _last).Length >= 1.0 / Math.Max(ViewScale, 0.1)) { f.Add(cp); _last = cp; }
                            break;
                    }
                    break;
                }
                case DragMode.Move:
                    if (_selected != null)
                    {
                        _selected.Move(p.X - _last.X, p.Y - _last.Y);
                        _last = p;
                    }
                    break;
                case DragMode.Resize:
                    _selected?.MoveHandle(_handle, p, shift);
                    break;
                case DragMode.Crop:
                case DragMode.Ocr:
                {
                    var cp = Clamp(p);
                    _cropRect = new Rect(_start, cp);
                    break;
                }
            }
            InvalidateVisual();
        }

        private void UpdateHoverCursor(Point p)
        {
            int h = HitHandle(_selected, p);
            if (h >= 0) { Cursor = CursorForHandle(_selected, h); return; }
            var hit = HitShape(p);
            if (hit != null && (_tool == Tool.Select || ReferenceEquals(hit, _selected)))
            {
                Cursor = Cursors.SizeAll;
                return;
            }
            if (_tool == Tool.Text && hit is TextShape) { Cursor = Cursors.IBeam; return; }
            Cursor = _tool switch
            {
                Tool.Select => Cursors.Arrow,
                Tool.Text => Cursors.IBeam,
                Tool.Picker => Cursors.Pen,
                _ => Cursors.Cross,
            };
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            if (_doc == null) return;
            var mode = _mode;
            _mode = DragMode.None;
            ReleaseMouseCapture();

            switch (mode)
            {
                case DragMode.Create:
                    var s = _creating;
                    _creating = null;
                    if (s == null) break;
                    if (s is FreehandShape fh && fh.Points.Count == 2) fh.Add(new Point(fh.Points[0] + 0.1, fh.Points[1]));
                    if (s.IsDegenerate)
                    {
                        _doc.Shapes.Remove(s);
                        _doc.DropLastUndo();
                        if (s is StickerShape && _tool == Tool.Sticker)
                        {
                            // Simple click with the sticker tool: place a sticker centered on the click.
                            _doc.PushUndo();
                            double side = CurrentStickerSize >= 8 ? CurrentStickerSize : Math.Max(32, CurrentFontSize * 3);
                            var st = new StickerShape { X = _start.X - side / 2, Y = _start.Y - side / 2, W = side, H = side, Emoji = CurrentEmoji };
                            _doc.Shapes.Add(st);
                            Selected = st;
                        }
                        else if (s is BubbleShape && _tool == Tool.Bubble)
                        {
                            // Simple click with the bubble tool: create a default-sized bubble.
                            _doc.PushUndo();
                            var b = new BubbleShape
                            {
                                X = _start.X, Y = _start.Y, W = Math.Max(160, CurrentFontSize * 8), H = Math.Max(60, CurrentFontSize * 3),
                                FontSize = CurrentFontSize, Color = ColorToString(CurrentColor), Thickness = CurrentThickness
                            };
                            b.Tail = new Point(b.X + b.W * 0.25, b.Y + b.H + 30);
                            _doc.Shapes.Add(b);
                            Selected = b;
                            TextEditRequested?.Invoke(b, true);
                        }
                    }
                    else
                    {
                        Selected = s;
                        if (s is BubbleShape) TextEditRequested?.Invoke(s, true);
                        if (s is StickerShape drawn) StickerSized?.Invoke(drawn.W);
                    }
                    Changed();
                    break;
                case DragMode.Move:
                case DragMode.Resize:
                    if (!_moved && mode == DragMode.Move) _doc.DropLastUndo();
                    else
                    {
                        if (mode == DragMode.Resize && Selected is StickerShape resized) StickerSized?.Invoke(resized.W);
                        Changed();
                    }
                    break;
                case DragMode.Ocr:
                {
                    var r = _cropRect;
                    _cropRect = Rect.Empty;
                    var ir = new Int32Rect((int)Math.Round(r.X), (int)Math.Round(r.Y), (int)Math.Round(r.Width), (int)Math.Round(r.Height));
                    if (ir.Width >= 6 && ir.Height >= 6) { FlashOcr(r); OcrRequested?.Invoke(ir); }
                    else if (!_moved) { FlashOcr(new Rect(0, 0, _doc.PixelWidth, _doc.PixelHeight)); OcrRequested?.Invoke(null); }
                    break;
                }
                case DragMode.Crop:
                {
                    var r = _cropRect;
                    _cropRect = Rect.Empty;
                    var ir = new Int32Rect((int)Math.Round(r.X), (int)Math.Round(r.Y), (int)Math.Round(r.Width), (int)Math.Round(r.Height));
                    if (ir.Width >= 4 && ir.Height >= 4)
                    {
                        _doc.Crop(ir);
                        Selected = null;
                        InvalidateMeasure();
                        Changed();
                    }
                    break;
                }
            }
            InvalidateVisual();
        }

        private void FlashOcr(Rect r)
        {
            _ocrFlash = r;
            _flashTimer ??= new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
            _flashTimer.Tick -= FlashTick;
            _flashTimer.Tick += FlashTick;
            _flashTimer.Stop();
            _flashTimer.Start();
            InvalidateVisual();
        }

        private void FlashTick(object sender, EventArgs e)
        {
            _flashTimer.Stop();
            _ocrFlash = Rect.Empty;
            InvalidateVisual();
        }

        protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseRightButtonDown(e);
            CancelCurrent();
            Selected = null;
            e.Handled = true;
        }

        /// <summary>Cancels an in-progress drag. Returns true if something was cancelled.</summary>
        public bool CancelCurrent()
        {
            if (_mode == DragMode.None) return false;
            if (_mode == DragMode.Create && _creating != null)
            {
                _doc.Shapes.Remove(_creating);
                _doc.DropLastUndo();
                _creating = null;
            }
            else if (_mode == DragMode.Move || _mode == DragMode.Resize)
            {
                _doc.Undo();
                _selected = null;
            }
            _cropRect = Rect.Empty;
            _mode = DragMode.None;
            ReleaseMouseCapture();
            InvalidateVisual();
            Changed();
            return true;
        }

        public void DeleteSelected()
        {
            if (_selected == null || _doc == null) return;
            _doc.PushUndo();
            _doc.Shapes.Remove(_selected);
            Selected = null;
            Changed();
        }

        public void Changed()
        {
            InvalidateVisual();
            DocumentChanged?.Invoke();
        }

        public static string ColorToString(Color c) => $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";
    }
}
