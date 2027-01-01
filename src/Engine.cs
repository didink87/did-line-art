using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace LineArt;

public sealed record Report(int Id, int? Percent, string? Stage, string? Svg, int? Lines, int? Match, string? Error);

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
        process = new Process { StartInfo = Python("service.py") };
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

    static ProcessStartInfo Python(string script)
    {
        var info = new ProcessStartInfo(Path.Combine(Folder, @".venv\Scripts\python.exe"), script)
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
        return info;
    }

    /// <summary>Runs a short script with one job on stdin. Throws IOException with the script's message when it fails.</summary>
    public static async Task Run(string script, string job)
    {
        using var p = Process.Start(Python(script))!;
        var error = p.StandardError.ReadToEndAsync();
        await p.StandardInput.WriteAsync(job);
        p.StandardInput.Close();
        await p.WaitForExitAsync();
        if (p.ExitCode != 0) throw new IOException((await error).Trim());
    }

    public void Send(Photo photo, string style, bool text, string? output)
    {
        try
        {
            process.StandardInput.WriteLine(JsonSerializer.Serialize(new { id = photo.Id, photo = photo.FilePath, style, text, output }));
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
