using System;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Snapix.Core;

namespace Snapix.UI
{
    public partial class SettingsWindow : Window
    {
        private Hotkey _region, _full, _last;
        private TextBox _recording;

        private App App => (App)Application.Current;

        public SettingsWindow()
        {
            InitializeComponent();
            var s = AppSettings.Current;
            _region = Hotkey.Parse(s.HotkeyRegion);
            _full = Hotkey.Parse(s.HotkeyFullscreen);
            _last = Hotkey.Parse(s.HotkeyLastRegion);
            RefreshHotkeyTexts();

            TakeOverPrintScreen.IsChecked = s.TakeOverPrintScreen;
            StartWithWindows.IsChecked = SystemIntegration.IsStartupEnabled();
            CloseAfterCopy.IsChecked = s.CloseEditorAfterCopy;
            NotifyAfterCopy.IsChecked = s.ShowNotificationAfterCopy;
            ShowMagnifier.IsChecked = s.ShowMagnifier;
            AutoUpdate.IsChecked = s.AutoUpdate;
            MaxHistory.Text = s.MaxHistory.ToString();
            SaveFolder.Text = s.EffectiveSaveFolder;
            HistoryPathText.Text = "Les captures de l'historique sont stockées dans : " + HistoryStore.Root;
            var v = Assembly.GetExecutingAssembly().GetName().Version;
            VersionText.Text = $"Snapix {v?.Major}.{v?.Minor}.{v?.Build}";
            Closed += (_, _) => StopRecording();
        }

        private void RefreshHotkeyTexts()
        {
            HkRegion.Text = _region.ToDisplayString();
            HkFull.Text = _full.ToDisplayString();
            HkLast.Text = _last.ToDisplayString();
        }

        // ---- Hotkey recording: the global hook reports the next combination (even Print Screen) ----
        private void Hotkey_GotFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            _recording = (TextBox)sender;
            _recording.Text = "Appuyez sur une touche…";
            App.Hotkeys.RecordCallback = OnRecorded;
        }

        private void Hotkey_LostFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            StopRecording();
            RefreshHotkeyTexts();
        }

        private void StopRecording()
        {
            if (App?.Hotkeys != null) App.Hotkeys.RecordCallback = null;
            _recording = null;
        }

        private void Hotkey_PreviewKeyDown(object sender, KeyEventArgs e) => e.Handled = true;

        private void OnRecorded(Hotkey hk)
        {
            if (_recording == null) return;
            const int VK_BACK = 0x08, VK_ESCAPE = 0x1B, VK_TAB = 0x09;
            if (hk.Modifiers == HotkeyModifiers.None && hk.VirtualKey == VK_TAB)
            {
                var next = _recording;
                StopRecording();
                next.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
                return;
            }
            if (hk.Modifiers == HotkeyModifiers.None && hk.VirtualKey == VK_ESCAPE)
            {
                Keyboard.Focus(this);
                return;
            }
            var value = hk.Modifiers == HotkeyModifiers.None && hk.VirtualKey == VK_BACK ? default : hk;
            if (_recording == HkRegion) _region = value;
            else if (_recording == HkFull) _full = value;
            else if (_recording == HkLast) _last = value;
            RefreshHotkeyTexts();
            _recording.Text = value.ToDisplayString();
        }

        private void Browse_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Dossier d'enregistrement", InitialDirectory = SaveFolder.Text };
            if (dlg.ShowDialog(this) == true) SaveFolder.Text = dlg.FolderName;
        }

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            var s = AppSettings.Current;
            s.HotkeyRegion = _region.ToString();
            s.HotkeyFullscreen = _full.ToString();
            s.HotkeyLastRegion = _last.ToString();

            bool takeOver = TakeOverPrintScreen.IsChecked == true;
            if (takeOver != s.TakeOverPrintScreen) SystemIntegration.SetWindowsPrintScreenSnipping(!takeOver);
            s.TakeOverPrintScreen = takeOver;

            s.StartWithWindows = StartWithWindows.IsChecked == true;
            SystemIntegration.SetStartup(s.StartWithWindows);
            s.CloseEditorAfterCopy = CloseAfterCopy.IsChecked == true;
            s.ShowNotificationAfterCopy = NotifyAfterCopy.IsChecked == true;
            s.ShowMagnifier = ShowMagnifier.IsChecked == true;
            s.AutoUpdate = AutoUpdate.IsChecked == true;
            if (int.TryParse(MaxHistory.Text.Trim(), out var max)) s.MaxHistory = Math.Clamp(max, 10, 100000);

            var defaultFolder = new AppSettings().EffectiveSaveFolder;
            s.SaveFolder = string.Equals(SaveFolder.Text.Trim(), defaultFolder, StringComparison.OrdinalIgnoreCase) ? "" : SaveFolder.Text.Trim();

            AppSettings.Save();
            App.ApplyHotkeys();
            HistoryStore.Instance.ApplyLimit();
            Close();
        }

        private void Cancel_Click(object sender, RoutedEventArgs e) => Close();
    }
}
