using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Xml;
using System.Xml.Linq;

namespace LineArt;

public enum LineKind { Outline, Inner, Fold, Text }

/// <summary>One line of a drawing. Outlines and inner lines are cut into short pieces, so the brush can take a part of them.</summary>
public sealed class Line
{
    const double PieceLength = 24;

    public readonly LineKind Kind;
    public readonly bool Closed;
    /// <summary>Path data as it was in the file.</summary>
    public readonly string Data;
    public readonly Point[][] Curves;
    /// <summary>Cubic Beziers of four points. Folds and letters are a single piece without curves here.</summary>
    public readonly (int Curve, Point[] Points)[] Pieces;
    /// <summary>Points along each piece, close together, for picking.</summary>
    public readonly Point[][] Samples;
    public readonly Geometry? Area;
    public bool[] Removed, Selected;
    /// <summary>First entity in the DXF layer and how many belong to this line.</summary>
    public int Entity, Entities = 1;
    public int Fill = -1;

    public Line(LineKind kind, string data)
    {
        (Kind, Data, Closed) = (kind, data, data.Contains('Z'));
        var parts = SvgPath.Split(data).Select(SvgPath.Curves).ToList();
        Curves = parts.SelectMany(c => c).ToArray();
        if (kind is LineKind.Outline or LineKind.Inner)
        {
            Pieces = Curves.SelectMany((c, i) => SvgPath.Cut(c, PieceLength).Select(p => (i, p))).ToArray();
            Samples = Pieces.Select(p => SvgPath.Sample(p.Points)).ToArray();
        }
        else
        {
            Pieces = [(0, [])];
            Samples = [Curves.SelectMany(SvgPath.Sample).ToArray()];
            Area = Geometry.Parse("F0" + data);
            Area.Freeze();
            if (kind == LineKind.Text) Entities = parts.Count;
        }
        Removed = new bool[Pieces.Length];
        Selected = new bool[Pieces.Length];
    }

    public bool Whole => !Removed.Contains(true);
    public bool Gone => !Removed.Contains(false);

    /// <summary>Connected stretches of the pieces that pass the filter, as curves.</summary>
    public IEnumerable<List<Point[]>> Runs(Func<int, bool> wanted)
    {
        int n = Pieces.Length, start = 0;
        // A closed line that is cut somewhere starts right after the cut, so no run is split at the old starting point.
        if (Closed) while (start < n && wanted(start)) start++;
        if (start == n) start = 0;
        var run = new List<int>();
        for (var k = 0; k < n; k++)
        {
            var i = (start + k) % n;
            if (wanted(i)) run.Add(i);
            if (run.Count > 0 && (!wanted(i) || k == n - 1))
            {
                yield return Merge(run);
                run = [];
            }
        }
    }

    /// <summary>Pieces that still form a complete curve go back to that curve.</summary>
    List<Point[]> Merge(List<int> run)
    {
        var result = new List<Point[]>();
        for (var k = 0; k < run.Count;)
        {
            var curve = Pieces[run[k]].Curve;
            var count = Pieces.Count(p => p.Curve == curve);
            var complete = (run[k] == 0 || Pieces[run[k] - 1].Curve != curve) && k + count <= run.Count && Pieces[run[k + count - 1]].Curve == curve;
            if (complete) result.Add(Curves[curve]);
            else result.Add(Pieces[run[k]].Points);
            k += complete ? count : 1;
        }
        return result;
    }
}

/// <summary>The path syntax of the engine: absolute M, C and Z only.</summary>
static partial class SvgPath
{
    [GeneratedRegex(@"-?\d+(\.\d+)?")]
    private static partial Regex Number();

    public static IEnumerable<string> Split(string data) => data.Split('M', StringSplitOptions.RemoveEmptyEntries).Select(p => "M" + p);

    public static Point[][] Curves(string part)
    {
        var v = Number().Matches(part).Select(m => double.Parse(m.Value, CultureInfo.InvariantCulture)).ToArray();
        if (v.Length < 8 || v.Length % 6 != 2) throw new FormatException("This SVG was not made by DID Line Art.");
        var p = Enumerable.Range(0, v.Length / 2).Select(i => new Point(v[2 * i], v[2 * i + 1])).ToArray();
        return Enumerable.Range(0, (p.Length - 1) / 3).Select(i => p[(3 * i)..(3 * i + 4)]).ToArray();
    }

    public static string Text(IReadOnlyList<Point[]> curves, bool closed = false)
    {
        static string F(Point p) => string.Create(CultureInfo.InvariantCulture, $"{p.X:0.0},{p.Y:0.0}");
        var b = new StringBuilder("M").Append(F(curves[0][0]));
        foreach (var c in curves) b.Append('C').Append(F(c[1])).Append(' ').Append(F(c[2])).Append(' ').Append(F(c[3]));
        return b.Append(closed ? "Z" : "").ToString();
    }

    public static Point At(Point[] c, double t)
    {
        double s = 1 - t, a = s * s * s, b = 3 * s * s * t, d = 3 * s * t * t, e = t * t * t;
        return new(a * c[0].X + b * c[1].X + d * c[2].X + e * c[3].X, a * c[0].Y + b * c[1].Y + d * c[2].Y + e * c[3].Y);
    }

    static double Length(Point[] c) => (c[1] - c[0]).Length + (c[2] - c[1]).Length + (c[3] - c[2]).Length;

    public static Point[] Sample(Point[] c)
    {
        var n = Math.Max(1, (int)Math.Ceiling(Length(c) / 3));
        return Enumerable.Range(0, n + 1).Select(i => At(c, (double)i / n)).ToArray();
    }

    public static IEnumerable<Point[]> Cut(Point[] c, double length)
    {
        static Point Mix(Point a, Point b, double t) => a + (b - a) * t;
        for (var n = Math.Max(1, (int)Math.Ceiling(Length(c) / length)); n > 1; n--)
        {
            var t = 1.0 / n;
            Point a = Mix(c[0], c[1], t), b = Mix(c[1], c[2], t), d = Mix(c[2], c[3], t), ab = Mix(a, b, t), bd = Mix(b, d, t), m = Mix(ab, bd, t);
            yield return [c[0], a, ab, m];
            c = [m, bd, d, c[3]];
        }
        yield return c;
    }

    /// <summary>Makes a tapered fold thicker or thinner around its middle. Its two sides run between the same two tips.</summary>
    public static List<Point[]> Thicken(Point[][] curves, double factor)
    {
        var lengths = curves.Select(Length).ToArray();
        double half = lengths.Sum() / 2, sum = 0, best = double.MaxValue;
        var split = 1;
        for (var i = 0; i < curves.Length - 1; i++)
        {
            sum += lengths[i];
            if (Math.Abs(sum - half) < best) (best, split) = (Math.Abs(sum - half), i + 1);
        }
        var sides = new[] { curves[..split], curves[split..] }.Select(s => s.SelectMany(Sample).ToArray()).ToArray();
        Point Move(Point p, Point[] other)
        {
            var q = other.MinBy(o => (o - p).LengthSquared);
            return p + (p - q) * ((factor - 1) / 2);
        }
        Point tip = curves[0][0], end = curves[split - 1][3];
        return curves.Select((c, i) => c.Select((p, k) => p == tip || p == end ? p : Move(p, sides[i < split ? 1 : 0])).ToArray()).ToList();
    }
}

/// <summary>A drawing made by the engine, opened for editing. Nothing is written before Save.</summary>
public sealed class LineDrawing
{
    sealed record State(bool[][] Removed, double OutlineWidth, double DetailWidth);

    readonly string svg, dxf;
    readonly byte[]? originalDxf;
    readonly List<string> fills = [];
    readonly double firstOutline, firstDetail;
    readonly Stack<State> undo = new(), redo = new();
    State saved;
    string lastChange = "";

    public readonly Size Size;
    public readonly List<Line> Lines = [];
    public double OutlineWidth { get; private set; }
    public double DetailWidth { get; private set; }

    public LineDrawing(string path)
    {
        svg = path;
        dxf = Path.ChangeExtension(path, ".dxf");
        XElement root;
        try { root = XDocument.Load(path).Root!; }
        catch (XmlException) { throw new FormatException("This file is not a readable SVG."); }
        var groups = root.Elements().Where(e => e.Name.LocalName == "g").ToDictionary(g => (string?)g.Attribute("id") ?? "", g => g.Elements().ToList());
        var box = ((string?)root.Attribute("viewBox"))?.Split(' ');
        if (box?.Length != 4 || !groups.TryGetValue("outline", out var outline) || outline.Count == 0)
            throw new FormatException("This SVG was not made by DID Line Art.");
        Size = new(Number(box[2]), Number(box[3]));

        static string Data(XElement e) => (string?)e.Attribute("d") ?? "";
        firstOutline = OutlineWidth = Number((string?)outline[^1].Attribute("stroke-width"));
        fills.AddRange(SvgPath.Split(Data(outline[0])));
        foreach (var part in SvgPath.Split(Data(outline[^1]))) Lines.Add(new(LineKind.Outline, part));
        if (outline.Count == 1) for (var i = 0; i < Lines.Count; i++) Lines[i].Fill = i;
        else
        {
            var areas = fills.Select(f => SvgPath.Curves(f).SelectMany(SvgPath.Sample).ToArray()).ToList();
            foreach (var line in Lines)
            {
                var p = line.Samples[line.Samples.Length / 2][0];
                line.Fill = Enumerable.Range(0, areas.Count).MinBy(i => areas[i].Min(q => (q - p).LengthSquared));
            }
        }

        foreach (var (id, kind) in new[] { ("inner-lines", LineKind.Inner), ("folds", LineKind.Fold), ("text", LineKind.Text) })
            if (groups.TryGetValue(id, out var paths)) Lines.AddRange(paths.Select(p => new Line(kind, Data(p))));
        firstDetail = DetailWidth = groups.TryGetValue("inner-lines", out var inner) && inner.Count > 0
            ? Number((string?)inner[0].Parent!.Attribute("stroke-width")) : 2.1;

        foreach (var kind in Lines.GroupBy(l => l.Kind))
        {
            var next = 0;
            foreach (var line in kind) (line.Entity, next) = (next, next + line.Entities);
        }
        if (File.Exists(dxf))
        {
            using var f = new FileStream(dxf, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            originalDxf = new byte[f.Length];
            f.ReadExactly(originalDxf);
        }
        saved = Now();
    }

    static double Number(string? s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
        ? v : throw new FormatException("This SVG was not made by DID Line Art.");

    public bool HasDetail => Lines.Any(l => l.Kind is LineKind.Inner or LineKind.Fold);
    public bool HasSelection => Lines.Any(l => l.Selected.Contains(true));
    public bool CanUndo => undo.Count > 0;
    public bool CanRedo => redo.Count > 0;

    public bool Changed => OutlineWidth != saved.OutlineWidth || DetailWidth != saved.DetailWidth
        || Lines.Where((l, i) => !l.Removed.SequenceEqual(saved.Removed[i])).Any();

    State Now() => new(Lines.Select(l => (bool[])l.Removed.Clone()).ToArray(), OutlineWidth, DetailWidth);

    void Remember(string change)
    {
        // Dragging a slider is one step, not one per position.
        if (change != "" && change == lastChange) return;
        lastChange = change;
        undo.Push(Now());
        redo.Clear();
    }

    void Restore(State s)
    {
        for (var i = 0; i < Lines.Count; i++) Lines[i].Removed = (bool[])s.Removed[i].Clone();
        (OutlineWidth, DetailWidth, lastChange) = (s.OutlineWidth, s.DetailWidth, "");
        ClearSelection();
    }

    public void Undo()
    {
        if (!undo.TryPop(out var s)) return;
        redo.Push(Now());
        Restore(s);
    }

    public void Redo()
    {
        if (!redo.TryPop(out var s)) return;
        undo.Push(Now());
        Restore(s);
    }

    public void SetWidths(double outline, double detail)
    {
        if (outline == OutlineWidth && detail == DetailWidth) return;
        Remember(outline != OutlineWidth ? "outline" : "detail");
        (OutlineWidth, DetailWidth) = (outline, detail);
    }

    public void ClearSelection()
    {
        foreach (var l in Lines) Array.Clear(l.Selected);
    }

    public void DeleteSelected()
    {
        if (!HasSelection) return;
        Remember("");
        foreach (var l in Lines)
            for (var i = 0; i < l.Removed.Length; i++) l.Removed[i] |= l.Selected[i];
        ClearSelection();
    }

    /// <summary>Line closest to p, or null when none is within reach.</summary>
    public Line? Pick(Point p, double reach, bool skipOutline)
    {
        Line? found = null;
        var best = reach * reach;
        foreach (var l in Lines)
        {
            if (skipOutline && l.Kind == LineKind.Outline) continue;
            for (var i = 0; i < l.Samples.Length; i++)
            {
                if (l.Removed[i]) continue;
                var d = l.Area?.FillContains(p) == true ? 0 : l.Samples[i].Min(q => (q - p).LengthSquared);
                if (d < best || d == 0) (best, found) = (d, l);
            }
        }
        return found;
    }

    public static void Select(Line line, bool on)
    {
        for (var i = 0; i < line.Selected.Length; i++) line.Selected[i] = on && !line.Removed[i];
    }

    public void SelectInside(Rect area, bool skipOutline)
    {
        foreach (var l in Lines)
            if (!l.Gone && !(skipOutline && l.Kind == LineKind.Outline) && !l.Samples.Where((s, i) => !l.Removed[i]).Any(s => s.Any(p => !area.Contains(p))))
                Select(l, true);
    }

    /// <summary>Everything a round brush touches while it moves from a to b.</summary>
    public void Brush(Point a, Point b, double radius, bool on, bool skipOutline)
    {
        var way = b - a;
        var length = way.LengthSquared;
        var around = new Rect(a, b);
        around.Inflate(radius, radius);
        bool Touches(Point p)
        {
            if (!around.Contains(p)) return false;
            var t = length == 0 ? 0 : Math.Clamp((p - a) * way / length, 0, 1);
            return (p - (a + way * t)).LengthSquared <= radius * radius;
        }
        foreach (var l in Lines)
        {
            if (skipOutline && l.Kind == LineKind.Outline) continue;
            for (var i = 0; i < l.Samples.Length; i++)
                if (!l.Removed[i] && l.Selected[i] != on && (l.Samples[i].Any(Touches) || l.Area?.FillContains(b) == true)) l.Selected[i] = on;
        }
    }

    /// <summary>A contour loses its white area only when its whole line is deleted.</summary>
    public string FillData() => string.Concat(fills.Where((_, i) => Lines.Any(l => l.Fill == i && !l.Gone)));

    /// <summary>Whole lines first, then the remains of cut ones. The DXF keeps the same order.</summary>
    public IEnumerable<string> StrokeData(LineKind kind)
    {
        var lines = Lines.Where(l => l.Kind == kind).ToList();
        return lines.Where(l => l.Whole).Select(l => l.Data).Concat(Cut(lines).Select(r => SvgPath.Text(r)));
    }

    static IEnumerable<List<Point[]>> Cut(IEnumerable<Line> lines) => lines.Where(l => !l.Whole).SelectMany(l => l.Runs(i => !l.Removed[i]));

    public IEnumerable<string> AreaData(LineKind kind)
    {
        var factor = kind == LineKind.Fold ? DetailWidth / firstDetail : 1;
        return Lines.Where(l => l.Kind == kind && l.Whole).Select(l => factor == 1 ? l.Data : SvgPath.Text(SvgPath.Thicken(l.Curves, factor), true));
    }

    string Svg()
    {
        static string N(double v) => v.ToString("0.#####", CultureInfo.InvariantCulture);
        var b = new List<string> { $"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 {N(Size.Width)} {N(Size.Height)}\">" };
        var outline = Lines.Where(l => l.Kind == LineKind.Outline).ToList();
        var stroke = $"stroke=\"#000\" stroke-width=\"{N(OutlineWidth)}\" stroke-linejoin=\"round\"";
        var lines = string.Concat(StrokeData(LineKind.Outline));
        b.Add("<g id=\"outline\">" + (outline.All(l => (l.Whole || l.Gone) && l.Closed)
            ? $"<path fill=\"#fff\" fill-rule=\"evenodd\" {stroke} d=\"{lines}\"/>"
            : $"<path fill=\"#fff\" fill-rule=\"evenodd\" d=\"{FillData()}\"/><path fill=\"none\" stroke-linecap=\"round\" {stroke} d=\"{lines}\"/>") + "</g>");
        void Group(string open, IEnumerable<string> paths)
        {
            var p = paths.ToList();
            if (p.Count > 0) b.AddRange([$"<g {open}>", .. p.Select(d => $"<path d=\"{d}\"/>"), "</g>"]);
        }
        Group($"id=\"inner-lines\" fill=\"none\" stroke=\"#000\" stroke-width=\"{N(DetailWidth)}\" stroke-linecap=\"round\" stroke-linejoin=\"round\"", StrokeData(LineKind.Inner));
        Group("id=\"folds\" fill=\"#000\"", AreaData(LineKind.Fold));
        Group("id=\"text\" fill=\"#000\" fill-rule=\"evenodd\"", AreaData(LineKind.Text));
        b.Add("</svg>");
        return string.Join("\n", b);
    }

    string DxfJob(string source, string target)
    {
        List<object> Layer(LineKind kind)
        {
            var lines = Lines.Where(l => l.Kind == kind).ToList();
            var whole = lines.Where(l => l.Whole).SelectMany(l => Enumerable.Range(l.Entity, l.Entities)).Cast<object>();
            var cut = kind is LineKind.Outline or LineKind.Inner ? Cut(lines) : [];
            return [.. whole, .. cut.Select(r => new { points = r.Take(1).Select(c => c[0]).Concat(r.SelectMany(c => c.Skip(1))).Select(p => new[] { p.X, p.Y }) })];
        }
        double outline = OutlineWidth / firstOutline, detail = DetailWidth / firstDetail;
        return JsonSerializer.Serialize(new
        {
            source, target, height = Size.Height,
            layers = new Dictionary<string, List<object>>
            {
                ["OUTLINE"] = Layer(LineKind.Outline), ["INNER_LINES"] = Layer(LineKind.Inner), ["FOLDS"] = Layer(LineKind.Fold), ["TEXT"] = Layer(LineKind.Text),
            },
            widths = new Dictionary<string, double> { ["OUTLINE"] = outline, ["INNER_LINES"] = detail, ["FOLDS"] = detail },
        });
    }

    /// <summary>Replaces the SVG and the DXF. Returns false when there was no DXF to update.</summary>
    public async Task<bool> Save()
    {
        var state = Now();
        string text = Svg(), newSvg = svg + ".tmp", oldDxf = Path.GetTempFileName(), newDxf = dxf + ".tmp";
        try
        {
            if (originalDxf is not null)
            {
                await File.WriteAllBytesAsync(oldDxf, originalDxf);
                await Engine.Run("edit_dxf.py", DxfJob(oldDxf, newDxf));
            }
            await File.WriteAllTextAsync(newSvg, text);
            if (originalDxf is not null) File.Move(newDxf, dxf, true);
            File.Move(newSvg, svg, true);
        }
        finally
        {
            foreach (var f in new[] { oldDxf, newDxf, newSvg }) File.Delete(f);
        }
        saved = state;
        return originalDxf is not null;
    }
}
