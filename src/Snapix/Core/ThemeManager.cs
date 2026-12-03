using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace Snapix.Core
{
    /// <summary>
    /// Follows the Windows light/dark app theme (Settings &gt; Personalization &gt; Colors), live.
    /// Standard controls use WPF's Fluent theme; Snapix's own colors are brushes in the app resources.
    /// </summary>
    public static class ThemeManager
    {
        public static bool IsDark { get; private set; }

        public static event Action ThemeChanged;

        public static bool SystemUsesDarkTheme()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
            }
            catch { return false; }
        }

        public static void Initialize()
        {
#pragma warning disable WPF0001
            Application.Current.ThemeMode = ThemeMode.System;
#pragma warning restore WPF0001
            Apply(SystemUsesDarkTheme());
            SystemEvents.UserPreferenceChanged += (_, e) =>
            {
                if (e.Category != UserPreferenceCategory.General && e.Category != UserPreferenceCategory.Color) return;
                Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                {
                    bool dark = SystemUsesDarkTheme();
                    if (dark != IsDark) Apply(dark);
                }));
            };
            // Dark title bars for every window, now and later.
            EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((s, _) =>
            {
                if (s is Window w) SetDarkTitleBar(w, IsDark);
            }));
        }

        public static void Apply(bool dark)
        {
            IsDark = dark;
            var r = Application.Current.Resources;
            void Set(string key, string color) => r[key] = Frozen(color);

            if (dark)
            {
                Set("Bg.Window", "#202124");
                Set("Bg.Panel", "#2B2D31");
                Set("Bg.PanelAlt", "#26282C");
                Set("Bg.Hover", "#3A3D42");
                Set("Bg.Selected", "#1F3A5C");
                Set("Bg.Thumb", "#1B1C1F");
                Set("Bg.Canvas", "#141517");
                Set("Border.Light", "#3A3D42");
                Set("Border.Strong", "#4A4D53");
                Set("Border.Hover", "#4F6F99");
                Set("Border.Swatch", "#66FFFFFF");
                Set("Text.Primary", "#E8EAED");
                Set("Text.Secondary", "#BDC1C6");
                Set("Text.Muted", "#9AA0A6");
                Set("Text.Success", "#81C995");
                Set("AccentLight", "#1F3A5C");
            }
            else
            {
                Set("Bg.Window", "#F4F5F7");
                Set("Bg.Panel", "#FFFFFF");
                Set("Bg.PanelAlt", "#FAFBFC");
                Set("Bg.Hover", "#EAECEF");
                Set("Bg.Selected", "#EEF5FD");
                Set("Bg.Thumb", "#E8EAED");
                Set("Bg.Canvas", "#3A3D42");
                Set("Border.Light", "#E3E5E8");
                Set("Border.Strong", "#DADDE1");
                Set("Border.Hover", "#B0C7E8");
                Set("Border.Swatch", "#33000000");
                Set("Text.Primary", "#2B2F36");
                Set("Text.Secondary", "#5F6368");
                Set("Text.Muted", "#80868B");
                Set("Text.Success", "#2E7D32");
                Set("AccentLight", "#DCEBFB");
            }

            foreach (Window w in Application.Current.Windows) SetDarkTitleBar(w, dark);
            ThemeChanged?.Invoke();
        }

        private static SolidColorBrush Frozen(string color)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
            b.Freeze();
            return b;
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        public static void SetDarkTitleBar(Window w, bool dark)
        {
            try
            {
                var hwnd = new WindowInteropHelper(w).Handle;
                if (hwnd == IntPtr.Zero) return;
                int v = dark ? 1 : 0;
                DwmSetWindowAttribute(hwnd, 20, ref v, sizeof(int)); // DWMWA_USE_IMMERSIVE_DARK_MODE
            }
            catch { }
        }
    }
}
