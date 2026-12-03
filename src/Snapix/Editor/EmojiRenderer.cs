using System;
using System.Collections.Generic;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Vortice.Direct2D1;
using Vortice.DirectWrite;
using Vortice.WIC;
using D2DPixelFormat = Vortice.DCommon.PixelFormat;

namespace Snapix.Editor
{
    /// <summary>
    /// Renders color emoji (Segoe UI Emoji) through Direct2D/DirectWrite, because WPF only draws
    /// emoji in black and white. Results are cached as frozen bitmaps.
    /// </summary>
    public static class EmojiRenderer
    {
        public const int Size = 256;

        private static readonly Dictionary<string, BitmapSource> Cache = new();
        private static ID2D1Factory _d2d;
        private static IDWriteFactory _dw;
        private static IWICImagingFactory _wic;

        public static BitmapSource Get(string emoji)
        {
            if (string.IsNullOrEmpty(emoji)) return null;
            if (Cache.TryGetValue(emoji, out var bmp)) return bmp;
            try { bmp = Render(emoji); }
            catch (Exception ex) { App.LogError(ex); bmp = null; }
            Cache[emoji] = bmp;
            return bmp;
        }

        private static unsafe BitmapSource Render(string emoji)
        {
            _d2d ??= D2D1.D2D1CreateFactory<ID2D1Factory>();
            _dw ??= DWrite.DWriteCreateFactory<IDWriteFactory>();
            _wic ??= new IWICImagingFactory();

            using var wicBitmap = _wic.CreateBitmap(Size, Size, Vortice.WIC.PixelFormat.Format32bppPBGRA, BitmapCreateCacheOption.CacheOnLoad);
            var props = new RenderTargetProperties(new D2DPixelFormat(Vortice.DXGI.Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied));
            using var rt = _d2d.CreateWicBitmapRenderTarget(wicBitmap, props);
            using var format = _dw.CreateTextFormat("Segoe UI Emoji", null, Vortice.DirectWrite.FontWeight.Normal,
                Vortice.DirectWrite.FontStyle.Normal, Vortice.DirectWrite.FontStretch.Normal, Size * 0.78f, "fr-fr");
            format.TextAlignment = Vortice.DirectWrite.TextAlignment.Center;
            format.ParagraphAlignment = ParagraphAlignment.Center;
            using var brush = rt.CreateSolidColorBrush(new Vortice.Mathematics.Color4(0f, 0f, 0f, 1f));

            rt.BeginDraw();
            rt.Clear(new Vortice.Mathematics.Color4(0f, 0f, 0f, 0f));
            rt.DrawText(emoji, format, new Vortice.Mathematics.Rect(0, 0, Size, Size), brush, DrawTextOptions.EnableColorFont);
            rt.EndDraw();

            int stride = Size * 4;
            var pixels = new byte[stride * Size];
            fixed (byte* p = pixels)
                wicBitmap.CopyPixels(new Vortice.Mathematics.RectI(0, 0, Size, Size), (uint)stride, (uint)pixels.Length, (nint)p);

            var result = BitmapSource.Create(Size, Size, 96, 96, PixelFormats.Pbgra32, null, pixels, stride);
            result.Freeze();
            return result;
        }

        /// <summary>Sticker palette, grouped like ShareX's sticker packs.</summary>
        public static readonly (string Name, string[] Items)[] Groups =
        {
            ("Visages", new[] { "😀", "😃", "😄", "😁", "😆", "😅", "🤣", "😂", "🙂", "😉", "😊", "😍", "🥰", "😘", "😎", "🤩", "🤔", "🤨", "😐", "🙄", "😏", "😬", "😮", "😲", "😳", "🥺", "😢", "😭", "😤", "😡", "🤯", "😱", "🤗", "🤫", "😴", "🤒", "🥳", "😇", "🤡", "💩" }),
            ("Gestes", new[] { "👍", "👎", "👌", "✌️", "🤞", "👏", "🙌", "🙏", "💪", "👉", "👈", "👆", "👇", "☝️", "✋", "🤚", "👋", "🤝", "✍️", "👀" }),
            ("Symboles", new[] { "✅", "❌", "⚠️", "❗", "❓", "⛔", "🚫", "⭐", "🌟", "❤️", "💔", "🔥", "💡", "📌", "📍", "🔒", "🔓", "🔍", "⏰", "🎯", "🏆", "🎉", "💯", "🆕", "🆗", "🔴", "🟠", "🟡", "🟢", "🔵" }),
            ("Objets", new[] { "💻", "🖥️", "⌨️", "🖱️", "📱", "📧", "📁", "📄", "📊", "📈", "📉", "🗓️", "📎", "✂️", "🔧", "⚙️", "🛠️", "🐛", "🚀", "☕" }),
        };
    }
}
