using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace FileDeck;

/// <summary>Tiles of one size, of which only those on the screen exist: a folder with thousands of photos opens at once. They stand in
/// rows that go on below, or (<see cref="Down"/>) in columns that go on to the right.</summary>
internal sealed class TilePanel : VirtualizingPanel, IScrollInfo
{
    public static readonly DependencyProperty TileProperty = DependencyProperty.Register(nameof(Tile), typeof(Size), typeof(TilePanel),
        new FrameworkPropertyMetadata(new Size(120, 140), FrameworkPropertyMetadataOptions.AffectsMeasure));
    public static readonly DependencyProperty DownProperty = DependencyProperty.Register(nameof(Down), typeof(bool), typeof(TilePanel),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public Size Tile { get => (Size)GetValue(TileProperty); set => SetValue(TileProperty, value); }
    public bool Down { get => (bool)GetValue(DownProperty); set => SetValue(DownProperty, value); }

    private Size _extent, _viewport;
    private double _offset;

    // "along" is the way it scrolls, "across" the other one; a line is a row, or a column
    private double Along(Size s) => Down ? s.Width : s.Height;
    private double Step => Along(Tile);
    private int InLine(Size room) => Math.Max(1, (int)(Down ? room.Height / Tile.Height : room.Width / Tile.Width));
    private int Count => ItemsControl.GetItemsOwner(this)?.Items.Count ?? 0;

    protected override Size MeasureOverride(Size given)
    {
        var room = new Size(double.IsInfinity(given.Width) ? 800 : given.Width, double.IsInfinity(given.Height) ? 600 : given.Height);
        var (count, inLine) = (Count, InLine(room));
        var length = (count + inLine - 1) / inLine * Step;
        var extent = Down ? new Size(length, room.Height) : new Size(room.Width, length);
        var offset = Math.Clamp(_offset, 0, Math.Max(0, length - Along(room)));
        if (extent != _extent || room != _viewport || offset != _offset)
        {
            (_extent, _viewport, _offset) = (extent, room, offset);
            ScrollOwner?.InvalidateScrollInfo();
        }

        // one line more on each side, so the arrow keys have somewhere to go
        var first = Math.Max(0, (int)(offset / Step) - 1) * inLine;
        var last = Math.Min(count, ((int)Math.Ceiling((offset + Along(room)) / Step) + 1) * inLine) - 1;

        var children = InternalChildren;   // (the generator exists only after this was asked for)
        var generator = ItemContainerGenerator;
        for (var i = children.Count - 1; i >= 0; i--)
        {
            var at = new GeneratorPosition(i, 0);
            var index = generator.IndexFromGeneratorPosition(at);
            if (index >= first && index <= last || children[i].IsKeyboardFocusWithin) continue;
            generator.Remove(at, 1);
            RemoveInternalChildRange(i, 1);
        }
        if (last >= first)
        {
            var start = generator.GeneratorPositionFromIndex(first);
            var place = start.Offset == 0 ? start.Index : start.Index + 1;
            using (generator.StartAt(start, GeneratorDirection.Forward, true))
                for (var i = first; i <= last; i++, place++)
                {
                    var child = (UIElement)generator.GenerateNext(out var isNew);
                    if (isNew)
                    {
                        if (place >= children.Count) AddInternalChild(child); else InsertInternalChild(place, child);
                        generator.PrepareItemContainer(child);
                    }
                }
        }
        foreach (UIElement child in children) child.Measure(Tile);
        return new Size(room.Width, double.IsInfinity(given.Height) ? extent.Height : room.Height);
    }

    protected override Size ArrangeOverride(Size size)
    {
        var generator = ItemContainerGenerator;
        var inLine = InLine(_viewport);
        for (var i = 0; i < InternalChildren.Count; i++)
        {
            var (line, at) = Math.DivRem(generator.IndexFromGeneratorPosition(new GeneratorPosition(i, 0)), inLine);
            InternalChildren[i].Arrange(new Rect(Down ? new Point(line * Step - _offset, at * Tile.Height) : new Point(at * Tile.Width, line * Step - _offset), Tile));
        }
        return size;
    }

    /// <summary>The numbers of the tiles a box touches, also of those that aren't on the screen; it is measured from the panel's own corner.</summary>
    public IEnumerable<int> In(Rect box)
    {
        var inLine = InLine(_viewport);
        var (from, to) = Down ? (box.Left, box.Right) : (box.Top, box.Bottom);
        var (left, right, side) = Down ? (box.Top, box.Bottom, Tile.Height) : (box.Left, box.Right, Tile.Width);
        if (to + _offset < 0 || right < 0) yield break;
        for (var line = (int)(Math.Max(0, from + _offset) / Step); line <= (int)((to + _offset) / Step); line++)
            for (var at = (int)(Math.Max(0, left) / side); at < inLine && at <= (int)(right / side); at++)
                if (line * inLine + at is var i && i < Count) yield return i;
    }

    protected override void OnItemsChanged(object sender, ItemsChangedEventArgs e)
    {
        if (e.Action is System.Collections.Specialized.NotifyCollectionChangedAction.Remove or System.Collections.Specialized.NotifyCollectionChangedAction.Replace
            or System.Collections.Specialized.NotifyCollectionChangedAction.Move && e.ItemUICount > 0)
            RemoveInternalChildRange(e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Move ? e.OldPosition.Index : e.Position.Index, e.ItemUICount);
        InvalidateMeasure();
    }

    protected override void BringIndexIntoView(int index)
    {
        if (Along(_viewport) <= 0) return;
        var top = index / InLine(_viewport) * Step;
        if (top < _offset) To(top);
        else if (top + Step > _offset + Along(_viewport)) To(Math.Min(top, top + Step - Along(_viewport)));
        UpdateLayout();
    }

    public ScrollViewer? ScrollOwner { get; set; }
    public bool CanVerticallyScroll { get; set; }
    public bool CanHorizontallyScroll { get; set; }
    public double ExtentWidth => _extent.Width;
    public double ExtentHeight => _extent.Height;
    public double ViewportWidth => _viewport.Width;
    public double ViewportHeight => _viewport.Height;
    public double HorizontalOffset => Down ? _offset : 0;
    public double VerticalOffset => Down ? 0 : _offset;

    public void SetHorizontalOffset(double offset) { if (Down) To(offset); }
    public void SetVerticalOffset(double offset) { if (!Down) To(offset); }

    private void To(double offset)
    {
        offset = Math.Clamp(offset, 0, Math.Max(0, Along(_extent) - Along(_viewport)));
        if (offset == _offset) return;
        _offset = offset;
        ScrollOwner?.InvalidateScrollInfo();
        InvalidateMeasure();
    }

    public Rect MakeVisible(Visual visual, Rect r)
    {
        for (DependencyObject? v = visual; v is not null && v != this; v = VisualTreeHelper.GetParent(v))
            if (v is UIElement u && InternalChildren.IndexOf(u) is >= 0 and var i)
            {
                BringIndexIntoView(ItemContainerGenerator.IndexFromGeneratorPosition(new GeneratorPosition(i, 0)));
                break;
            }
        return r;
    }

    // the wheel and the page keys go along, whichever way that is
    private void By(double d) => To(_offset + d);
    private double Notch => Down ? Step / 2 : Math.Max(Step * 0.75, 60);
    public void LineUp() => By(-Step / 2);
    public void LineDown() => By(Step / 2);
    public void PageUp() => By(-Along(_viewport));
    public void PageDown() => By(Along(_viewport));
    public void MouseWheelUp() => By(-Notch);
    public void MouseWheelDown() => By(Notch);
    public void LineLeft() { if (Down) LineUp(); }
    public void LineRight() { if (Down) LineDown(); }
    public void PageLeft() { if (Down) PageUp(); }
    public void PageRight() { if (Down) PageDown(); }
    public void MouseWheelLeft() { if (Down) MouseWheelUp(); }
    public void MouseWheelRight() { if (Down) MouseWheelDown(); }
}
