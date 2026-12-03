using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Snapix.Capture;
using Snapix.Core;
using Snapix.Editor;
using Snapix.UI;

namespace Snapix
{
    public partial class App : Application
    {
        private const string MutexName = "Local\\Snapix_SingleInstance_8C1F";
        private const string ShowEventName = "Local\\Snapix_Show_8C1F";

        private Mutex _mutex;
        private EventWaitHandle _showEvent;
        private HotkeyManager _hotkeys;
        private TrayIcon _tray;
        private EditorWindow _editor;
        private HistoryWindow _historyWindow;
        private SettingsWindow _settingsWindow;
        private bool _capturing;

        public HotkeyManager Hotkeys => _hotkeys;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            bool background = e.Args.Any(a => a.Equals("--background", StringComparison.OrdinalIgnoreCase));

            _mutex = new Mutex(true, MutexName, out bool isFirst);
            if (!isFirst)
            {
                // Already running: ask the running instance to show itself.
                try { EventWaitHandle.OpenExisting(ShowEventName).Set(); } catch { }
                Shutdown();
                return;
            }

            DispatcherUnhandledException += OnUnhandledException;
            System.Windows.Forms.Application.EnableVisualStyles();
            System.Windows.Forms.Application.SetUnhandledExceptionMode(System.Windows.Forms.UnhandledExceptionMode.CatchException);
            System.Windows.Forms.Application.ThreadException += (_, ex) => LogError(ex.Exception);

            AppSettings.Load();
            HistoryStore.Instance.Load();

            var s = AppSettings.Current;
            if (!s.FirstRunDone)
            {
                // The installer decided these options: adopt them.
                s.StartWithWindows = SystemIntegration.IsStartupEnabled();
                s.TakeOverPrintScreen = !SystemIntegration.IsWindowsPrintScreenSnippingEnabled();
            }
            else
            {
                s.StartWithWindows = SystemIntegration.IsStartupEnabled();
            }
            // Refresh the startup entry so it points at the current exe location.
            if (s.StartWithWindows) SystemIntegration.SetStartup(true);

            _hotkeys = new HotkeyManager(Dispatcher);
            _hotkeys.HotkeyPressed += OnHotkey;
            ApplyHotkeys();
            _hotkeys.Start();

            System.Drawing.Icon icon;
            var res = GetResourceStream(new Uri("pack://application:,,,/Assets/snapix.ico"));
            using (var stream = res.Stream) icon = new System.Drawing.Icon(stream);
            _tray = new TrayIcon(this, icon);

            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
            var t = new Thread(() =>
            {
                while (true)
                {
                    try { _showEvent.WaitOne(); } catch { return; }
                    Dispatcher.BeginInvoke(new Action(ShowHistoryWindow));
                }
            }) { IsBackground = true, Name = "Snapix show listener" };
            t.Start();

            if (!s.FirstRunDone)
            {
                s.FirstRunDone = true;
                AppSettings.Save();
                _tray.ShowBalloon("Snapix est prêt", "Appuyez sur Impr. écran pour capturer une zone. Clic droit sur cette icône pour l'historique.");
            }
            else if (!background)
            {
                _tray.ShowBalloon("Snapix est actif", "Appuyez sur Impr. écran pour capturer. L'icône Snapix est dans la zone de notification.");
            }
        }

        public void ApplyHotkeys()
        {
            var s = AppSettings.Current;
            _hotkeys.SetHotkeys(new Dictionary<string, Hotkey>
            {
                ["region"] = Hotkey.Parse(s.HotkeyRegion),
                ["fullscreen"] = Hotkey.Parse(s.HotkeyFullscreen),
                ["last"] = Hotkey.Parse(s.HotkeyLastRegion),
            });
        }

        private void OnHotkey(string action)
        {
            switch (action)
            {
                case "region": CaptureRegion(); break;
                case "fullscreen": CaptureFullscreen(); break;
                case "last": CaptureLastRegion(); break;
            }
        }

        // ================= Capture =================
        public void CaptureRegion()
        {
            if (_capturing) return;
            _capturing = true;
            try
            {
                var vs = ScreenCapture.VirtualScreen;
                using var bmp = ScreenCapture.CaptureVirtualScreen();
                var windows = ScreenCapture.GetWindowRectangles();
                Rectangle? result = null;
                using (var form = new RegionSelectorForm(bmp, vs, windows, AppSettings.Current.ShowMagnifier))
                {
                    if (form.ShowDialog() == System.Windows.Forms.DialogResult.OK && form.Result.Width > 0)
                        result = new Rectangle(form.Result.X, form.Result.Y, form.Result.Width, form.Result.Height);
                }
                if (result is Rectangle r)
                {
                    AppSettings.Current.LastRegion = new[] { r.X + vs.X, r.Y + vs.Y, r.W, r.H };
                    AppSettings.Save();
                    using var cropped = bmp.Clone(new System.Drawing.Rectangle(r.X, r.Y, r.W, r.H), System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                    NewCapture(ImageUtil.ToBitmapSource(cropped));
                }
            }
            catch (Exception ex)
            {
                LogError(ex);
            }
            finally
            {
                _capturing = false;
            }
        }

        private readonly record struct Rectangle(int X, int Y, int W, int H);

        public void CaptureFullscreen()
        {
            if (_capturing) return;
            _capturing = true;
            try
            {
                var bounds = ScreenCapture.CursorMonitorBounds();
                using var bmp = ScreenCapture.CaptureRectangle(bounds);
                NewCapture(ImageUtil.ToBitmapSource(bmp));
            }
            catch (Exception ex) { LogError(ex); }
            finally { _capturing = false; }
        }

        public void CaptureLastRegion()
        {
            var lr = AppSettings.Current.LastRegion;
            if (lr == null || lr.Length != 4 || lr[2] < 1 || lr[3] < 1) { CaptureRegion(); return; }
            if (_capturing) return;
            _capturing = true;
            try
            {
                var rect = new System.Drawing.Rectangle(lr[0], lr[1], lr[2], lr[3]);
                rect.Intersect(ScreenCapture.VirtualScreen);
                if (rect.Width < 1 || rect.Height < 1) { _capturing = false; CaptureRegion(); return; }
                using var bmp = ScreenCapture.CaptureRectangle(rect);
                NewCapture(ImageUtil.ToBitmapSource(bmp));
            }
            catch (Exception ex) { LogError(ex); }
            finally { _capturing = false; }
        }

        private void NewCapture(System.Windows.Media.Imaging.BitmapSource image)
        {
            var item = HistoryStore.Instance.Add(image);
            ShowEditor(new EditorDocument(image, new List<Shape>(), item), reposition: true);
        }

        // ================= Windows =================
        private void ShowEditor(EditorDocument doc, bool reposition)
        {
            bool isNew = _editor == null;
            if (isNew)
            {
                _editor = new EditorWindow();
                _editor.Closed += (_, _) => _editor = null;
            }
            _editor.LoadDocument(doc);
            _editor.ShowAndActivate(reposition || isNew);
        }

        public void OpenHistoryItem(HistoryItem item)
        {
            try
            {
                if (_editor != null && ReferenceEquals(_editor.Document?.HistoryItem, item))
                {
                    _editor.ShowAndActivate(false);
                    return;
                }
                _editor?.SaveToHistory();
                ShowEditor(HistoryStore.Instance.Open(item), reposition: _editor == null);
            }
            catch (Exception ex)
            {
                LogError(ex);
                MessageBox.Show("Impossible d'ouvrir cette capture.\n" + ex.Message, "Snapix", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        public void CopyHistoryItem(HistoryItem item)
        {
            try
            {
                if (_editor != null && ReferenceEquals(_editor.Document?.HistoryItem, item)) _editor.SaveToHistory();
                if (ImageUtil.CopyToClipboard(HistoryStore.Instance.LoadFinal(item)))
                    Notify("Image copiée", "La capture est dans le presse-papier.");
            }
            catch (Exception ex) { LogError(ex); }
        }

        public void ShowHistoryWindow()
        {
            if (_historyWindow == null)
            {
                _historyWindow = new HistoryWindow();
                _historyWindow.Closed += (_, _) => _historyWindow = null;
                _historyWindow.Show();
            }
            if (_historyWindow.WindowState == WindowState.Minimized) _historyWindow.WindowState = WindowState.Normal;
            _historyWindow.Activate();
            _historyWindow.Topmost = true;
            _historyWindow.Topmost = false;
        }

        public void ShowSettings()
        {
            if (_settingsWindow == null)
            {
                _settingsWindow = new SettingsWindow();
                _settingsWindow.Closed += (_, _) => _settingsWindow = null;
                _settingsWindow.Show();
            }
            _settingsWindow.Activate();
        }

        public void Notify(string title, string text) => _tray?.ShowBalloon(title, text);

        public void ExitApp()
        {
            _editor?.Close();
            _historyWindow?.Close();
            _settingsWindow?.Close();
            AppSettings.Save();
            Shutdown();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            HistoryStore.Instance.Flush();
            _hotkeys?.Dispose();
            _tray?.Dispose();
            try { _mutex?.ReleaseMutex(); } catch { }
            base.OnExit(e);
        }

        // ================= Errors =================
        private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            LogError(e.Exception);
            e.Handled = true;
            MessageBox.Show("Une erreur inattendue s'est produite :\n" + e.Exception.Message +
                            "\n\nLe détail a été enregistré dans :\n" + ErrorLogPath, "Snapix", MessageBoxButton.OK, MessageBoxImage.Error);
        }

        public static string ErrorLogPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Snapix", "errors.log");

        public static void LogError(Exception ex)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(ErrorLogPath));
                File.AppendAllText(ErrorLogPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\n\n");
            }
            catch { }
        }
    }
}
