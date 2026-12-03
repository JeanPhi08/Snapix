using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Input;
using System.Windows.Threading;
using Snapix.Native;

namespace Snapix.Core
{
    [Flags]
    public enum HotkeyModifiers { None = 0, Ctrl = 1, Shift = 2, Alt = 4, Win = 8 }

    public readonly struct Hotkey : IEquatable<Hotkey>
    {
        public int VirtualKey { get; }
        public HotkeyModifiers Modifiers { get; }

        public Hotkey(int vk, HotkeyModifiers mods) { VirtualKey = vk; Modifiers = mods; }

        public bool IsValid => VirtualKey != 0;

        public bool Equals(Hotkey other) => VirtualKey == other.VirtualKey && Modifiers == other.Modifiers;
        public override bool Equals(object obj) => obj is Hotkey h && Equals(h);
        public override int GetHashCode() => (VirtualKey << 4) ^ (int)Modifiers;

        /// <summary>Parses strings like "Ctrl+Shift+PrintScreen".</summary>
        public static Hotkey Parse(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return default;
            var mods = HotkeyModifiers.None;
            int vk = 0;
            foreach (var raw in text.Split('+'))
            {
                var part = raw.Trim();
                switch (part.ToLowerInvariant())
                {
                    case "ctrl": case "control": mods |= HotkeyModifiers.Ctrl; break;
                    case "shift": mods |= HotkeyModifiers.Shift; break;
                    case "alt": mods |= HotkeyModifiers.Alt; break;
                    case "win": mods |= HotkeyModifiers.Win; break;
                    case "printscreen": case "snapshot": case "prtsc": vk = NativeMethods.VK_SNAPSHOT; break;
                    default:
                        if (Enum.TryParse<Key>(part, true, out var key))
                            vk = KeyInterop.VirtualKeyFromKey(key);
                        break;
                }
            }
            return new Hotkey(vk, mods);
        }

        public override string ToString()
        {
            if (!IsValid) return "";
            var s = "";
            if (Modifiers.HasFlag(HotkeyModifiers.Ctrl)) s += "Ctrl+";
            if (Modifiers.HasFlag(HotkeyModifiers.Shift)) s += "Shift+";
            if (Modifiers.HasFlag(HotkeyModifiers.Alt)) s += "Alt+";
            if (Modifiers.HasFlag(HotkeyModifiers.Win)) s += "Win+";
            if (VirtualKey == NativeMethods.VK_SNAPSHOT) return s + "PrintScreen";
            return s + KeyInterop.KeyFromVirtualKey(VirtualKey);
        }

        /// <summary>Human readable (French) label.</summary>
        public string ToDisplayString()
        {
            if (!IsValid) return "(aucun)";
            return ToString().Replace("PrintScreen", "Impr. écran").Replace("Ctrl+", "Ctrl + ").Replace("Shift+", "Maj + ").Replace("Alt+", "Alt + ").Replace("Win+", "Win + ");
        }
    }

    /// <summary>
    /// Global hotkeys implemented with a low-level keyboard hook. Unlike RegisterHotKey this
    /// works even when Windows reserves the Print Screen key for the Snipping Tool, and lets us
    /// swallow the key so that Windows does not also react to it.
    /// </summary>
    public sealed class HotkeyManager : IDisposable
    {
        private readonly Dispatcher _dispatcher;
        private readonly NativeMethods.LowLevelKeyboardProc _proc;
        private IntPtr _hook = IntPtr.Zero;
        private Thread _thread;
        private uint _threadId;
        private volatile Dictionary<Hotkey, string> _map = new();
        private readonly HashSet<uint> _swallowedKeys = new();

        public event Action<string> HotkeyPressed;

        /// <summary>When set, the next key combination is reported here instead of triggering actions (used by the settings window).</summary>
        public Action<Hotkey> RecordCallback { get => _record; set => _record = value; }
        private volatile Action<Hotkey> _record;

        public HotkeyManager(Dispatcher dispatcher)
        {
            _dispatcher = dispatcher;
            _proc = HookCallback;
        }

        /// <summary>
        /// Installs the hook on a dedicated thread with its own message loop, so that keyboard
        /// input never waits for the UI thread (Windows drops slow hooks).
        /// </summary>
        public void Start()
        {
            if (_thread != null) return;
            var ready = new ManualResetEventSlim(false);
            _thread = new Thread(() =>
            {
                _threadId = NativeMethods.GetCurrentThreadId();
                using (var module = Process.GetCurrentProcess().MainModule)
                    _hook = NativeMethods.SetWindowsHookEx(NativeMethods.WH_KEYBOARD_LL, _proc, NativeMethods.GetModuleHandle(module?.ModuleName), 0);
                ready.Set();
                while (NativeMethods.GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
                {
                    NativeMethods.TranslateMessage(ref msg);
                    NativeMethods.DispatchMessage(ref msg);
                }
                if (_hook != IntPtr.Zero) NativeMethods.UnhookWindowsHookEx(_hook);
                _hook = IntPtr.Zero;
            })
            { IsBackground = true, Name = "Snapix keyboard hook" };
            _thread.Start();
            ready.Wait(2000);
        }

        public void SetHotkeys(IDictionary<string, Hotkey> hotkeys)
        {
            var map = new Dictionary<Hotkey, string>();
            foreach (var kv in hotkeys)
                if (kv.Value.IsValid && !map.ContainsKey(kv.Value))
                    map[kv.Value] = kv.Key;
            _map = map; // atomic swap, read by the hook thread
        }

        private static bool IsDown(int vk) => (NativeMethods.GetAsyncKeyState(vk) & 0x8000) != 0;

        private static bool IsModifierKey(uint vk) =>
            vk is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5;

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int msg = wParam.ToInt32();
                var data = Marshal.PtrToStructure<NativeMethods.KBDLLHOOKSTRUCT>(lParam);

                if (msg == NativeMethods.WM_KEYDOWN || msg == NativeMethods.WM_SYSKEYDOWN)
                {
                    if (!IsModifierKey(data.vkCode))
                    {
                        var mods = HotkeyModifiers.None;
                        if (IsDown(NativeMethods.VK_CONTROL)) mods |= HotkeyModifiers.Ctrl;
                        if (IsDown(NativeMethods.VK_SHIFT)) mods |= HotkeyModifiers.Shift;
                        if (IsDown(NativeMethods.VK_MENU)) mods |= HotkeyModifiers.Alt;
                        if (IsDown(NativeMethods.VK_LWIN) || IsDown(NativeMethods.VK_RWIN)) mods |= HotkeyModifiers.Win;
                        var hk = new Hotkey((int)data.vkCode, mods);

                        var recorder = _record;
                        if (recorder != null)
                        {
                            _swallowedKeys.Add(data.vkCode);
                            _dispatcher.BeginInvoke(new Action(() => recorder(hk)));
                            return (IntPtr)1;
                        }

                        if (_map.TryGetValue(hk, out var action))
                        {
                            bool repeat = _swallowedKeys.Contains(data.vkCode);
                            _swallowedKeys.Add(data.vkCode);
                            if (!repeat)
                                _dispatcher.BeginInvoke(new Action(() => HotkeyPressed?.Invoke(action)));
                            return (IntPtr)1;
                        }
                    }
                }
                else if (msg == NativeMethods.WM_KEYUP || msg == NativeMethods.WM_SYSKEYUP)
                {
                    if (_swallowedKeys.Remove(data.vkCode))
                        return (IntPtr)1;
                }
            }
            return NativeMethods.CallNextHookEx(_hook, nCode, wParam, lParam);
        }

        public void Dispose()
        {
            if (_thread != null && _threadId != 0)
                NativeMethods.PostThreadMessage(_threadId, NativeMethods.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            _thread = null;
        }
    }
}
