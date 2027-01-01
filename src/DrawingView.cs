using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace LineArt;

/// <summary>Shows a drawing and turns the mouse into selections: click, rectangle or brush. The wheel zooms, the right or middle button pans.</summary>
public sealed class DrawingView : FrameworkElement
{
    static readonly Brush Accent = Frozen(new SolidColorBrush(Color.FromRgb(0x1D, 0x5F, 0xD6)));
    static readonly Brush AccentArea = Frozen(new SolidColorBrush(Color.FromArgb(0x24, 0x1D, 0x5F, 0xD6)));
    static readonly Brush Desk = Frozen(new SolidColorBrush(Color.FromRgb(0xDD, 0xE3, 0xE8)));
    static readonly Pen AccentPen = Frozen(new Pen(Accent, 1));
    static readonly Pen Halo = Frozen(new Pen(Brushes.White, 3));

    readonly DrawingVisual picture = new(), marks = new(), pointer = new();
    readonly VisualCollection layers;
    LineDrawing? drawing;
    double scale = 1;
    Vector offset;
    bool fitted = true;
    Point mouse, dragStart;
    enum Drag { None, Select, Brush, Pan }
    Drag drag;

    public event Action? SelectionChanged;

    public DrawingView()
    {
        layers = new(this) { picture, marks, pointer };
        ClipToBounds = true;
        Focusable = true;
        FocusVisualStyle = null;
    }

    public LineDrawing? Drawing
    {
        get => drawing;
        set
        {
            drawing = value;
            Fit();
        }
    }

    bool brush;
    public bool BrushMode
    {
        get => brush;
        set
        {
            brush = value;
            Cursor = value ? Cursors.None : Cursors.Arrow;
            ShowPointer();
        }
    }

    double brushSize = 30;
    /// <summary>Diameter on screen.</summary>
    public double BrushSize
    {
        get => brushSize;
        set
        {
            brushSize = value;
            ShowPointer();
        }
    }

    public bool SkipOutline { get; set; }

    protected override int VisualChildrenCount => layers.Count;
    protected override Visual GetVisualChild(int index) => layers[index];
    protected override void OnRender(DrawingContext dc) => dc.DrawRectangle(Desk, null, new Rect(RenderSize));

    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        if (fitted) Fit();
    }

    public void Fit()
    {
        if (drawing is null || ActualWidth == 0) return;
        scale = Math.Min(ActualWidth / drawing.Size.Width, ActualHeight / drawing.Size.Height);
        offset = new((ActualWidth - drawing.Size.Width * scale) / 2, (ActualHeight - drawing.Size.Height * scale) / 2);
        fitted = true;
        Redraw();
    }

    public void Zoom(double factor, Point? around = null)
    {
        var p = around ?? new Point(ActualWidth / 2, ActualHeight / 2);
        factor = Math.Clamp(scale * factor, .05, 40) / scale;
        offset = (Vector)p + (offset - (Vector)p) * factor;
        scale *= factor;
        fitted = false;
        Redraw();
    }

    Point ToDrawing(Point p) => (Point)((p - offset - new Point()) / scale);

    public void Redraw()
    {
        if (drawing is null) return;
        using (var dc = picture.RenderOpen())
        {
            dc.DrawGeometry(Brushes.White, null, Shape("F0" + drawing.FillData()));
            dc.DrawGeometry(null, Stroke(Brushes.Black, drawing.OutlineWidth), Shape(string.Concat(drawing.StrokeData(LineKind.Outline))));
            dc.DrawGeometry(null, Stroke(Brushes.Black, drawing.DetailWidth), Shape(string.Concat(drawing.StrokeData(LineKind.Inner))));
            dc.DrawGeometry(Brushes.Black, null, Shape("F1" + string.Concat(drawing.AreaData(LineKind.Fold))));
            dc.DrawGeometry(Brushes.Black, null, Shape("F0" + string.Concat(drawing.AreaData(LineKind.Text))));
        }
        MarkSelection();
    }

    void MarkSelection()
    {
        if (drawing is null) return;
        picture.Transform = marks.Transform = new MatrixTransform(scale, 0, 0, scale, offset.X, offset.Y);
        using (var dc = marks.RenderOpen())
            foreach (var l in drawing.Lines)
            {
                if (!l.Selected.Contains(true)) continue;
                if (l.Area is not null)
                {
                    dc.DrawGeometry(Accent, Stroke(Accent, 2 / scale), l.Area);
                    continue;
                }
                var width = l.Kind == LineKind.Outline ? drawing.OutlineWidth : drawing.DetailWidth;
                dc.DrawGeometry(null, Stroke(Accent, Math.Max(width, 3 / scale)), Shape(string.Concat(l.Runs(i => l.Selected[i]).Select(r => SvgPath.Text(r)))));
            }
        ShowPointer();
    }

    void ShowPointer()
    {
        using var dc = pointer.RenderOpen();
        if (drag == Drag.Select && (mouse - dragStart).Length > 3) dc.DrawRectangle(AccentArea, AccentPen, new Rect(dragStart, mouse));
        if (!brush || drag == Drag.Pan || !(IsMouseOver || drag == Drag.Brush)) return;
        dc.DrawEllipse(drag == Drag.Brush ? AccentArea : null, Halo, mouse, brushSize / 2, brushSize / 2);
        dc.DrawEllipse(null, AccentPen, mouse, brushSize / 2, brushSize / 2);
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        if (drawing is null || drag != Drag.None) return;
        Focus();
        mouse = dragStart = e.GetPosition(this);
        drag = e.ChangedButton != MouseButton.Left ? Drag.Pan : brush ? Drag.Brush : Drag.Select;
        CaptureMouse();
        if (drag == Drag.Pan) Cursor = Cursors.SizeAll;
        if (drag == Drag.Brush) Paint(mouse);
        ShowPointer();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var last = mouse;
        mouse = e.GetPosition(this);
        if (drag == Drag.Pan)
        {
            offset += mouse - last;
            fitted = false;
            picture.Transform = marks.Transform = new MatrixTransform(scale, 0, 0, scale, offset.X, offset.Y);
        }
        else if (drag == Drag.Brush) Paint(last);
        ShowPointer();
    }

    void Paint(Point from)
    {
        drawing!.Brush(ToDrawing(from), ToDrawing(mouse), brushSize / 2 / scale, !Keyboard.Modifiers.HasFlag(ModifierKeys.Alt), SkipOutline);
        MarkSelection();
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (drag == Drag.Select)
        {
            var add = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
            if (!add) drawing!.ClearSelection();
            if ((mouse - dragStart).Length > 3) drawing!.SelectInside(new Rect(ToDrawing(dragStart), ToDrawing(mouse)), SkipOutline);
            else if (drawing!.Pick(ToDrawing(mouse), 8 / scale, SkipOutline) is { } line) LineDrawing.Select(line, !(add && line.Selected.Contains(true)));
        }
        var selected = drag is Drag.Select or Drag.Brush;
        drag = Drag.None;
        ReleaseMouseCapture();
        BrushMode = brush;
        MarkSelection();
        if (selected) SelectionChanged?.Invoke();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        drag = Drag.None;
        ShowPointer();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        ShowPointer();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        Zoom(Math.Pow(1.2, e.Delta / 120.0), e.GetPosition(this));
    }

    static Geometry Shape(string data) => Geometry.Parse(data);

    static Pen Stroke(Brush b, double width) => Frozen(new Pen(b, width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round });

    static T Frozen<T>(T f) where T : Freezable
    {
        f.Freeze();
        return f;
    }
}
