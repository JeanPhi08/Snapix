using System;
using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using Snapix.Core;
using Snapix.Editor;

namespace Snapix.UI
{
    public partial class HistoryWindow : Window
    {
        private App App => (App)Application.Current;

        public HistoryWindow()
        {
            InitializeComponent();
            List.ItemsSource = HistoryStore.Instance.Items;
            HistoryStore.Instance.Items.CollectionChanged += OnItemsChanged;
            Closed += (_, _) => HistoryStore.Instance.Items.CollectionChanged -= OnItemsChanged;
            UpdateCount();
        }

        private void OnItemsChanged(object sender, NotifyCollectionChangedEventArgs e) => UpdateCount();

        private void UpdateCount()
        {
            int n = HistoryStore.Instance.Items.Count;
            CountText.Text = n == 0 ? "Aucune capture" : n == 1 ? "1 capture" : $"{n} captures (les plus anciennes sont supprimées au-delà de {AppSettings.Current.MaxHistory})";
            EmptyText.Visibility = n == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private HistoryItem Selected => List.SelectedItem as HistoryItem;

        private HistoryItem FromSender(object sender) => (sender as FrameworkElement)?.DataContext as HistoryItem ?? Selected;

        private void List_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if ((e.OriginalSource as FrameworkElement)?.DataContext is HistoryItem item) App.OpenHistoryItem(item);
        }

        private void List_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && Selected != null) { App.OpenHistoryItem(Selected); e.Handled = true; }
            else if (e.Key == Key.Delete) { DeleteSelected(); e.Handled = true; }
            else if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control && Selected != null) { App.CopyHistoryItem(Selected); e.Handled = true; }
        }

        private void Open_Click(object sender, RoutedEventArgs e) { var i = FromSender(sender); if (i != null) App.OpenHistoryItem(i); }
        private void Copy_Click(object sender, RoutedEventArgs e) { var i = FromSender(sender); if (i != null) App.CopyHistoryItem(i); }
        private void Explorer_Click(object sender, RoutedEventArgs e) { var i = FromSender(sender); if (i != null) EditorWindow.OpenInExplorer(i.FinalPath); }

        private void SaveAs_Click(object sender, RoutedEventArgs e)
        {
            var item = FromSender(sender);
            if (item == null) return;
            var folder = AppSettings.Current.EffectiveSaveFolder;
            try { Directory.CreateDirectory(folder); } catch { }
            var dlg = new SaveFileDialog
            {
                Filter = "Image PNG (*.png)|*.png|Image JPEG (*.jpg)|*.jpg|Image BMP (*.bmp)|*.bmp",
                FileName = "Capture_" + item.CreatedAt.ToString("yyyy-MM-dd_HH-mm-ss") + ".png",
                InitialDirectory = folder,
            };
            if (dlg.ShowDialog(this) != true) return;
            try { ImageUtil.Save(HistoryStore.Instance.LoadFinal(item), dlg.FileName); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "Snapix", MessageBoxButton.OK, MessageBoxImage.Error); }
        }

        private void Delete_Click(object sender, RoutedEventArgs e) => DeleteSelected(FromSender(sender));

        private void DeleteSelected(HistoryItem clicked = null)
        {
            var items = List.SelectedItems.Cast<HistoryItem>().ToList();
            if (clicked != null && !items.Contains(clicked)) items = new() { clicked };
            if (items.Count == 0) return;
            var openItem = CurrentEditorItem();
            foreach (var item in items)
            {
                if (ReferenceEquals(item, openItem)) continue;
                HistoryStore.Instance.Delete(item);
            }
        }

        private static HistoryItem CurrentEditorItem()
        {
            foreach (Window w in Application.Current.Windows)
                if (w is EditorWindow ed) return ed.Document?.HistoryItem;
            return null;
        }

        private void DeleteAll_Click(object sender, RoutedEventArgs e)
        {
            if (HistoryStore.Instance.Items.Count == 0) return;
            if (MessageBox.Show(this, "Supprimer définitivement toutes les captures de l'historique ?", "Snapix",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            HistoryStore.Instance.DeleteAll(CurrentEditorItem());
        }

        private void OpenFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Directory.CreateDirectory(HistoryStore.Root);
                Process.Start("explorer.exe", $"\"{HistoryStore.Root}\"");
            }
            catch { }
        }

        private void NewCapture_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState.Minimized;
            var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
            t.Tick += (_, _) => { t.Stop(); App.CaptureRegion(); };
            t.Start();
        }
    }
}
