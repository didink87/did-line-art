using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace LineArt;

public sealed record Report(int Id, int? Percent, string? Stage, string? Svg, int? Lines, string? Error);

/// <summary>Python process that works through the queue. It lives only while there are photos, so its RAM is freed afterwards.</summary>
public sealed class Engine
{
    static readonly JsonSerializerOptions CamelCase = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "engine");

    readonly Process process;
    string lastError = "";

    /// <param name="stopped">Called once when the process ends, with the last stderr line.</param>
    public Engine(Action<Report> received, Action<string> stopped)
    {
        var info = new ProcessStartInfo(Path.Combine(Folder, @".venv\Scripts\python.exe"), "service.py")
        {
            WorkingDirectory = Folder,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        info.Environment["PYTHONUTF8"] = "1";
        process = new Process { StartInfo = info };
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is { Length: > 0 }) received(JsonSerializer.Deserialize<Report>(e.Data, CamelCase)!);
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data)) lastError = e.Data.Trim();
        };
        process.Start();
        process.PriorityClass = ProcessPriorityClass.BelowNormal;
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        _ = Task.Run(() =>
        {
            process.WaitForExit();
            stopped(lastError);
        });
    }

    public void Send(Photo photo, string style, string? output)
    {
        try
        {
            process.StandardInput.WriteLine(JsonSerializer.Serialize(new { id = photo.Id, photo = photo.FilePath, style, output }));
            process.StandardInput.Flush();
        }
        catch (IOException) { }  // the process is gone; the stopped callback reports it
    }

    /// <summary>The engine stops when stdin closes, including FLUX while it is using the GPU.</summary>
    public void Close()
    {
        try { process.StandardInput.Close(); }
        catch (IOException) { }
    }
}
