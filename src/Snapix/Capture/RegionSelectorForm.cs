using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Windows.Forms;
using Snapix.Native;

namespace Snapix.Capture
{
    /// <summary>
    /// Full-screen overlay (spanning every monitor) showing a frozen screenshot where the user
    /// drags a rectangle or clicks a window. Works in physical pixels, independent of DPI scaling.
    /// </summary>
    public sealed class RegionSelectorForm : Form
    {
        private readonly Bitmap _screen;      // original screenshot (virtual screen)
        private readonly Bitmap _dimmed;      // darkened copy
        private readonly Rectangle _virtual;  // virtual screen bounds in screen coordinates
        private readonly List<Rectangle> _windows; // in client coordinates
        private readonly bool _magnifier;

        private bool _dragging;
        private Point _dragStart;
        private Point _mouse;
        private Rectangle _selection = Rectangle.Empty; // client coords
        private Rectangle _hover = Rectangle.Empty;
        private Rectangle _lastDynamic = Rectangle.Empty;

        private static readonly Color Accent = Color.FromArgb(255, 30, 136, 229);
        private readonly Font _labelFont = new Font("Segoe UI", 9f, FontStyle.Bold, GraphicsUnit.Point);
        private readonly Font _smallFont = new Font("Segoe UI", 8.5f, FontStyle.Regular, GraphicsUnit.Point);

        /// <summary>Selected area in client (= screenshot) coordinates.</summary>
        public Rectangle Result { get; private set; } = Rectangle.Empty;

        private const int MagZoom = 8;
        private const int MagPixels = 17; // odd number so there is a center pixel
        private const int MagSize = MagZoom * MagPixels;

        public RegionSelectorForm(Bitmap screen, Rectangle virtualScreen, List<Rectangle> windowsScreenCoords, bool magnifier)
        {
            _screen = screen;
            _virtual = virtualScreen;
            _magnifier = magnifier;
            _windows = new List<Rectangle>();
            foreach (var w in windowsScreenCoords)
            {
                var r = w;
                r.Offset(-virtualScreen.X, -virtualScreen.Y);
                r.Intersect(new Rectangle(0, 0, virtualScreen.Width, virtualScreen.Height));
                if (r.Width > 0 && r.Height > 0) _windows.Add(r);
            }

            _dimmed = new Bitmap(screen.Width, screen.Height, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(_dimmed))
            {
                g.DrawImageUnscaled(screen, 0, 0);
                using var b = new SolidBrush(Color.FromArgb(110, 0, 0, 0));
                g.FillRectangle(b, 0, 0, screen.Width, screen.Height);
            }

            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            ShowInTaskbar = false;
            TopMost = true;
            KeyPreview = true;
            Cursor = Cursors.Cross;
            Text = "Snapix - sélection";
            Bounds = virtualScreen;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque, true);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            // Force exact physical bounds (WinForms may otherwise adjust for DPI).
            NativeMethods.SetWindowPos(Handle, NativeMethods.HWND_TOPMOST, _virtual.X, _virtual.Y, _virtual.Width, _virtual.Height, 0);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            NativeMethods.SetWindowPos(Handle, NativeMethods.HWND_TOPMOST, _virtual.X, _virtual.Y, _virtual.Width, _virtual.Height, 0);
            NativeMethods.ForceForeground(Handle);
            Activate();
            Focus();
            NativeMethods.GetCursorPos(out var pt);
            _mouse = new Point(pt.X - _virtual.X, pt.Y - _virtual.Y);
            UpdateHover();
            Invalidate();
        }

        protected override void WndProc(ref Message m)
        {
            // Ignore DPI changes: we draw in raw pixels and must keep covering every monitor.
            if (m.Msg == NativeMethods.WM_DPICHANGED) { m.Result = IntPtr.Zero; return; }
            base.WndProc(ref m);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x00000080; // WS_EX_TOOLWINDOW: no alt-tab entry
                return cp;
            }
        }

        // ---------------- Input ----------------
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Right)
            {
                if (_dragging) { _dragging = false; _selection = Rectangle.Empty; Invalidate(); }
                else { DialogResult = DialogResult.Cancel; Close(); }
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            _dragging = true;
            _dragStart = e.Location;
            _selection = new Rectangle(e.Location, Size.Empty);
            Capture = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            _mouse = e.Location;
            if (_dragging)
            {
                _selection = Normalize(_dragStart, _mouse);
            }
            else
            {
                UpdateHover();
            }
            InvalidateDynamic();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left || !_dragging) return;
            _dragging = false;
            Capture = false;
            var sel = Normalize(_dragStart, e.Location);
            if (sel.Width < 4 || sel.Height < 4)
            {
                // Simple click: take the window (or screen) under the cursor.
                sel = _hover;
            }
            else
            {
                // Include the pixel under the cursor at the end of the drag.
                sel.Width += 1; sel.Height += 1;
                sel.Intersect(new Rectangle(0, 0, _screen.Width, _screen.Height));
            }
            if (sel.Width < 1 || sel.Height < 1) return;
            Result = sel;
            DialogResult = DialogResult.OK;
            Close();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            switch (e.KeyCode)
            {
                case Keys.Escape:
                    DialogResult = DialogResult.Cancel;
                    Close();
                    break;
                case Keys.Enter:
                case Keys.Space:
                    if (!_dragging && _hover.Width > 0)
                    {
                        Result = _hover;
                        DialogResult = DialogResult.OK;
                        Close();
                    }
                    break;
                case Keys.Left: NudgeCursor(-1, 0); break;
                case Keys.Right: NudgeCursor(1, 0); break;
                case Keys.Up: NudgeCursor(0, -1); break;
                case Keys.Down: NudgeCursor(0, 1); break;
            }
        }

        private void NudgeCursor(int dx, int dy)
        {
            var p = Cursor.Position;
            Cursor.Position = new Point(p.X + dx, p.Y + dy);
        }

        private static Rectangle Normalize(Point a, Point b)
            => Rectangle.FromLTRB(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));

        private void UpdateHover()
        {
            var old = _hover;
            _hover = Rectangle.Empty;
            foreach (var w in _windows)
            {
                if (w.Contains(_mouse)) { _hover = w; break; }
            }
            if (old != _hover)
            {
                InvalidateRect(old, 40);
                InvalidateRect(_hover, 40);
            }
        }

        // ---------------- Painting ----------------
        private Rectangle ActiveRect => _dragging ? _selection : _hover;

        private Rectangle MagnifierRect()
        {
            if (!_magnifier) return Rectangle.Empty;
            int w = MagSize + 2, h = MagSize + 2 + 40;
            int x = _mouse.X + 24, y = _mouse.Y + 24;
            var screen = Screen.FromPoint(new Point(_mouse.X + _virtual.X, _mouse.Y + _virtual.Y)).Bounds;
            screen.Offset(-_virtual.X, -_virtual.Y);
            if (x + w > screen.Right) x = _mouse.X - 24 - w;
            if (y + h > screen.Bottom) y = _mouse.Y - 24 - h;
            return new Rectangle(x, y, w, h);
        }

        private Rectangle LabelRect(Rectangle r)
        {
            if (r.Width <= 0) return Rectangle.Empty;
            int y = r.Top - 26;
            if (y < 0) y = r.Top + 4;
            return new Rectangle(r.Left, y, 160, 24);
        }

        private Rectangle ComputeDynamic()
        {
            var r = Rectangle.Empty;
            void U(Rectangle x) { if (x.Width > 0 && x.Height > 0) r = r.IsEmpty ? x : Rectangle.Union(r, x); }
            var a = ActiveRect;
            if (a.Width > 0) { var b = a; b.Inflate(4, 4); U(b); U(LabelRect(a)); }
            U(MagnifierRect());
            return r;
        }

        private void InvalidateDynamic()
        {
            var now = ComputeDynamic();
            if (!_lastDynamic.IsEmpty) InvalidateRect(_lastDynamic, 2);
            if (!now.IsEmpty) InvalidateRect(now, 2);
            _lastDynamic = now;
        }

        private void InvalidateRect(Rectangle r, int inflate)
        {
            if (r.Width <= 0 || r.Height <= 0) return;
            r.Inflate(inflate, inflate);
            Invalidate(r);
        }

        protected override void OnPaintBackground(PaintEventArgs e) { }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var clip = e.ClipRectangle;
            g.CompositingMode = CompositingMode.SourceCopy;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;

            g.DrawImage(_dimmed, clip, clip, GraphicsUnit.Pixel);

            var active = ActiveRect;
            if (active.Width > 0 && active.Height > 0)
            {
                var visible = Rectangle.Intersect(active, clip);
                if (visible.Width > 0 && visible.Height > 0)
                    g.DrawImage(_screen, visible, visible, GraphicsUnit.Pixel);
            }

            g.CompositingMode = CompositingMode.SourceOver;
            g.PixelOffsetMode = PixelOffsetMode.Default;

            if (active.Width > 0 && active.Height > 0)
            {
                using (var pen = new Pen(Accent, 2))
                    g.DrawRectangle(pen, active.X - 1, active.Y - 1, active.Width + 1, active.Height + 1);
                DrawLabel(g, active);
            }

            if (_magnifier) DrawMagnifier(g);
            _lastDynamic = ComputeDynamic();
        }

        private void DrawLabel(Graphics g, Rectangle r)
        {
            var lr = LabelRect(r);
            string text = $"{r.Width} × {r.Height}";
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            var size = g.MeasureString(text, _labelFont);
            var box = new Rectangle(lr.X, lr.Y, (int)size.Width + 12, 22);
            using (var b = new SolidBrush(Color.FromArgb(220, 20, 20, 20)))
                g.FillRectangle(b, box);
            g.DrawString(text, _labelFont, Brushes.White, box.X + 6, box.Y + 3);
        }

        private void DrawMagnifier(Graphics g)
        {
            var mr = MagnifierRect();
            if (mr.IsEmpty) return;
            int half = MagPixels / 2;
            var src = new Rectangle(_mouse.X - half, _mouse.Y - half, MagPixels, MagPixels);
            var dst = new Rectangle(mr.X + 1, mr.Y + 1, MagSize, MagSize);

            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.FillRectangle(Brushes.Black, dst);
            g.DrawImage(_screen, dst, src, GraphicsUnit.Pixel);
            g.PixelOffsetMode = PixelOffsetMode.Default;

            // grid
            using (var gridPen = new Pen(Color.FromArgb(40, 255, 255, 255)))
            {
                for (int i = 1; i < MagPixels; i++)
                {
                    g.DrawLine(gridPen, dst.X + i * MagZoom, dst.Y, dst.X + i * MagZoom, dst.Bottom);
                    g.DrawLine(gridPen, dst.X, dst.Y + i * MagZoom, dst.Right, dst.Y + i * MagZoom);
                }
            }
            // center pixel
            using (var cp = new Pen(Color.White, 1))
                g.DrawRectangle(cp, dst.X + half * MagZoom, dst.Y + half * MagZoom, MagZoom, MagZoom);
            using (var cp2 = new Pen(Color.Black, 1))
                g.DrawRectangle(cp2, dst.X + half * MagZoom - 1, dst.Y + half * MagZoom - 1, MagZoom + 2, MagZoom + 2);
            using (var border = new Pen(Accent, 2))
                g.DrawRectangle(border, mr.X, mr.Y, MagSize + 1, MagSize + 1);

            // info box
            var info = new Rectangle(mr.X, mr.Y + MagSize + 4, MagSize + 2, 36);
            using (var b = new SolidBrush(Color.FromArgb(225, 20, 20, 20)))
                g.FillRectangle(b, info);
            Color px = Color.Black;
            if (_mouse.X >= 0 && _mouse.Y >= 0 && _mouse.X < _screen.Width && _mouse.Y < _screen.Height)
                px = _screen.GetPixel(_mouse.X, _mouse.Y);
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.DrawString($"X {_mouse.X + _virtual.X}   Y {_mouse.Y + _virtual.Y}", _smallFont, Brushes.White, info.X + 5, info.Y + 2);
            using (var sw = new SolidBrush(px))
                g.FillRectangle(sw, info.X + 6, info.Y + 20, 12, 12);
            g.DrawString($"#{px.R:X2}{px.G:X2}{px.B:X2}", _smallFont, Brushes.White, info.X + 22, info.Y + 18);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _dimmed.Dispose();
                _labelFont.Dispose();
                _smallFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
