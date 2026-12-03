using System;
using Microsoft.Win32;

namespace Snapix.Core
{
    /// <summary>Start with Windows, and the Windows 11 "Print Screen opens Snipping Tool" setting.</summary>
    public static class SystemIntegration
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValue = "Snapix";

        public static string ExePath => Environment.ProcessPath ?? "";

        public static bool IsStartupEnabled()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey);
                return key?.GetValue(RunValue) is string s && s.Length > 0;
            }
            catch { return false; }
        }

        public static void SetStartup(bool enabled)
        {
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(RunKey);
                if (enabled)
                    key.SetValue(RunValue, $"\"{ExePath}\" --background");
                else if (key.GetValue(RunValue) != null)
                    key.DeleteValue(RunValue, false);
            }
            catch { }
        }

        /// <summary>
        /// On Windows 11, Print Screen opens the Snipping Tool by default
        /// (Settings &gt; Accessibility &gt; Keyboard). We turn it off so the key belongs to Snapix.
        /// </summary>
        public static bool IsWindowsPrintScreenSnippingEnabled()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Keyboard");
                return key?.GetValue("PrintScreenKeyForSnippingEnabled") is int v && v != 0;
            }
            catch { return false; }
        }

        public static void SetWindowsPrintScreenSnipping(bool enabled)
        {
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(@"Control Panel\Keyboard");
                key.SetValue("PrintScreenKeyForSnippingEnabled", enabled ? 1 : 0, RegistryValueKind.DWord);
            }
            catch { }
        }
    }
}
