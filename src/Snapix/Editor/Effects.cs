using System;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Snapix.Editor
{
    /// <summary>Pixel effects computed from the base image (so the exported image matches the screen exactly).</summary>
    public static class Effects
    {
        private static WeakReference<BitmapSource> _lastSource;
        private static byte[] _lastPixels;
        private static int _lastStride;

        private static byte[] GetPixels(BitmapSource src, out int stride)
        {
            if (_lastSource != null && _lastSource.TryGetTarget(out var last) && ReferenceEquals(last, src) && _lastPixels != null)
            {
                stride = _lastStride;
                return _lastPixels;
            }
            BitmapSource conv = src.Format == PixelFormats.Bgra32 ? src : new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
            stride = src.PixelWidth * 4;
            var buf = new byte[stride * src.PixelHeight];
            conv.CopyPixels(buf, stride, 0);
            _lastSource = new WeakReference<BitmapSource>(src);
            _lastPixels = buf;
            _lastStride = stride;
            return buf;
        }

        private static byte[] Extract(BitmapSource src, Int32Rect r)
        {
            var all = GetPixels(src, out int stride);
            var region = new byte[r.Width * r.Height * 4];
            for (int y = 0; y < r.Height; y++)
                Buffer.BlockCopy(all, (r.Y + y) * stride + r.X * 4, region, y * r.Width * 4, r.Width * 4);
            return region;
        }

        private static BitmapSource Make(byte[] px, int w, int h)
        {
            var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, w * 4);
            bmp.Freeze();
            return bmp;
        }

        public static BitmapSource Pixelate(BitmapSource src, Int32Rect r, int block)
        {
            block = Math.Max(2, block);
            var px = Extract(src, r);
            int w = r.Width, h = r.Height;
            for (int by = 0; by < h; by += block)
            {
                for (int bx = 0; bx < w; bx += block)
                {
                    int bw = Math.Min(block, w - bx), bh = Math.Min(block, h - by);
                    long sb = 0, sg = 0, sr = 0; int n = bw * bh;
                    for (int y = by; y < by + bh; y++)
                    {
                        int i = (y * w + bx) * 4;
                        for (int x = 0; x < bw; x++, i += 4) { sb += px[i]; sg += px[i + 1]; sr += px[i + 2]; }
                    }
                    byte b = (byte)(sb / n), g = (byte)(sg / n), rr = (byte)(sr / n);
                    for (int y = by; y < by + bh; y++)
                    {
                        int i = (y * w + bx) * 4;
                        for (int x = 0; x < bw; x++, i += 4) { px[i] = b; px[i + 1] = g; px[i + 2] = rr; px[i + 3] = 255; }
                    }
                }
            }
            return Make(px, w, h);
        }

        public static BitmapSource Blur(BitmapSource src, Int32Rect r, int radius)
        {
            radius = Math.Max(1, radius);
            var px = Extract(src, r);
            int w = r.Width, h = r.Height;
            var tmp = new byte[px.Length];
            // Three box-blur passes approximate a gaussian blur.
            for (int pass = 0; pass < 3; pass++)
            {
                BoxH(px, tmp, w, h, radius);
                BoxV(tmp, px, w, h, radius);
            }
            for (int i = 3; i < px.Length; i += 4) px[i] = 255;
            return Make(px, w, h);
        }

        private static void BoxH(byte[] src, byte[] dst, int w, int h, int r)
        {
            for (int y = 0; y < h; y++)
            {
                int row = y * w * 4;
                for (int c = 0; c < 3; c++)
                {
                    int sum = 0;
                    for (int k = -r; k <= r; k++) sum += src[row + Math.Clamp(k, 0, w - 1) * 4 + c];
                    int div = r * 2 + 1;
                    for (int x = 0; x < w; x++)
                    {
                        dst[row + x * 4 + c] = (byte)(sum / div);
                        int add = Math.Min(w - 1, x + r + 1), rem = Math.Max(0, x - r);
                        sum += src[row + add * 4 + c] - src[row + rem * 4 + c];
                    }
                }
            }
        }

        private static void BoxV(byte[] src, byte[] dst, int w, int h, int r)
        {
            int stride = w * 4;
            for (int x = 0; x < w; x++)
            {
                for (int c = 0; c < 3; c++)
                {
                    int col = x * 4 + c;
                    int sum = 0;
                    for (int k = -r; k <= r; k++) sum += src[Math.Clamp(k, 0, h - 1) * stride + col];
                    int div = r * 2 + 1;
                    for (int y = 0; y < h; y++)
                    {
                        dst[y * stride + col] = (byte)(sum / div);
                        int add = Math.Min(h - 1, y + r + 1), rem = Math.Max(0, y - r);
                        sum += src[add * stride + col] - src[rem * stride + col];
                    }
                }
            }
        }

        /// <summary>Highlighter: multiplies the image by the color, like a real marker.</summary>
        public static BitmapSource Highlight(BitmapSource src, Int32Rect r, Color color)
        {
            var px = Extract(src, r);
            for (int i = 0; i < px.Length; i += 4)
            {
                px[i] = (byte)(px[i] * color.B / 255);
                px[i + 1] = (byte)(px[i + 1] * color.G / 255);
                px[i + 2] = (byte)(px[i + 2] * color.R / 255);
                px[i + 3] = 255;
            }
            return Make(px, r.Width, r.Height);
        }

        public static Color PixelAt(BitmapSource src, int x, int y)
        {
            if (x < 0 || y < 0 || x >= src.PixelWidth || y >= src.PixelHeight) return Colors.Transparent;
            var all = GetPixels(src, out int stride);
            int i = y * stride + x * 4;
            return Color.FromArgb(255, all[i + 2], all[i + 1], all[i]);
        }
    }
}
