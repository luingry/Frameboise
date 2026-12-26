using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media.Imaging;
using Frameboise.Core;
using Frameboise.Editor.Elements;

namespace Frameboise.Editor
{
    /// <summary>
    /// The whole document: picture, crop and stacked elements, bottom first. Immutable; the picture itself is never
    /// modified, so every edit stays reversible.
    /// </summary>
    public sealed class EditorState
    {
        private readonly Element[] _elements;

        private EditorState(BitmapSource picture, PixelRect crop, Element[] elements, int nextStep)
        {
            Picture = picture;
            Crop = crop;
            _elements = elements;
            NextStep = nextStep;
        }

        public BitmapSource Picture { get; }

        /// <summary>The part that is kept; the whole picture when nothing was cropped.</summary>
        public PixelRect Crop { get; }

        public IReadOnlyList<Element> Elements => _elements;

        /// <summary>Number of the next step marker.</summary>
        public int NextStep { get; }

        public PixelRect Whole => new PixelRect(0, 0, Picture.PixelWidth, Picture.PixelHeight);

        public bool IsCropped => !Crop.Equals(Whole);

        /// <summary>The finished image: the crop, enlarged to hold the annotations outside it.</summary>
        public PixelRect Sheet => Editor.Sheet.Around(Crop, _elements, Whole);

        public static EditorState For(BitmapSource picture) =>
            new EditorState(picture, new PixelRect(0, 0, picture.PixelWidth, picture.PixelHeight), Array.Empty<Element>(), 1);

        public Element Find(int id) => _elements.FirstOrDefault(e => e.Id == id);

        public EditorState WithCrop(PixelRect crop)
        {
            PixelRect inside = crop.Intersect(Whole);
            return inside.IsEmpty ? this : new EditorState(Picture, inside, _elements, NextStep);
        }

        public EditorState WithNextStep(int next) => new EditorState(Picture, Crop, _elements, Math.Max(1, Math.Min(999, next)));

        /// <summary>Adds on top. A step takes the next number.</summary>
        public EditorState Add(Element element) =>
            new EditorState(Picture, Crop, _elements.Concat(new[] { element }).ToArray(), element is StepElement step ? step.Number + 1 : NextStep);

        public EditorState Replace(Element element) =>
            new EditorState(Picture, Crop, _elements.Select(e => e.Id == element.Id ? element : e).ToArray(), NextStep);

        /// <summary>Removing a step moves the ones after it down by one.</summary>
        public EditorState Remove(int id)
        {
            Element gone = Find(id);
            if (gone == null)
            {
                return this;
            }
            IEnumerable<Element> rest = _elements.Where(e => e.Id != id);
            int next = NextStep;
            if (gone is StepElement step)
            {
                rest = rest.Select(e => e is StepElement s && s.Number > step.Number ? s.WithNumber(s.Number - 1) : e);
                next = Math.Max(1, next > step.Number ? next - 1 : next);
            }
            return new EditorState(Picture, Crop, rest.ToArray(), next);
        }

        /// <param name="by">+1 brings the element one place forward, -1 sends it one back.</param>
        public EditorState Reorder(int id, int by)
        {
            int index = Array.FindIndex(_elements, e => e.Id == id);
            int target = index + by;
            if (index < 0 || target < 0 || target >= _elements.Length)
            {
                return this;
            }
            var list = _elements.ToList();
            Element element = list[index];
            list.RemoveAt(index);
            list.Insert(target, element);
            return new EditorState(Picture, Crop, list.ToArray(), NextStep);
        }
    }

    /// <summary>Undo and redo as a list of states.</summary>
    public sealed class EditorHistory
    {
        private readonly Stack<EditorState> _undo = new Stack<EditorState>();
        private readonly Stack<EditorState> _redo = new Stack<EditorState>();
        private EditorState _clean;
        private string _series;

        public EditorHistory(EditorState initial)
        {
            Current = initial;
            _clean = initial;
        }

        public EditorState Current { get; private set; }

        public bool CanUndo => _undo.Count > 0;

        public bool CanRedo => _redo.Count > 0;

        /// <summary>There are annotations that were neither copied nor saved. The choice of area alone is not work to lose.</summary>
        public bool IsDirty => !ReferenceEquals(Current, _clean) && Current.Elements.Count > 0;

        /// <param name="series">Consecutive changes with the same name (wheel notches, nudges) undo as one.</param>
        public void Commit(EditorState next, string series = null)
        {
            if (ReferenceEquals(next, Current))
            {
                return;
            }
            if (series == null || series != _series || _undo.Count == 0)
            {
                _undo.Push(Current);
            }
            _series = series;
            _redo.Clear();
            Current = next;
        }

        /// <summary>The next change starts its own undo step.</summary>
        public void EndSeries() => _series = null;

        public void Undo() => Step(_undo, _redo);

        public void Redo() => Step(_redo, _undo);

        public void MarkClean(EditorState state) => _clean = state;

        private void Step(Stack<EditorState> from, Stack<EditorState> to)
        {
            if (from.Count > 0)
            {
                to.Push(Current);
                Current = from.Pop();
                _series = null;
            }
        }
    }
}
