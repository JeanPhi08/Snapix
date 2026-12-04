using System;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace Snapix.Core
{
    /// <summary>
    /// Text recognition with the OCR engine built into Windows (offline, no extra download).
    /// French first, then the languages of the user profile.
    /// </summary>
    public static class OcrService
    {
        private static OcrEngine _engine;

        private static OcrEngine Engine
        {
            get
            {
                if (_engine != null) return _engine;
                foreach (var tag in new[] { "fr-FR", "fr" })
                {
                    try
                    {
                        var lang = new Language(tag);
                        if (OcrEngine.IsLanguageSupported(lang)) { _engine = OcrEngine.TryCreateFromLanguage(lang); break; }
                    }
                    catch { }
                }
                _engine ??= OcrEngine.TryCreateFromUserProfileLanguages();
                if (_engine == null)
                {
                    var any = OcrEngine.AvailableRecognizerLanguages.FirstOrDefault();
                    if (any != null) _engine = OcrEngine.TryCreateFromLanguage(any);
                }
                return _engine;
            }
        }

        public static bool IsAvailable
        {
            get { try { return Engine != null; } catch { return false; } }
        }

        /// <summary>Recognizes the text in an image. Returns "" when nothing is found, null when OCR is unavailable.</summary>
        public static async Task<string> RecognizeAsync(BitmapSource image)
        {
            var engine = Engine;
            if (engine == null || image == null) return null;

            // Small text is recognized much better once enlarged (the engine likes ~20-40 px high glyphs).
            int maxDim = (int)OcrEngine.MaxImageDimension;
            double scale = 1;
            int longest = Math.Max(image.PixelWidth, image.PixelHeight);
            if (longest < 1500) scale = Math.Min(3, 1500.0 / longest);
            if (longest * scale > maxDim) scale = (double)maxDim / longest;

            BitmapSource src = image;
            if (Math.Abs(scale - 1) > 0.01)
            {
                var tb = new TransformedBitmap(image, new ScaleTransform(scale, scale));
                RenderOptions.SetBitmapScalingMode(tb, BitmapScalingMode.Fant);
                src = tb;
            }
            // Flatten on white so transparent areas don't become black text on black.
            var bgra = Flatten(src);
            int w = bgra.PixelWidth, h = bgra.PixelHeight, stride = w * 4;
            var pixels = new byte[stride * h];
            bgra.CopyPixels(pixels, stride, 0);

            using var sb = SoftwareBitmap.CreateCopyFromBuffer(pixels.AsBuffer(), BitmapPixelFormat.Bgra8, w, h, BitmapAlphaMode.Premultiplied);
            var result = await engine.RecognizeAsync(sb);
            return FormatLines(result);
        }

        private static BitmapSource Flatten(BitmapSource src)
        {
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                var r = new Rect(0, 0, src.PixelWidth, src.PixelHeight);
                dc.DrawRectangle(Brushes.White, null, r);
                dc.DrawImage(src, r);
            }
            var rtb = new RenderTargetBitmap(src.PixelWidth, src.PixelHeight, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            return rtb;
        }

        private static string FormatLines(OcrResult result)
        {
            if (result == null || result.Lines.Count == 0) return "";
            var sb = new StringBuilder();
            double prevBottom = double.NaN, prevHeight = 0;
            foreach (var line in result.Lines)
            {
                var words = line.Words;
                double top = words.Min(x => x.BoundingRect.Y);
                double bottom = words.Max(x => x.BoundingRect.Y + x.BoundingRect.Height);
                double height = bottom - top;
                if (sb.Length > 0)
                {
                    sb.Append("\r\n");
                    // Keep paragraph breaks: a gap larger than a line height = empty line.
                    if (!double.IsNaN(prevBottom) && top - prevBottom > Math.Max(height, prevHeight) * 0.9) sb.Append("\r\n");
                }
                sb.Append(line.Text);
                prevBottom = bottom; prevHeight = height;
            }
            return sb.ToString().Trim();
        }
    }
}
