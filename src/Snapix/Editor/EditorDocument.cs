using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media.Imaging;
using Snapix.Core;

namespace Snapix.Editor
{
    /// <summary>The image being edited plus its annotations and undo history.</summary>
    public class EditorDocument
    {
        private record Snapshot(BitmapSource Base, List<Shape> Shapes);

        private readonly Stack<Snapshot> _undo = new();
        private readonly Stack<Snapshot> _redo = new();

        public BitmapSource Base { get; private set; }
        public List<Shape> Shapes { get; private set; }
        public HistoryItem HistoryItem { get; }

        public bool IsDirty { get; set; }
        public bool BaseChanged { get; set; }

        public EditorDocument(BitmapSource baseImage, List<Shape> shapes, HistoryItem item)
        {
            Base = baseImage;
            Shapes = shapes ?? new List<Shape>();
            HistoryItem = item;
        }

        public int PixelWidth => Base.PixelWidth;
        public int PixelHeight => Base.PixelHeight;

        public bool CanUndo => _undo.Count > 0;
        public bool CanRedo => _redo.Count > 0;

        private Snapshot Take() => new Snapshot(Base, Shapes.Select(s => s.Clone()).ToList());

        /// <summary>Call before every modification.</summary>
        public void PushUndo()
        {
            _undo.Push(Take());
            _redo.Clear();
            IsDirty = true;
            if (_undo.Count > 200)
            {
                var keep = _undo.Take(150).Reverse().ToList();
                _undo.Clear();
                foreach (var s in keep) _undo.Push(s);
            }
        }

        /// <summary>Discards the last undo point (used when a started action is cancelled).</summary>
        public void DropLastUndo()
        {
            if (_undo.Count > 0) _undo.Pop();
        }

        public bool Undo()
        {
            if (_undo.Count == 0) return false;
            _redo.Push(Take());
            Restore(_undo.Pop());
            return true;
        }

        public bool Redo()
        {
            if (_redo.Count == 0) return false;
            _undo.Push(Take());
            Restore(_redo.Pop());
            return true;
        }

        private void Restore(Snapshot s)
        {
            if (!ReferenceEquals(Base, s.Base)) BaseChanged = true;
            Base = s.Base;
            Shapes = s.Shapes;
            IsDirty = true;
        }

        public void Crop(Int32Rect r)
        {
            if (r.Width < 2 || r.Height < 2) return;
            PushUndo();
            Base = ImageUtil.Crop(Base, r);
            foreach (var s in Shapes) s.Move(-r.X, -r.Y);
            BaseChanged = true;
        }

        public BitmapSource RenderFinal() => Renderer.RenderToBitmap(Base, Shapes);
    }
}
