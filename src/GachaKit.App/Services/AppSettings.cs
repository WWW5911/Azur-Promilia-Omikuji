using System.Text.Json;
using GachaKit.Rewards;
using GachaKit.Storage;

namespace GachaKit.App.Services;

/// <summary>Display preferences, kept with the user's data so they travel with the folder.</summary>
public sealed class AppSettings
{
    private const string FileName = "settings.json";

    /// <summary>The language reward names are shown in.</summary>
    public string DisplayLanguage { get; set; } = Languages.Chinese;

    /// <summary>The interface language, or null to follow Windows.</summary>
    public string? UiLanguage { get; set; }

    /// <summary>Packet logs keep every UDP packet, not only recognized history traffic. For decoder development.</summary>
    public bool RecordAllUdp { get; set; }

    public static AppSettings Load(string folder)
    {
        try
        {
            return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(Path.Combine(folder, FileName))) ?? new AppSettings();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            // Missing or damaged preferences are not worth interrupting anyone for.
            return new AppSettings();
        }
    }

    public void Save(string folder)
    {
        Directory.CreateDirectory(folder);
        AtomicFile.WriteAllText(Path.Combine(folder, FileName), JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}
