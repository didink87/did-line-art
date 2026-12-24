using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;

namespace LineArt;

static class Preview
{
    public static ImageSource? FromPhoto(string path)
    {
        try
        {
            var b = new BitmapImage();
            b.BeginInit();
            b.CacheOption = BitmapCacheOption.OnLoad;
            b.DecodePixelHeight = 900;
            b.UriSource = new(path);
            b.EndInit();
            b.Freeze();
            return b;
        }
        catch (Exception e) when (e is IOException or NotSupportedException or UnauthorizedAccessException or ArgumentException or UriFormatException)
        {
            return null;
        }
    }

    /// <summary>Only for SVG files written by this engine: plain paths, styled on the path or on its parent group.</summary>
    public static ImageSource FromSvg(string svg)
    {
        var root = XDocument.Load(svg).Root!;
        var box = root.Attribute("viewBox")!.Value.Split(' ').Select(v => double.Parse(v, CultureInfo.InvariantCulture)).ToArray();
        var drawing = new DrawingGroup();
        drawing.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, box[2], box[3]))));
        foreach (var path in root.Descendants().Where(e => e.Name.LocalName == "path"))
        {
            string? Attribute(string name) => (path.Attribute(name) ?? path.Parent!.Attribute(name))?.Value;
            var fill = Attribute("fill") switch { "none" => null, "#fff" => Brushes.White, _ => Brushes.Black };
            var width = double.Parse(Attribute("stroke-width") ?? "0", CultureInfo.InvariantCulture);
            var pen = width > 0 ? new Pen(Brushes.Black, width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round } : null;
            var rule = Attribute("fill-rule") == "evenodd" ? "F0" : "F1";
            drawing.Children.Add(new GeometryDrawing(fill, pen, Geometry.Parse(rule + path.Attribute("d")!.Value)));
        }
        var image = new DrawingImage(drawing);
        image.Freeze();
        return image;
    }
}
