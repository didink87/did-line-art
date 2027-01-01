using System.IO;
using System.Text.Json;

namespace LineArt;

public sealed class Settings
{
    static readonly string FileName = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DID Line Art", "settings.json");

    public string Style { get; set; } = "detail";

    /// <summary>Keep text, traced from the photo.</summary>
    public bool Text { get; set; }

    /// <summary>null means a "vector" subfolder next to the photo.</summary>
    public string? Output { get; set; }

    public static Settings Load()
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FileName)) ?? new(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FileName)!);
            File.WriteAllText(FileName, JsonSerializer.Serialize(this));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
