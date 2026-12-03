using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Snapix.Core;

namespace Snapix.UI
{
    /// <summary>Notification-area icon with its right-click menu (including the recent captures).</summary>
    public sealed class TrayIcon : IDisposable
    {
        private readonly App _app;
        private readonly NotifyIcon _icon;
        private readonly ContextMenuStrip _menu;
        private readonly ToolStripMenuItem _recentMenu;
        private readonly ToolStripMenuItem _startupItem;
        private readonly ToolStripMenuItem _regionItem, _fullItem, _lastItem;
        private readonly List<Image> _thumbs = new();

        public TrayIcon(App app, Icon icon)
        {
            _app = app;
            _menu = new ContextMenuStrip
            {
                ShowImageMargin = true,
                ImageScalingSize = new Size(64, 40),
                Font = new Font("Segoe UI", 9.5f),
            };

            _regionItem = new ToolStripMenuItem("Capturer une zone", null, (_, _) => Later(_app.CaptureRegion)) { Font = new Font("Segoe UI", 9.5f, FontStyle.Bold) };
            _fullItem = new ToolStripMenuItem("Capturer l'écran actif", null, (_, _) => Later(_app.CaptureFullscreen));
            _lastItem = new ToolStripMenuItem("Capturer la dernière zone", null, (_, _) => Later(_app.CaptureLastRegion));
            _recentMenu = new ToolStripMenuItem("Captures récentes");
            _recentMenu.DropDown = new ToolStripDropDownMenu { ImageScalingSize = new Size(80, 50), ShowImageMargin = true };
            var historyItem = new ToolStripMenuItem("Historique complet…", null, (_, _) => _app.ShowHistoryWindow());
            var folderItem = new ToolStripMenuItem("Ouvrir le dossier des captures", null, (_, _) => OpenFolder());
            var settingsItem = new ToolStripMenuItem("Paramètres…", null, (_, _) => _app.ShowSettings());
            _startupItem = new ToolStripMenuItem("Lancer au démarrage de Windows", null, (_, _) => ToggleStartup()) { CheckOnClick = false };
            var updateItem = new ToolStripMenuItem("Rechercher des mises à jour", null, (_, _) => _app.CheckForUpdates());
            var exitItem = new ToolStripMenuItem("Quitter Snapix", null, (_, _) => _app.ExitApp());

            _menu.Items.AddRange(new ToolStripItem[]
            {
                _regionItem, _fullItem, _lastItem,
                new ToolStripSeparator(),
                _recentMenu, historyItem, folderItem,
                new ToolStripSeparator(),
                settingsItem, _startupItem, updateItem,
                new ToolStripSeparator(),
                exitItem
            });
            _menu.Opening += (_, _) => { RefreshMenu(); ApplyTheme(); };

            _icon = new NotifyIcon
            {
                Icon = icon,
                Text = "Snapix — Impr. écran pour capturer",
                ContextMenuStrip = _menu,
                Visible = true,
            };
            _icon.MouseClick += (_, e) =>
            {
                if (e.Button == MouseButtons.Left) _app.ShowHistoryWindow();
            };
        }

        /// <summary>Let the menu close before capturing, so it is not in the screenshot.</summary>
        private static void Later(Action a)
        {
            var t = new Timer { Interval = 250 };
            t.Tick += (_, _) => { t.Stop(); t.Dispose(); a(); };
            t.Start();
        }

        private void ApplyTheme()
        {
            bool dark = ThemeManager.IsDark;
            var renderer = dark ? new ToolStripProfessionalRenderer(new DarkColors()) : new ToolStripProfessionalRenderer();
            renderer.RoundedEdges = false;
            _menu.Renderer = renderer;
            _recentMenu.DropDown.Renderer = renderer;
            var fore = dark ? Color.FromArgb(232, 234, 237) : SystemColors.ControlText;
            void Paint(ToolStripItemCollection items)
            {
                foreach (ToolStripItem it in items)
                {
                    it.ForeColor = fore;
                    if (it is ToolStripMenuItem mi && mi.HasDropDownItems) { mi.DropDown.Renderer = renderer; Paint(mi.DropDownItems); }
                }
            }
            Paint(_menu.Items);
        }

        private sealed class DarkColors : ProfessionalColorTable
        {
            private static readonly Color Bg = Color.FromArgb(43, 45, 49);
            private static readonly Color Hover = Color.FromArgb(58, 61, 66);
            private static readonly Color Line = Color.FromArgb(74, 77, 83);
            public override Color ToolStripDropDownBackground => Bg;
            public override Color ImageMarginGradientBegin => Bg;
            public override Color ImageMarginGradientMiddle => Bg;
            public override Color ImageMarginGradientEnd => Bg;
            public override Color MenuBorder => Line;
            public override Color MenuItemBorder => Hover;
            public override Color MenuItemSelected => Hover;
            public override Color MenuItemSelectedGradientBegin => Hover;
            public override Color MenuItemSelectedGradientEnd => Hover;
            public override Color MenuItemPressedGradientBegin => Hover;
            public override Color MenuItemPressedGradientEnd => Hover;
            public override Color SeparatorDark => Line;
            public override Color SeparatorLight => Bg;
            public override Color CheckBackground => Hover;
            public override Color CheckSelectedBackground => Hover;
        }

        private void RefreshMenu()
        {
            var s = AppSettings.Current;
            _regionItem.ShortcutKeyDisplayString = Hotkey.Parse(s.HotkeyRegion).ToDisplayString();
            _fullItem.ShortcutKeyDisplayString = Hotkey.Parse(s.HotkeyFullscreen).ToDisplayString();
            _lastItem.ShortcutKeyDisplayString = Hotkey.Parse(s.HotkeyLastRegion).ToDisplayString();
            _startupItem.Checked = SystemIntegration.IsStartupEnabled();

            foreach (var img in _thumbs) img.Dispose();
            _thumbs.Clear();
            _recentMenu.DropDownItems.Clear();

            var items = HistoryStore.Instance.Items.Take(10).ToList();
            if (items.Count == 0)
            {
                _recentMenu.DropDownItems.Add(new ToolStripMenuItem("(aucune capture)") { Enabled = false });
                return;
            }
            foreach (var item in items)
            {
                var captured = item;
                var mi = new ToolStripMenuItem($"{item.DateText}   ({item.SizeText})")
                {
                    ToolTipText = "Cliquer pour ouvrir dans l'éditeur",
                };
                var thumb = LoadThumb(item.ThumbPath);
                if (thumb != null) { _thumbs.Add(thumb); mi.Image = thumb; mi.ImageScaling = ToolStripItemImageScaling.SizeToFit; }

                mi.DropDownItems.Add(new ToolStripMenuItem("Ouvrir dans l'éditeur", null, (_, _) => _app.OpenHistoryItem(captured)) { Font = new Font("Segoe UI", 9.5f, FontStyle.Bold) });
                mi.DropDownItems.Add(new ToolStripMenuItem("Copier l'image", null, (_, _) => _app.CopyHistoryItem(captured)));
                mi.DropDownItems.Add(new ToolStripMenuItem("Afficher dans l'explorateur", null, (_, _) => Editor.EditorWindow.OpenInExplorer(captured.FinalPath)));
                mi.Click += (_, _) => { _menu.Close(); _app.OpenHistoryItem(captured); };
                _recentMenu.DropDownItems.Add(mi);
            }
        }

        private static Image LoadThumb(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var img = Image.FromStream(fs);
                return new Bitmap(img);
            }
            catch { return null; }
        }

        private void ToggleStartup()
        {
            bool enable = !SystemIntegration.IsStartupEnabled();
            SystemIntegration.SetStartup(enable);
            AppSettings.Current.StartWithWindows = enable;
            AppSettings.Save();
        }

        private static void OpenFolder()
        {
            try
            {
                System.IO.Directory.CreateDirectory(HistoryStore.Root);
                System.Diagnostics.Process.Start("explorer.exe", $"\"{HistoryStore.Root}\"");
            }
            catch { }
        }

        public void ShowBalloon(string title, string text)
        {
            _icon.BalloonTipTitle = title;
            _icon.BalloonTipText = text;
            _icon.BalloonTipIcon = ToolTipIcon.Info;
            _icon.ShowBalloonTip(3000);
        }

        public void Dispose()
        {
            _icon.Visible = false;
            _icon.Dispose();
            _menu.Dispose();
            foreach (var img in _thumbs) img.Dispose();
        }
    }
}
