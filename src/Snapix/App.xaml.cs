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
        private UpdateService _updates;

        public HotkeyManager Hotkeys => _hotkeys;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            System.Windows.Forms.Application.EnableVisualStyles();
            bool background = e.Args.Any(a => a.Equals("--background", StringComparison.OrdinalIgnoreCase));
#pragma warning disable WFO5001
            System.Windows.Forms.Application.SetColorMode(System.Windows.Forms.SystemColorMode.System);
#pragma warning restore WFO5001
            ThemeManager.Initialize();
            if (e.Args.Any(a => a.Equals("--selftest", StringComparison.OrdinalIgnoreCase)))
            {
                RunSelfTest();
                return;
            }

            _mutex = new Mutex(true, MutexName, out bool isFirst);
            if (!isFirst)
            {
                // Already running: ask the running instance to show itself.
                try { EventWaitHandle.OpenExisting(ShowEventName).Set(); } catch { }
                Shutdown();
                return;
            }

            DispatcherUnhandledException += OnUnhandledException;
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

            _updates = new UpdateService(this);
            _updates.Start();

            if (e.Args.Any(a => a.Equals("--updated", StringComparison.OrdinalIgnoreCase)))
            {
                _tray.ShowBalloon("Snapix a été mis à jour", $"Version {UpdateService.CurrentVersion} installée.");
            }
            else if (!s.FirstRunDone)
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

        public void CheckForUpdates() => _ = _updates?.CheckAsync(manual: true);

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

        // ================= Self test (run by CI) =================
        /// <summary>Builds every window and exercises the editor without user input. Exit code 0 = OK.</summary>
        private void RunSelfTest()
        {
            int code = 0;
            var log = new System.Text.StringBuilder();
            void Step(string name, Action a)
            {
                try { a(); log.AppendLine("OK   " + name); }
                catch (Exception ex) { code = 1; log.AppendLine("FAIL " + name + ": " + ex); }
            }
            try
            {
                System.Windows.Media.Imaging.BitmapSource img = null;
                Step("capture", () =>
                {
                    using var bmp = new System.Drawing.Bitmap(640, 360);
                    using (var g = System.Drawing.Graphics.FromImage(bmp)) g.Clear(System.Drawing.Color.SteelBlue);
                    img = ImageUtil.ToBitmapSource(bmp);
                });
                Step("region selector", () =>
                {
                    using var bmp = new System.Drawing.Bitmap(800, 600);
                    using var f = new RegionSelectorForm(bmp, new System.Drawing.Rectangle(0, 0, 800, 600), new List<System.Drawing.Rectangle> { new(10, 10, 100, 100) }, true);
                    f.CreateControl();
                });
                EditorDocument doc = null;
                Step("document + shapes", () =>
                {
                    doc = new EditorDocument(img, new List<Shape>
                    {
                        new RectShape { X = 10, Y = 10, W = 100, H = 50 },
                        new EllipseShape { X = 50, Y = 50, W = 80, H = 40, Filled = true },
                        new ArrowShape { X1 = 10, Y1 = 200, X2 = 200, Y2 = 100 },
                        new LineShape { X1 = 0, Y1 = 0, X2 = 50, Y2 = 50 },
                        new FreehandShape { Points = new List<double> { 1, 1, 20, 30, 40, 10 } },
                        new HighlightShape { X = 300, Y = 20, W = 100, H = 30 },
                        new BlurShape { X = 300, Y = 100, W = 100, H = 60 },
                        new PixelateShape { X = 420, Y = 100, W = 100, H = 60 },
                        new TextShape { X = 20, Y = 280, Text = "Bonjour", Style = TextStyleKind.Outline },
                        new TextShape { X = 220, Y = 280, Text = "Fond", Style = TextStyleKind.Background },
                        new BubbleShape { X = 400, Y = 200, W = 150, H = 60, Text = "Bulle", TailX = 380, TailY = 300 },
                        new StepShape { X = 600, Y = 30 },
                        new StickerShape { X = 540, Y = 260, W = 80, H = 80, Emoji = "😂" },
                        new StickerShape { X = 20, Y = 60, W = 60, H = 60, Emoji = "👍" },
                    }, null);
                    var json = Shape.Serialize(doc.Shapes);
                    if (Shape.Deserialize(json).Count != doc.Shapes.Count) throw new Exception("serialization");
                    doc.PushUndo();
                    doc.Crop(new Int32Rect(5, 5, 600, 340));
                    doc.Undo();
                    var final = doc.RenderFinal();
                    if (final.PixelWidth != 640) throw new Exception("render size");
                    if (EmojiRenderer.Get("😀") == null) throw new Exception("emoji rendering failed (see errors.log)");
                });
                // OCR: informational only (a CI server may have no recognition language installed).
                try
                {
                    var dv = new System.Windows.Media.DrawingVisual();
                    using (var dc = dv.RenderOpen())
                    {
                        dc.DrawRectangle(System.Windows.Media.Brushes.White, null, new Rect(0, 0, 700, 120));
                        var ft = new System.Windows.Media.FormattedText("Bonjour Snapix 2026", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                            new System.Windows.Media.Typeface("Segoe UI"), 48, System.Windows.Media.Brushes.Black, 1.0);
                        dc.DrawText(ft, new Point(20, 30));
                    }
                    var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(700, 120, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                    rtb.Render(dv);
                    var langs = string.Join(",", global::Windows.Media.Ocr.OcrEngine.AvailableRecognizerLanguages.Select(l => l.LanguageTag));
                    var task = OcrService.RecognizeAsync(rtb);
                    var frame = new DispatcherFrame();
                    task.ContinueWith(_ => frame.Continue = false, System.Threading.Tasks.TaskScheduler.Default);
                    Dispatcher.PushFrame(frame);
                    log.AppendLine($"INFO OCR (langues: {langs}) -> \"{task.Result}\"");
                }
                catch (Exception ex) { log.AppendLine("INFO OCR error: " + ex.Message); }
                Step("editor window", () =>
                {
                    HistoryStore.Instance.Items.Add(new HistoryItem { Id = "selftest", Folder = Path.GetTempPath(), CreatedAt = DateTime.Now, Width = 640, Height = 360 });
                    var w = new EditorWindow();
                    w.LoadDocument(doc);
                    w.Show();
                    w.UpdateLayout();
                    if (w.FindResource("HistoryItemMenu") is not System.Windows.Controls.ContextMenu) throw new Exception("menu");
                    w.Close();
                });
                Step("editor window (dark theme)", () =>
                {
                    ThemeManager.Apply(true);
                    var w = new EditorWindow { Width = 1200, Height = 760 };
                    w.LoadDocument(doc);
                    w.Show();
                    w.UpdateLayout();
                    w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                    if (w.Content is FrameworkElement root)
                    {
                        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                        rtb.Render(root);
                        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                        using var ms = new MemoryStream();
                        enc.Save(ms);
                        log.AppendLine("SCREENSHOT-BEGIN " + Convert.ToBase64String(ms.ToArray()) + " SCREENSHOT-END");
                    }
                    w.Close();
                    ThemeManager.Apply(false);
                });
                Step("history window", () =>
                {
                    var w = new HistoryWindow(); w.Show(); w.UpdateLayout();
                    if (w.FindResource("HistoryItemMenu") is not System.Windows.Controls.ContextMenu) throw new Exception("menu");
                    w.Close();
                });
                Step("settings window", () =>
                {
                    _hotkeys = new HotkeyManager(Dispatcher);
                    var w = new SettingsWindow(); w.Show(); w.UpdateLayout(); w.Close();
                });
            }
            catch (Exception ex) { code = 1; log.AppendLine("FAIL " + ex); }
            try { File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "selftest.log"), log.ToString()); } catch { }
            Console.WriteLine(log.ToString());
            Shutdown(code);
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
