using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Drawing = System.Drawing;
using DrawingImaging = System.Drawing.Imaging;

namespace Snapix.Core
{
    public static class ImageUtil
    {
        /// <summary>Converts a GDI+ bitmap to a frozen WPF BitmapSource (96 DPI so 1 unit = 1 pixel).</summary>
        public static BitmapSource ToBitmapSource(Drawing.Bitmap bmp)
        {
            var rect = new Drawing.Rectangle(0, 0, bmp.Width, bmp.Height);
            var data = bmp.LockBits(rect, DrawingImaging.ImageLockMode.ReadOnly, DrawingImaging.PixelFormat.Format32bppArgb);
            try
            {
                int size = data.Stride * data.Height;
                var buffer = new byte[size];
                Marshal.Copy(data.Scan0, buffer, 0, size);
                // Screen captures have no meaningful alpha: force opaque.
                for (int i = 3; i < buffer.Length; i += 4) buffer[i] = 255;
                var src = BitmapSource.Create(bmp.Width, bmp.Height, 96, 96, PixelFormats.Bgra32, null, buffer, data.Stride);
                src.Freeze();
                return src;
            }
            finally
            {
                bmp.UnlockBits(data);
            }
        }

        public static BitmapSource Crop(BitmapSource src, Int32Rect r)
        {
            var cropped = new CroppedBitmap(src, r);
            var stride = r.Width * 4;
            var buf = new byte[stride * r.Height];
            var conv = new FormatConvertedBitmap(cropped, PixelFormats.Bgra32, null, 0);
            conv.CopyPixels(buf, stride, 0);
            var result = BitmapSource.Create(r.Width, r.Height, 96, 96, PixelFormats.Bgra32, null, buf, stride);
            result.Freeze();
            return result;
        }

        public static BitmapSource LoadPng(string path)
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var decoder = BitmapDecoder.Create(fs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            BitmapSource frame = decoder.Frames[0];
            if (Math.Abs(frame.DpiX - 96) > 0.01 || Math.Abs(frame.DpiY - 96) > 0.01 || frame.Format != PixelFormats.Bgra32)
            {
                var conv = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
                int stride = conv.PixelWidth * 4;
                var buf = new byte[stride * conv.PixelHeight];
                conv.CopyPixels(buf, stride, 0);
                frame = BitmapSource.Create(conv.PixelWidth, conv.PixelHeight, 96, 96, PixelFormats.Bgra32, null, buf, stride);
            }
            frame.Freeze();
            return frame;
        }

        public static BitmapImage LoadThumbnail(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                var bi = new BitmapImage();
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.StreamSource = fs;
                bi.EndInit();
                bi.Freeze();
                return bi;
            }
            catch { return null; }
        }

        public static void Save(BitmapSource bmp, string path)
        {
            BitmapEncoder encoder;
            switch (Path.GetExtension(path).ToLowerInvariant())
            {
                case ".jpg":
                case ".jpeg":
                    encoder = new JpegBitmapEncoder { QualityLevel = 92 };
                    break;
                case ".bmp":
                    encoder = new BmpBitmapEncoder();
                    break;
                default:
                    encoder = new PngBitmapEncoder();
                    break;
            }
            encoder.Frames.Add(BitmapFrame.Create(bmp));
            var tmp = path + ".tmp";
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write))
                encoder.Save(fs);
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
        }

        public static BitmapSource MakeThumbnail(BitmapSource src, int maxW, int maxH)
        {
            double scale = Math.Min(1.0, Math.Min((double)maxW / src.PixelWidth, (double)maxH / src.PixelHeight));
            int w = Math.Max(1, (int)Math.Round(src.PixelWidth * scale));
            int h = Math.Max(1, (int)Math.Round(src.PixelHeight * scale));
            var dv = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.HighQuality);
            using (var dc = dv.RenderOpen())
                dc.DrawImage(src, new Rect(0, 0, w, h));
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            return rtb;
        }

        /// <summary>Puts an image on the clipboard as both bitmap and PNG (best compatibility).</summary>
        public static bool CopyToClipboard(BitmapSource bmp)
        {
            var data = new DataObject();
            data.SetImage(bmp);
            var png = new MemoryStream();
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            enc.Save(png);
            png.Position = 0;
            data.SetData("PNG", png, false);

            for (int attempt = 0; attempt < 10; attempt++)
            {
                try
                {
                    Clipboard.SetDataObject(data, true);
                    return true;
                }
                catch (COMException)
                {
                    Thread.Sleep(60);
                }
                catch (ExternalException)
                {
                    Thread.Sleep(60);
                }
            }
            return false;
        }

        public static bool CopyTextToClipboard(string text)
        {
            for (int attempt = 0; attempt < 10; attempt++)
            {
                try
                {
                    Clipboard.SetDataObject(new DataObject(DataFormats.UnicodeText, text), true);
                    return true;
                }
                catch (COMException) { Thread.Sleep(60); }
                catch (ExternalException) { Thread.Sleep(60); }
            }
            return false;
        }
    }
}
