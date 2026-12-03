using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Snapix.Editor;

namespace Snapix.Core
{
    public class HistoryItem : INotifyPropertyChanged
    {
        public string Id { get; init; }
        public string Folder { get; init; }
        public DateTime CreatedAt { get; init; }

        private int _width, _height;
        public int Width { get => _width; set { _width = value; OnChanged(nameof(Width)); OnChanged(nameof(SizeText)); } }
        public int Height { get => _height; set { _height = value; OnChanged(nameof(Height)); OnChanged(nameof(SizeText)); } }

        public string BasePath => Path.Combine(Folder, "base.png");
        public string FinalPath => Path.Combine(Folder, "final.png");
        public string ThumbPath => Path.Combine(Folder, "thumb.png");
        public string AnnotationsPath => Path.Combine(Folder, "annotations.json");

        private ImageSource _thumb;
        public ImageSource Thumbnail
        {
            get => _thumb ??= ImageUtil.LoadThumbnail(ThumbPath);
        }

        public void SetThumbnail(ImageSource thumb)
        {
            _thumb = thumb;
            OnChanged(nameof(Thumbnail));
        }

        public string SizeText => $"{Width} × {Height}";

        public string DateText
        {
            get
            {
                var fr = CultureInfo.GetCultureInfo("fr-FR");
                var today = DateTime.Today;
                if (CreatedAt.Date == today) return "Aujourd'hui " + CreatedAt.ToString("HH:mm:ss", fr);
                if (CreatedAt.Date == today.AddDays(-1)) return "Hier " + CreatedAt.ToString("HH:mm", fr);
                return CreatedAt.ToString("ddd d MMM yyyy, HH:mm", fr);
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;
        private void OnChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>
    /// Every capture is stored in its own folder under %LOCALAPPDATA%\Snapix\History with the
    /// original image, the annotations (so they stay editable) and a rendered copy.
    /// </summary>
    public class HistoryStore
    {
        public static HistoryStore Instance { get; } = new HistoryStore();

        public static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Snapix", "History");

        public ObservableCollection<HistoryItem> Items { get; } = new();

        public event Action Changed;

        private const string IdFormat = "yyyyMMdd_HHmmss_fff";

        public void Load()
        {
            Items.Clear();
            try
            {
                Directory.CreateDirectory(Root);
                var dirs = Directory.GetDirectories(Root).OrderByDescending(d => Path.GetFileName(d), StringComparer.Ordinal);
                foreach (var dir in dirs)
                {
                    var id = Path.GetFileName(dir);
                    if (!DateTime.TryParseExact(id, IdFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var created)) continue;
                    if (!File.Exists(Path.Combine(dir, "base.png"))) continue;
                    var item = new HistoryItem { Id = id, Folder = dir, CreatedAt = created };
                    ReadSize(item);
                    Items.Add(item);
                }
            }
            catch { }
            Changed?.Invoke();
        }

        private static void ReadSize(HistoryItem item)
        {
            try
            {
                using var fs = new FileStream(File.Exists(item.FinalPath) ? item.FinalPath : item.BasePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                var frame = BitmapDecoder.Create(fs, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
                item.Width = frame.PixelWidth;
                item.Height = frame.PixelHeight;
            }
            catch { }
        }

        // Disk writes run in the background, one after the other, so the UI never waits for PNG encoding.
        private Task _writes = Task.CompletedTask;
        private readonly object _writeLock = new();

        private void QueueWrite(Action write)
        {
            lock (_writeLock)
            {
                _writes = _writes.ContinueWith(_ =>
                {
                    try { write(); }
                    catch (Exception ex) { App.LogError(ex); }
                }, TaskScheduler.Default);
            }
        }

        /// <summary>Waits for pending writes (before reading files back, or on exit).</summary>
        public void Flush(int timeoutMs = 15000)
        {
            Task t;
            lock (_writeLock) t = _writes;
            try { t.Wait(timeoutMs); } catch { }
        }

        public HistoryItem Add(BitmapSource image)
        {
            var now = DateTime.Now;
            var id = now.ToString(IdFormat, CultureInfo.InvariantCulture);
            var dir = Path.Combine(Root, id);
            while (Directory.Exists(dir)) { now = now.AddMilliseconds(1); id = now.ToString(IdFormat, CultureInfo.InvariantCulture); dir = Path.Combine(Root, id); }
            Directory.CreateDirectory(dir);

            var item = new HistoryItem { Id = id, Folder = dir, CreatedAt = now, Width = image.PixelWidth, Height = image.PixelHeight };
            var thumb = ImageUtil.MakeThumbnail(image, 320, 200);
            item.SetThumbnail(thumb);
            QueueWrite(() =>
            {
                ImageUtil.Save(image, item.BasePath);
                ImageUtil.Save(image, item.FinalPath);
                ImageUtil.Save(thumb, item.ThumbPath);
                File.WriteAllText(item.AnnotationsPath, "[]");
            });

            Items.Insert(0, item);
            Trim();
            Changed?.Invoke();
            return item;
        }

        public void Save(HistoryItem item, EditorDocument doc, BitmapSource final = null)
        {
            if (item == null || doc == null) return;
            try
            {
                final ??= doc.RenderFinal();
                var thumb = ImageUtil.MakeThumbnail(final, 320, 200);
                var baseImg = doc.BaseChanged ? doc.Base : null;
                var json = Shape.Serialize(doc.Shapes);
                doc.BaseChanged = false;
                doc.IsDirty = false;

                item.Width = final.PixelWidth;
                item.Height = final.PixelHeight;
                item.SetThumbnail(thumb);

                QueueWrite(() =>
                {
                    Directory.CreateDirectory(item.Folder);
                    if (baseImg != null) ImageUtil.Save(baseImg, item.BasePath);
                    File.WriteAllText(item.AnnotationsPath, json);
                    ImageUtil.Save(final, item.FinalPath);
                    ImageUtil.Save(thumb, item.ThumbPath);
                });
                Changed?.Invoke();
            }
            catch (Exception ex) { App.LogError(ex); }
        }

        public EditorDocument Open(HistoryItem item)
        {
            Flush();
            var baseImg = ImageUtil.LoadPng(item.BasePath);
            List<Shape> shapes = new();
            if (File.Exists(item.AnnotationsPath))
                shapes = Shape.Deserialize(File.ReadAllText(item.AnnotationsPath));
            return new EditorDocument(baseImg, shapes, item);
        }

        public BitmapSource LoadFinal(HistoryItem item)
        {
            Flush();
            if (File.Exists(item.FinalPath)) return ImageUtil.LoadPng(item.FinalPath);
            return Open(item).RenderFinal();
        }

        public void Delete(HistoryItem item)
        {
            Flush();
            try { if (Directory.Exists(item.Folder)) Directory.Delete(item.Folder, true); } catch { }
            Items.Remove(item);
            Changed?.Invoke();
        }

        public void DeleteAll(HistoryItem except = null)
        {
            Flush();
            foreach (var item in Items.ToList())
            {
                if (ReferenceEquals(item, except)) continue;
                try { if (Directory.Exists(item.Folder)) Directory.Delete(item.Folder, true); } catch { }
                Items.Remove(item);
            }
            Changed?.Invoke();
        }

        private void Trim()
        {
            int max = Math.Max(10, AppSettings.Current.MaxHistory);
            while (Items.Count > max)
            {
                var last = Items[^1];
                try { if (Directory.Exists(last.Folder)) Directory.Delete(last.Folder, true); } catch { }
                Items.RemoveAt(Items.Count - 1);
            }
        }

        public void ApplyLimit()
        {
            Trim();
            Changed?.Invoke();
        }
    }
}
