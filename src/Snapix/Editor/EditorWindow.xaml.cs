using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Snapix.Core;
using Snapix.Native;

namespace Snapix.Editor
{
    public partial class EditorWindow : Window
    {
        private EditorDocument _doc;
        private double _zoom = 1;          // physical pixels per image pixel
        private bool _syncing;             // true while updating controls from code
        private bool _historySelecting;
        private string _lastPropKey;
        private DateTime _lastPropTime;
        private readonly DispatcherTimer _statusTimer;

        // Inline text editing
        private TextBox _textBox;
        private Shape _editingShape;
        private bool _editingIsNew;

        private static readonly double[] ZoomSteps = { 0.1, 0.15, 0.2, 0.25, 0.33, 0.5, 0.67, 0.75, 1, 1.25, 1.5, 2, 3, 4, 6, 8 };

        public EditorDocument Document => _doc;

        public EditorWindow()
        {
            InitializeComponent();

            var s = AppSettings.Current;
            _syncing = true;
            SetCurrentColor(ParseColor(s.Color), applyToSelection: false);
            ThicknessSlider.Value = Math.Clamp(s.Thickness, 1, 20);
            FontSizeSlider.Value = Math.Clamp(s.FontSize, 10, 96);
            TextStyleCombo.SelectedIndex = Math.Clamp(s.TextStyle, 0, 2);
            FilledCheck.IsChecked = s.Filled;
            HistoryToggle.IsChecked = s.EditorShowHistory;
            HistoryPanel.Visibility = s.EditorShowHistory ? Visibility.Visible : Visibility.Collapsed;
            _syncing = false;

            Surface.CurrentThickness = ThicknessSlider.Value;
            Surface.CurrentFontSize = FontSizeSlider.Value;
            Surface.CurrentTextStyle = (TextStyleKind)TextStyleCombo.SelectedIndex;
            Surface.CurrentFilled = FilledCheck.IsChecked == true;

            Surface.CurrentEmoji = string.IsNullOrEmpty(s.Emoji) ? "😀" : s.Emoji;
            Surface.CurrentStickerSize = s.StickerSize;
            s.RecentEmojis ??= new System.Collections.Generic.List<string>();
            if (s.RecentEmojis.Count == 0 && !string.IsNullOrEmpty(s.Emoji)) s.RecentEmojis.Add(s.Emoji);
            // Reopen on the last tool used, with its last settings (restored above).
            SelectTool(Enum.TryParse<Tool>(s.LastTool, out var lastTool) && IsRememberedTool(lastTool) ? lastTool : Tool.Rect);
            StickerIcon.Source = EmojiRenderer.Get(Surface.CurrentEmoji);
            CopyButtonText.Text = s.CloseEditorAfterCopy ? "Copier et fermer (Entrée)" : "Copier (Entrée)";

            HistoryList.ItemsSource = HistoryStore.Instance.Items;

            Surface.SelectionChanged += OnSelectionChanged;
            Surface.DocumentChanged += UpdateUi;
            Surface.TextEditRequested += ShowTextEditor;
            Surface.OcrRequested += r => _ = RunOcrAsync(r);
            Surface.StickerSized += side =>
            {
                Surface.CurrentStickerSize = side;
                AppSettings.Current.StickerSize = Math.Round(side);
            };
            Surface.ColorPicked += c =>
            {
                SetCurrentColor(c, applyToSelection: true);
                ShowStatus($"Couleur #{c.R:X2}{c.G:X2}{c.B:X2} sélectionnée");
            };

            _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            _statusTimer.Tick += (_, _) => { StatusText.Text = ""; _statusTimer.Stop(); };

            PreviewKeyDown += OnPreviewKeyDown;
            Closing += OnClosing;
        }

        // =====================================================================
        // Document loading / placement
        // =====================================================================
        public void LoadDocument(EditorDocument doc)
        {
            CommitText();
            SaveToHistory();
            _doc = doc;
            Surface.Document = doc;
            Title = "Snapix — " + (doc.HistoryItem?.DateText ?? "Éditeur");

            _historySelecting = true;
            HistoryList.SelectedItem = doc.HistoryItem;
            if (doc.HistoryItem != null) HistoryList.ScrollIntoView(doc.HistoryItem);
            _historySelecting = false;

            UpdateUi();
            Dispatcher.BeginInvoke(new Action(FitOrActual), DispatcherPriority.Loaded);
        }

        /// <summary>Shows the window sized for the image on the monitor under the mouse, and brings it to the front.</summary>
        public void ShowAndActivate(bool reposition)
        {
            var helper = new WindowInteropHelper(this);
            helper.EnsureHandle();
            if (reposition && WindowState != WindowState.Maximized)
                PlaceOnCursorMonitor(helper.Handle);

            if (!IsVisible) Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            Topmost = true;
            Topmost = false;
            NativeMethods.ForceForeground(helper.Handle);
            Surface.Focus();
            Dispatcher.BeginInvoke(new Action(FitOrActual), DispatcherPriority.Loaded);
        }

        private void PlaceOnCursorMonitor(IntPtr hwnd)
        {
            if (_doc == null) return;
            NativeMethods.GetCursorPos(out var pt);
            var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(pt.X, pt.Y));
            var work = screen.WorkingArea; // physical pixels
            var monitor = NativeMethods.MonitorFromPoint(pt, NativeMethods.MONITOR_DEFAULTTONEAREST);
            double scale = 1;
            try
            {
                if (NativeMethods.GetDpiForMonitor(monitor, 0, out uint dpiX, out _) == 0) scale = dpiX / 96.0;
            }
            catch { }

            // First move onto the target monitor so that WPF adopts its DPI, then size precisely.
            NativeMethods.SetWindowPos(hwnd, IntPtr.Zero, work.Left + 20, work.Top + 20, 0, 0,
                NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);

            double chromeW = (HistoryPanel.Visibility == Visibility.Visible ? 212 : 0) + 80;
            double chromeH = 200;
            int minW = (int)(1000 * scale), minH = (int)(620 * scale);
            int w = (int)Math.Round(_doc.PixelWidth + chromeW * scale);
            int h = (int)Math.Round(_doc.PixelHeight + chromeH * scale);
            w = Math.Min(Math.Max(w, minW), (int)(work.Width * 0.94));
            h = Math.Min(Math.Max(h, minH), (int)(work.Height * 0.94));
            int x = work.Left + (work.Width - w) / 2;
            int y = work.Top + (work.Height - h) / 2;
            NativeMethods.SetWindowPos(hwnd, IntPtr.Zero, x, y, w, h, NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
        }

        // =====================================================================
        // Zoom
        // =====================================================================
        private double DpiScale => VisualTreeHelper.GetDpi(this).DpiScaleX;

        private void ApplyZoom()
        {
            double s = _zoom / DpiScale;
            StageScale.ScaleX = s;
            StageScale.ScaleY = s;
            Surface.ViewScale = s;
            RenderOptions.SetBitmapScalingMode(Surface, _zoom >= 1 ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
            ZoomText.Text = $"{Math.Round(_zoom * 100)} %";
            if (_textBox != null) PositionTextBox();
            Surface.InvalidateVisual();
        }

        private void FitOrActual()
        {
            if (_doc == null) return;
            double vw = Scroller.ActualWidth - 56, vh = Scroller.ActualHeight - 56;
            if (vw <= 0 || vh <= 0) { _zoom = 1; ApplyZoom(); return; }
            double dpi = DpiScale;
            double fit = Math.Min(vw * dpi / _doc.PixelWidth, vh * dpi / _doc.PixelHeight);
            _zoom = Math.Min(1, fit);
            ApplyZoom();
        }

        private void Fit()
        {
            if (_doc == null) return;
            double vw = Scroller.ActualWidth - 56, vh = Scroller.ActualHeight - 56;
            if (vw <= 0 || vh <= 0) return;
            double dpi = DpiScale;
            _zoom = Math.Clamp(Math.Min(vw * dpi / _doc.PixelWidth, vh * dpi / _doc.PixelHeight), 0.05, 8);
            ApplyZoom();
        }

        private void ZoomStep(int dir)
        {
            double next = dir > 0 ? ZoomSteps.FirstOrDefault(z => z > _zoom + 0.001) : ZoomSteps.LastOrDefault(z => z < _zoom - 0.001);
            if (next <= 0) return;
            _zoom = next;
            ApplyZoom();
        }

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            ApplyZoom();
        }

        private void Scroller_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            {
                ZoomStep(e.Delta > 0 ? 1 : -1);
                e.Handled = true;
            }
        }

        private void ZoomIn_Click(object sender, RoutedEventArgs e) => ZoomStep(1);
        private void ZoomOut_Click(object sender, RoutedEventArgs e) => ZoomStep(-1);
        private void Fit_Click(object sender, RoutedEventArgs e) => Fit();
        private void ActualSize_Click(object sender, RoutedEventArgs e) { _zoom = 1; ApplyZoom(); }

        // =====================================================================
        // Tools & properties
        // =====================================================================
        private void Tool_Checked(object sender, RoutedEventArgs e)
        {
            if (sender is RadioButton rb && Enum.TryParse<Tool>(rb.Tag as string, out var tool))
            {
                CommitText();
                Surface.Tool = tool;
                if (IsRememberedTool(tool)) AppSettings.Current.LastTool = tool.ToString();
                if (tool == Tool.Crop || tool == Tool.Ocr) Surface.Selected = null;
                if (tool == Tool.Ocr) ShowStatus("OCR : sélectionnez la zone de texte à copier");
            }
        }

        /// <summary>One-shot tools (crop, OCR, color picker) are not reopened by default: the previous drawing tool is kept.</summary>
        private static bool IsRememberedTool(Tool tool) => tool != Tool.Crop && tool != Tool.Ocr && tool != Tool.Picker;

        // ---------------- Stickers ----------------
        private const int MaxRecentEmojis = 10; // one row of the picker
        private System.Windows.Controls.Primitives.Popup _stickerPopup;
        private TextBlock _recentHeader;
        private WrapPanel _recentWrap;

        private Button MakeEmojiButton(string emoji)
        {
            var b = new Button
            {
                Width = 40, Height = 40, Margin = new Thickness(0), Style = (Style)FindResource("FlatButton"),
                Padding = new Thickness(4), ToolTip = emoji,
                Content = new Image { Source = EmojiRenderer.Get(emoji), Width = 30, Height = 30 },
            };
            b.Click += (_, _) => PickEmoji(emoji);
            return b;
        }

        private void RefreshRecentEmojis()
        {
            if (_recentWrap == null) return;
            var recents = AppSettings.Current.RecentEmojis;
            _recentWrap.Children.Clear();
            foreach (var e in recents.Take(MaxRecentEmojis)) _recentWrap.Children.Add(MakeEmojiButton(e));
            var vis = _recentWrap.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            _recentHeader.Visibility = vis;
            _recentWrap.Visibility = vis;
        }

        private void ToolSticker_Click(object sender, MouseButtonEventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(ShowStickerPicker), DispatcherPriority.Input);
        }

        private void ShowStickerPicker()
        {
            if (_stickerPopup == null)
            {
                var stack = new StackPanel { Margin = new Thickness(10) };
                TextBlock MakeHeader(string text)
                {
                    var header = new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, Margin = new Thickness(4, 6, 0, 4) };
                    header.SetResourceReference(TextBlock.ForegroundProperty, "Text.Secondary");
                    return header;
                }
                _recentHeader = MakeHeader("Les derniers utilisés");
                _recentWrap = new WrapPanel { Width = 400 };
                stack.Children.Add(_recentHeader);
                stack.Children.Add(_recentWrap);
                foreach (var (name, items) in EmojiRenderer.Groups)
                {
                    stack.Children.Add(MakeHeader(name));
                    var wrap = new WrapPanel { Width = 400 };
                    foreach (var emoji in items) wrap.Children.Add(MakeEmojiButton(emoji));
                    stack.Children.Add(wrap);
                }
                var hint = new TextBlock
                {
                    Text = "Clic sur l'image : place le smiley · Glisser : choisir sa taille",
                    FontSize = 11.5, Margin = new Thickness(4, 8, 0, 0),
                };
                hint.SetResourceReference(TextBlock.ForegroundProperty, "Text.Muted");
                stack.Children.Add(hint);
                var border = new Border
                {
                    CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1),
                    Child = new ScrollViewer { Content = stack, MaxHeight = 460, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
                };
                border.SetResourceReference(Border.BackgroundProperty, "Bg.Panel");
                border.SetResourceReference(Border.BorderBrushProperty, "Border.Strong");
                _stickerPopup = new System.Windows.Controls.Primitives.Popup
                {
                    Child = border, StaysOpen = false, AllowsTransparency = true,
                    PlacementTarget = ToolSticker, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
                    VerticalOffset = 4,
                };
            }
            RefreshRecentEmojis();
            _stickerPopup.IsOpen = true;
        }

        private void PickEmoji(string emoji)
        {
            _stickerPopup.IsOpen = false;
            Surface.CurrentEmoji = emoji;
            AppSettings.Current.Emoji = emoji;
            var recents = AppSettings.Current.RecentEmojis;
            recents.Remove(emoji);
            recents.Insert(0, emoji);
            if (recents.Count > MaxRecentEmojis) recents.RemoveRange(MaxRecentEmojis, recents.Count - MaxRecentEmojis);
            AppSettings.Save();
            StickerIcon.Source = EmojiRenderer.Get(emoji);
            ApplyToSelected("emoji", sh => sh is StickerShape, sh => ((StickerShape)sh).Emoji = emoji);
            ToolSticker.IsChecked = true;
        }

        private void SelectTool(Tool tool)
        {
            RadioButton rb = tool switch
            {
                Tool.Select => ToolSelect, Tool.Rect => ToolRect, Tool.Ellipse => ToolEllipse, Tool.Arrow => ToolArrow,
                Tool.Line => ToolLine, Tool.Freehand => ToolFreehand, Tool.Highlight => ToolHighlight, Tool.Text => ToolText,
                Tool.Bubble => ToolBubble, Tool.Step => ToolStep, Tool.Blur => ToolBlur, Tool.Pixelate => ToolPixelate,
                Tool.Crop => ToolCrop, Tool.Picker => ToolPicker, Tool.Sticker => ToolSticker, Tool.Ocr => ToolOcr, _ => ToolRect
            };
            rb.IsChecked = true;
        }

        private static Color ParseColor(string s)
        {
            try { return (Color)ColorConverter.ConvertFromString(s); }
            catch { return Color.FromRgb(0xE5, 0x39, 0x35); }
        }

        private void SetCurrentColor(Color c, bool applyToSelection)
        {
            Surface.CurrentColor = c;
            CurrentColorBorder.Background = new SolidColorBrush(c);
            AppSettings.Current.Color = AnnotationSurface.ColorToString(c);
            if (applyToSelection)
                ApplyToSelected("color", sh => !(sh is BlurShape || sh is PixelateShape), sh => sh.Color = AnnotationSurface.ColorToString(c));
        }

        private void Swatch_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button b && b.Tag is string tag) SetCurrentColor(ParseColor(tag), applyToSelection: true);
        }

        private void CustomColor_Click(object sender, RoutedEventArgs e)
        {
            var c = Surface.CurrentColor;
            using var dlg = new System.Windows.Forms.ColorDialog
            {
                FullOpen = true,
                AnyColor = true,
                Color = System.Drawing.Color.FromArgb(c.R, c.G, c.B)
            };
            var owner = new System.Windows.Forms.NativeWindow();
            owner.AssignHandle(new WindowInteropHelper(this).Handle);
            try
            {
                if (dlg.ShowDialog(owner) == System.Windows.Forms.DialogResult.OK)
                    SetCurrentColor(Color.FromRgb(dlg.Color.R, dlg.Color.G, dlg.Color.B), applyToSelection: true);
            }
            finally { owner.ReleaseHandle(); }
        }

        private void Thickness_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (ThicknessText == null) return;
            ThicknessText.Text = ((int)e.NewValue).ToString();
            Surface.CurrentThickness = e.NewValue;
            AppSettings.Current.Thickness = e.NewValue;
            if (!_syncing)
                ApplyToSelected("thickness", sh => !(sh is TextShape || sh is StepShape || sh is BubbleShape), sh => sh.Thickness = e.NewValue);
        }

        private void FontSize_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (FontSizeText == null) return;
            FontSizeText.Text = ((int)e.NewValue).ToString();
            Surface.CurrentFontSize = e.NewValue;
            AppSettings.Current.FontSize = e.NewValue;
            if (_textBox != null && _editingShape != null)
            {
                _textBox.FontSize = e.NewValue;
                if (_editingShape is TextShape t) t.FontSize = e.NewValue;
                if (_editingShape is BubbleShape bs) bs.FontSize = e.NewValue;
                PositionTextBox();
                return;
            }
            if (!_syncing)
                ApplyToSelected("font", sh => sh is TextShape || sh is BubbleShape || sh is StepShape, sh =>
                {
                    switch (sh)
                    {
                        case TextShape t: t.FontSize = e.NewValue; break;
                        case BubbleShape b: b.FontSize = e.NewValue; break;
                        case StepShape st: st.Radius = Math.Max(10, e.NewValue * 0.7); break;
                    }
                });
        }

        private void TextStyle_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (Surface == null || TextStyleCombo.SelectedIndex < 0) return;
            var style = (TextStyleKind)TextStyleCombo.SelectedIndex;
            Surface.CurrentTextStyle = style;
            AppSettings.Current.TextStyle = (int)style;
            if (!_syncing)
                ApplyToSelected("style", sh => sh is TextShape, sh => ((TextShape)sh).Style = style);
        }

        private void Filled_Changed(object sender, RoutedEventArgs e)
        {
            if (Surface == null) return;
            bool filled = FilledCheck.IsChecked == true;
            Surface.CurrentFilled = filled;
            AppSettings.Current.Filled = filled;
            if (!_syncing)
                ApplyToSelected("filled", sh => sh is RectShape || sh is EllipseShape, sh =>
                {
                    if (sh is RectShape r) r.Filled = filled;
                    if (sh is EllipseShape el) el.Filled = filled;
                });
        }

        /// <summary>Applies a property change to the selected shape, merging rapid changes into one undo step.</summary>
        private void ApplyToSelected(string prop, Func<Shape, bool> applies, Action<Shape> action)
        {
            var sel = Surface.Selected;
            if (sel == null || _doc == null || !applies(sel)) return;
            string key = prop + "|" + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(sel);
            if (key != _lastPropKey || (DateTime.Now - _lastPropTime).TotalSeconds > 1.5)
                _doc.PushUndo();
            // PushUndo clones shapes into the snapshot; the live shape stays the same object.
            _lastPropKey = key;
            _lastPropTime = DateTime.Now;
            action(sel);
            Surface.Changed();
        }

        private void OnSelectionChanged()
        {
            var sel = Surface.Selected;
            _lastPropKey = null;
            if (sel != null)
            {
                _syncing = true;
                if (!(sel is BlurShape || sel is PixelateShape))
                {
                    var c = sel.MediaColor;
                    Surface.CurrentColor = c;
                    CurrentColorBorder.Background = new SolidColorBrush(c);
                    AppSettings.Current.Color = AnnotationSurface.ColorToString(c);
                }
                if (!(sel is TextShape || sel is StepShape || sel is BubbleShape)) ThicknessSlider.Value = Math.Clamp(sel.Thickness, 1, 20);
                switch (sel)
                {
                    case TextShape t:
                        FontSizeSlider.Value = Math.Clamp(t.FontSize, 10, 96);
                        TextStyleCombo.SelectedIndex = (int)t.Style;
                        break;
                    case BubbleShape b:
                        FontSizeSlider.Value = Math.Clamp(b.FontSize, 10, 96);
                        break;
                    case RectShape r:
                        FilledCheck.IsChecked = r.Filled;
                        break;
                    case EllipseShape el:
                        FilledCheck.IsChecked = el.Filled;
                        break;
                }
                _syncing = false;
            }
            UpdateUi();
        }

        private void UpdateUi()
        {
            if (_doc == null) return;
            SizeText.Text = $"{_doc.PixelWidth} × {_doc.PixelHeight} px";
            UndoButton.IsEnabled = _doc.CanUndo;
            RedoButton.IsEnabled = _doc.CanRedo;
            DeleteButton.IsEnabled = Surface.Selected != null;
        }

        // =====================================================================
        // OCR
        // =====================================================================
        private bool _ocrBusy;

        private async System.Threading.Tasks.Task RunOcrAsync(Int32Rect? region)
        {
            if (_doc == null || _ocrBusy) return;
            _ocrBusy = true;
            try
            {
                // Recognize what the user sees (annotations included, e.g. text added on the image).
                BitmapSource img = _doc.RenderFinal();
                if (region is Int32Rect r)
                {
                    r.X = Math.Max(0, r.X); r.Y = Math.Max(0, r.Y);
                    r.Width = Math.Min(r.Width, img.PixelWidth - r.X); r.Height = Math.Min(r.Height, img.PixelHeight - r.Y);
                    if (r.Width < 2 || r.Height < 2) return;
                    img = new CroppedBitmap(img, r);
                }
                ShowStatus("Reconnaissance du texte…");
                string text;
                try { text = await OcrService.RecognizeAsync(img); }
                catch (Exception ex) { App.LogError(ex); text = null; }

                if (text == null)
                    ShowStatus("OCR indisponible sur ce poste (aucune langue de reconnaissance Windows installée)");
                else if (text.Length == 0)
                    ShowStatus("Aucun texte détecté dans la zone");
                else if (ImageUtil.CopyTextToClipboard(text))
                {
                    int lines = text.Split('\n').Length;
                    var preview = text.Replace("\r", "").Replace('\n', ' ');
                    if (preview.Length > 60) preview = preview.Substring(0, 57) + "…";
                    ShowStatus($"Texte copié ({lines} ligne{(lines > 1 ? "s" : "")}) : « {preview} »");
                }
                else
                    ShowStatus("Impossible d'accéder au presse-papier");
            }
            finally { _ocrBusy = false; }
        }

        private void ShowStatus(string text)
        {
            StatusText.Text = text;
            _statusTimer.Stop();
            _statusTimer.Start();
        }

        // =====================================================================
        // Inline text editing
        // =====================================================================
        private void ShowTextEditor(Shape shape, bool isNew)
        {
            CommitText();
            _editingShape = shape;
            _editingIsNew = isNew;
            shape.IsEditing = true;

            var color = shape.MediaColor;
            var tb = new TextBox
            {
                FontFamily = new FontFamily("Segoe UI"),
                FontWeight = FontWeights.SemiBold,
                AcceptsReturn = true,
                AcceptsTab = false,
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x1E, 0x88, 0xE5)),
                Padding = new Thickness(0),
                MinWidth = 40,
                VerticalContentAlignment = VerticalAlignment.Top,
            };
            switch (shape)
            {
                case TextShape t:
                    tb.Text = t.Text;
                    tb.FontSize = t.FontSize;
                    tb.Foreground = new SolidColorBrush(t.Style == TextStyleKind.Background ? Renderer.Contrast(color) : color);
                    tb.Background = t.Style == TextStyleKind.Background
                        ? new SolidColorBrush(color)
                        : new SolidColorBrush(Renderer.Contrast(color) == Colors.Black ? Color.FromArgb(150, 0, 0, 0) : Color.FromArgb(190, 255, 255, 255));
                    tb.TextWrapping = TextWrapping.NoWrap;
                    break;
                case BubbleShape b:
                    tb.Text = b.Text;
                    tb.FontSize = b.FontSize;
                    tb.Foreground = new SolidColorBrush(Renderer.Contrast(color));
                    tb.Background = new SolidColorBrush(color);
                    tb.TextWrapping = TextWrapping.Wrap;
                    tb.TextAlignment = TextAlignment.Center;
                    break;
            }
            tb.CaretBrush = tb.Foreground;
            tb.PreviewKeyDown += TextBox_PreviewKeyDown;
            tb.LostKeyboardFocus += (_, _) => CommitText();
            tb.TextChanged += (_, _) => PositionTextBox();
            _textBox = tb;
            Overlay.Children.Add(tb);
            PositionTextBox();
            Surface.InvalidateVisual();
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_textBox != tb) return;
                tb.Focus();
                Keyboard.Focus(tb);
                tb.CaretIndex = tb.Text.Length;
                if (!isNew) tb.SelectAll();
            }), DispatcherPriority.Input);
        }

        private void PositionTextBox()
        {
            if (_textBox == null || _editingShape == null) return;
            _textBox.BorderThickness = new Thickness(1.5 / Math.Max(0.05, Surface.ViewScale));
            switch (_editingShape)
            {
                case TextShape t:
                {
                    double pad = t.Style == TextStyleKind.Background ? Renderer.TextPadding(t.FontSize) : 0;
                    Canvas.SetLeft(_textBox, t.X + pad - 2);
                    Canvas.SetTop(_textBox, t.Y + pad - 2);
                    _textBox.Padding = new Thickness(pad > 0 ? 0 : 1);
                    break;
                }
                case BubbleShape b:
                {
                    double pad = Renderer.TextPadding(b.FontSize);
                    Canvas.SetLeft(_textBox, b.X + pad / 2);
                    Canvas.SetTop(_textBox, b.Y + pad / 2);
                    _textBox.Width = Math.Max(40, b.W - pad);
                    _textBox.MinHeight = Math.Max(20, b.H - pad);
                    break;
                }
            }
        }

        private void TextBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            {
                e.Handled = true;
                CommitText();
                Surface.Focus();
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                CancelText();
                Surface.Focus();
            }
        }

        private void CommitText()
        {
            var tb = _textBox;
            var shape = _editingShape;
            if (tb == null || shape == null) return;
            _textBox = null;
            _editingShape = null;
            Overlay.Children.Remove(tb);
            shape.IsEditing = false;

            string text = tb.Text.TrimEnd('\r', '\n');
            string original = shape is TextShape t0 ? t0.Text : (shape as BubbleShape)?.Text ?? "";

            if (string.IsNullOrWhiteSpace(text) && shape is TextShape)
            {
                if (_editingIsNew) { _doc.Shapes.Remove(shape); _doc.DropLastUndo(); }
                else { _doc.PushUndo(); _doc.Shapes.Remove(shape); }
                Surface.Selected = null;
            }
            else if (text != original)
            {
                if (!_editingIsNew) _doc.PushUndo();
                if (shape is TextShape t) t.Text = text;
                else if (shape is BubbleShape b) b.Text = text;
            }
            Surface.Refresh();
            Surface.Changed();
        }

        private void CancelText()
        {
            var tb = _textBox;
            var shape = _editingShape;
            if (tb == null || shape == null) return;
            _textBox = null;
            _editingShape = null;
            Overlay.Children.Remove(tb);
            shape.IsEditing = false;
            if (_editingIsNew && shape is TextShape)
            {
                _doc.Shapes.Remove(shape);
                _doc.DropLastUndo();
                Surface.Selected = null;
            }
            Surface.Refresh();
            Surface.Changed();
        }

        // =====================================================================
        // Keyboard
        // =====================================================================
        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (Keyboard.FocusedElement is TextBox) return;
            var mods = Keyboard.Modifiers;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;

            if (mods == ModifierKeys.Control)
            {
                switch (key)
                {
                    case Key.Z: Undo(); e.Handled = true; return;
                    case Key.Y: Redo(); e.Handled = true; return;
                    case Key.C: CopyToClipboard(close: false); e.Handled = true; return;
                    case Key.S: SaveAs(); e.Handled = true; return;
                    case Key.D0: case Key.NumPad0: Fit(); e.Handled = true; return;
                    case Key.D1: case Key.NumPad1: _zoom = 1; ApplyZoom(); e.Handled = true; return;
                    case Key.OemPlus: case Key.Add: ZoomStep(1); e.Handled = true; return;
                    case Key.OemMinus: case Key.Subtract: ZoomStep(-1); e.Handled = true; return;
                }
                return;
            }
            if (mods == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.Z) { Redo(); e.Handled = true; return; }
            if (mods != ModifierKeys.None && mods != ModifierKeys.Shift) return;

            switch (key)
            {
                case Key.Enter:
                    CopyToClipboard(close: AppSettings.Current.CloseEditorAfterCopy);
                    e.Handled = true;
                    return;
                case Key.Escape:
                    if (Surface.CancelCurrent()) { }
                    else if (Surface.Selected != null) Surface.Selected = null;
                    else Close();
                    e.Handled = true;
                    return;
                case Key.Delete:
                case Key.Back:
                    Surface.DeleteSelected();
                    e.Handled = true;
                    return;
                case Key.Left: NudgeSelected(-1, 0, mods); e.Handled = Surface.Selected != null; return;
                case Key.Right: NudgeSelected(1, 0, mods); e.Handled = Surface.Selected != null; return;
                case Key.Up: NudgeSelected(0, -1, mods); e.Handled = Surface.Selected != null; return;
                case Key.Down: NudgeSelected(0, 1, mods); e.Handled = Surface.Selected != null; return;
            }

            Tool? tool = key switch
            {
                Key.V or Key.S or Key.M => Tool.Select,
                Key.R => Tool.Rect,
                Key.E => Tool.Ellipse,
                Key.A => Tool.Arrow,
                Key.L => Tool.Line,
                Key.F or Key.D => Tool.Freehand,
                Key.H => Tool.Highlight,
                Key.T => Tool.Text,
                Key.B => Tool.Bubble,
                Key.N => Tool.Step,
                Key.U => Tool.Blur,
                Key.P => Tool.Pixelate,
                Key.C => Tool.Crop,
                Key.I => Tool.Picker,
                Key.K => Tool.Sticker,
                Key.O => Tool.Ocr,
                _ => null
            };
            if (tool.HasValue)
            {
                SelectTool(tool.Value);
                e.Handled = true;
            }
        }

        private void NudgeSelected(int dx, int dy, ModifierKeys mods)
        {
            var sel = Surface.Selected;
            if (sel == null || _doc == null) return;
            int step = mods.HasFlag(ModifierKeys.Shift) ? 10 : 1;
            string key = "nudge|" + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(sel);
            if (key != _lastPropKey || (DateTime.Now - _lastPropTime).TotalSeconds > 1.5) _doc.PushUndo();
            _lastPropKey = key;
            _lastPropTime = DateTime.Now;
            sel.Move(dx * step, dy * step);
            Surface.Changed();
        }

        // =====================================================================
        // Actions
        // =====================================================================
        private void Undo()
        {
            CommitText();
            if (Surface.IsBusy || _doc == null) return;
            if (_doc.Undo()) { Surface.Selected = null; Surface.Refresh(); UpdateUi(); }
        }

        private void Redo()
        {
            CommitText();
            if (Surface.IsBusy || _doc == null) return;
            if (_doc.Redo()) { Surface.Selected = null; Surface.Refresh(); UpdateUi(); }
        }

        private void Undo_Click(object sender, RoutedEventArgs e) => Undo();
        private void Redo_Click(object sender, RoutedEventArgs e) => Redo();
        private void Delete_Click(object sender, RoutedEventArgs e) => Surface.DeleteSelected();
        private void Copy_Click(object sender, RoutedEventArgs e) => CopyToClipboard(close: AppSettings.Current.CloseEditorAfterCopy);
        private void CopyOnly_Click(object sender, RoutedEventArgs e) => CopyToClipboard(close: false);
        private void Save_Click(object sender, RoutedEventArgs e) => SaveAs();

        private void CopyToClipboard(bool close)
        {
            CommitText();
            if (_doc == null) return;
            var final = _doc.RenderFinal();
            bool ok = ImageUtil.CopyToClipboard(final);
            HistoryStore.Instance.Save(_doc.HistoryItem, _doc, final);
            if (!ok)
            {
                MessageBox.Show(this, "Impossible d'accéder au presse-papier (il est peut-être utilisé par une autre application). Réessayez.", "Snapix", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (AppSettings.Current.ShowNotificationAfterCopy)
                (Application.Current as App)?.Notify("Image copiée dans le presse-papier", $"{final.PixelWidth} × {final.PixelHeight} px");
            if (close) Close();
            else ShowStatus("✓ Copié dans le presse-papier");
        }

        private void SaveAs()
        {
            CommitText();
            if (_doc == null) return;
            var folder = AppSettings.Current.EffectiveSaveFolder;
            try { Directory.CreateDirectory(folder); } catch { }
            var dlg = new SaveFileDialog
            {
                Title = "Enregistrer la capture",
                Filter = "Image PNG (*.png)|*.png|Image JPEG (*.jpg)|*.jpg|Image BMP (*.bmp)|*.bmp",
                FileName = "Capture_" + (_doc.HistoryItem?.CreatedAt ?? DateTime.Now).ToString("yyyy-MM-dd_HH-mm-ss") + ".png",
                InitialDirectory = folder,
                AddExtension = true,
            };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                var final = _doc.RenderFinal();
                ImageUtil.Save(final, dlg.FileName);
                HistoryStore.Instance.Save(_doc.HistoryItem, _doc, final);
                ShowStatus("✓ Enregistré : " + Path.GetFileName(dlg.FileName));
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Erreur lors de l'enregistrement :\n" + ex.Message, "Snapix", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void OpenFolder_Click(object sender, RoutedEventArgs e)
        {
            if (_doc?.HistoryItem == null) return;
            SaveToHistory();
            OpenInExplorer(_doc.HistoryItem.FinalPath);
        }

        public static void OpenInExplorer(string file)
        {
            try { Process.Start("explorer.exe", $"/select,\"{file}\""); } catch { }
        }

        public void SaveToHistory()
        {
            if (_doc?.HistoryItem != null && _doc.IsDirty)
                HistoryStore.Instance.Save(_doc.HistoryItem, _doc);
        }

        private void OnClosing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            CommitText();
            SaveToHistory();
            AppSettings.Save();
        }

        // =====================================================================
        // History panel
        // =====================================================================
        private void HistoryToggle_Changed(object sender, RoutedEventArgs e)
        {
            if (HistoryPanel == null || _syncing) return;
            bool show = HistoryToggle.IsChecked == true;
            HistoryPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            AppSettings.Current.EditorShowHistory = show;
        }

        private void HistoryList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_historySelecting) return;
            if (HistoryList.SelectedItem is HistoryItem item && !ReferenceEquals(item, _doc?.HistoryItem))
                OpenHistoryItem(item);
        }

        private void OpenHistoryItem(HistoryItem item)
        {
            try
            {
                CommitText();
                SaveToHistory();
                LoadDocument(HistoryStore.Instance.Open(item));
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Impossible d'ouvrir cette capture :\n" + ex.Message, "Snapix", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private static HistoryItem ItemFromMenu(object sender)
            => (sender as MenuItem)?.DataContext as HistoryItem;

        private void HistoryOpen_Click(object sender, RoutedEventArgs e)
        {
            var item = ItemFromMenu(sender);
            if (item != null && !ReferenceEquals(item, _doc?.HistoryItem)) OpenHistoryItem(item);
        }

        private void HistoryCopy_Click(object sender, RoutedEventArgs e)
        {
            var item = ItemFromMenu(sender);
            if (item == null) return;
            if (ReferenceEquals(item, _doc?.HistoryItem)) { CopyToClipboard(false); return; }
            if (ImageUtil.CopyToClipboard(HistoryStore.Instance.LoadFinal(item))) ShowStatus("✓ Copié dans le presse-papier");
        }

        private void HistoryFolder_Click(object sender, RoutedEventArgs e)
        {
            var item = ItemFromMenu(sender);
            if (item != null) OpenInExplorer(item.FinalPath);
        }

        private void HistoryDelete_Click(object sender, RoutedEventArgs e)
        {
            var item = ItemFromMenu(sender);
            if (item == null) return;
            if (ReferenceEquals(item, _doc?.HistoryItem))
            {
                MessageBox.Show(this, "Cette capture est ouverte dans l'éditeur. Ouvrez-en une autre avant de la supprimer.", "Snapix", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            HistoryStore.Instance.Delete(item);
        }

        private void OpenHistoryWindow_Click(object sender, RoutedEventArgs e)
            => (Application.Current as App)?.ShowHistoryWindow();
    }
}
