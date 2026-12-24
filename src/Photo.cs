using System.ComponentModel;
using System.Globalization;
using System.IO;

namespace LineArt;

public enum Status { Waiting, Running, Done, Failed, Cancelled }

public sealed class Photo(int id, string path) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public int Id { get; } = id;
    public string FilePath { get; } = path;
    public string Name { get; } = Path.GetFileName(path);
    public Status Status { get; private set; }
    public int Percent { get; private set; }
    public string Note { get; private set; } = "Waiting";
    public string? Svg { get; private set; }
    public bool Finished => Status is Status.Done or Status.Failed or Status.Cancelled;

    public void Advance(int percent, string stage) => Set(Status.Running, percent, stage);

    public void Complete(string svg, int lines)
    {
        Svg = svg;
        Set(Status.Done, 100, string.Create(CultureInfo.InvariantCulture, $"{lines:N0} {(lines == 1 ? "line" : "lines")}, SVG and DXF"));
    }

    public void Fail(string reason) => Set(Status.Failed, Percent, reason);

    public void Cancel() => Set(Status.Cancelled, Percent, "Cancelled");

    void Set(Status status, int percent, string note)
    {
        (Status, Percent, Note) = (status, percent, note);
        PropertyChanged?.Invoke(this, new(null));
    }
}
