using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.UI.Xaml;
using Wintools.Core;

namespace Wintools;

public sealed class Settings
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    private string _path = "";

    public ElementTheme Theme { get; set; } = ElementTheme.Default;

    /// <summary>The page that was open last.</summary>
    public string Page { get; set; } = "variables";

    public static Settings Load(string folder)
    {
        var path = Path.Combine(folder, "settings.json");
        Settings? settings = null;
        try
        {
            if (File.Exists(path))
                settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path), Options);
        }
        catch (Exception e) when (e is IOException or JsonException)
        {
            // Losing the theme is no reason not to start.
        }
        settings ??= new Settings();
        settings._path = path;
        return settings;
    }

    public void Save()
    {
        try
        {
            SafeFile.Write(_path, JsonSerializer.Serialize(this, Options));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Write(e);
        }
    }
}

internal static class Uninstall
{
    /// <summary>
    /// Removes the settings but keeps what the user turned off. Those variables exist nowhere else, and installing
    /// the app again brings them back.
    /// </summary>
    public static void RemoveUserData()
    {
        if (!Directory.Exists(App.DataFolder))
            return;
        foreach (var file in Directory.EnumerateFiles(App.DataFolder).Where(f => !Path.GetFileName(f).StartsWith("turned-off-")).ToList())
            File.Delete(file);
        if (!Directory.EnumerateFileSystemEntries(App.DataFolder).Any())
            Directory.Delete(App.DataFolder);
    }
}
