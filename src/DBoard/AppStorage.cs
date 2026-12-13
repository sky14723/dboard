using System.Text.Json.Nodes;
using Microsoft.Win32;

namespace DBoard;

/// <summary>
/// Where DBoard keeps its settings and files. Installed: the registry (HKCU\Software\DBoard) and %LOCALAPPDATA%\DBoard.
/// Portable (a file named "DBoard.portable" beside DBoard.exe, as in the portable zip): everything in a "Data" folder
/// beside the exe and settings in Data\settings.json, so the folder can go on a USB stick and leave nothing behind.
/// </summary>
internal static class AppStorage
{
    public const string PortableMarker = "DBoard.portable";

    public static readonly bool Portable = File.Exists(Path.Combine(AppContext.BaseDirectory, PortableMarker));

    public static readonly string DataFolder = Portable
        ? Path.Combine(AppContext.BaseDirectory, "Data")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DBoard");

    private static string SettingsFile => Path.Combine(DataFolder, "settings.json");

    /// <summary>Like Registry.CurrentUser.OpenSubKey: null when there is nothing kept there yet.</summary>
    public static SettingsKey? OpenSubKey(string path, bool writable = false)
    {
        if (!Portable)
        {
            var key = Registry.CurrentUser.OpenSubKey(path, writable);
            return key is null ? null : new SettingsKey(key);
        }
        lock (Gate)
        {
            var section = Load()[path] as JsonObject;
            return section is null ? null : new SettingsKey(path, (JsonObject)section.DeepClone());
        }
    }

    /// <summary>Like Registry.CurrentUser.CreateSubKey.</summary>
    public static SettingsKey CreateSubKey(string path)
    {
        if (!Portable) return new SettingsKey(Registry.CurrentUser.CreateSubKey(path));
        lock (Gate)
            return new SettingsKey(path, Load()[path] is JsonObject section ? (JsonObject)section.DeepClone() : []);
    }

    private static readonly object Gate = new();

    private static JsonObject Load()
    {
        try
        {
            if (File.Exists(SettingsFile) && JsonNode.Parse(File.ReadAllText(SettingsFile)) is JsonObject all) return all;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }
        return [];
    }

    /// <summary>Writes the changed values of one section into the file as it is now (board windows run as processes of
    /// their own and write too), under a lock shared by every DBoard process.</summary>
    internal static void Commit(string path, Dictionary<string, JsonNode?> changes)
    {
        if (changes.Count == 0) return;
        using var mutex = new Mutex(false, @"Local\DBoardPortableSettings");
        bool owned = false;
        try
        {
            try { owned = mutex.WaitOne(3000); } catch (AbandonedMutexException) { owned = true; }
            lock (Gate)
            {
                var all = Load();
                if (all[path] is not JsonObject section) all[path] = section = [];
                foreach (var (name, value) in changes)
                {
                    if (value is null) section.Remove(name);
                    else section[name] = value.DeepClone();
                }
                Directory.CreateDirectory(DataFolder);
                string temp = SettingsFile + ".tmp";
                File.WriteAllText(temp, all.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
                File.Move(temp, SettingsFile, true);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        finally { if (owned) mutex.ReleaseMutex(); }
    }
}

/// <summary>A settings key: the registry's, or a section of the portable settings file (int, string and string list values).</summary>
internal sealed class SettingsKey : IDisposable
{
    private readonly RegistryKey? registry;
    private readonly string path = "";
    private readonly JsonObject? section;
    private readonly Dictionary<string, JsonNode?> changes = [];

    public SettingsKey(RegistryKey key) => registry = key;

    public SettingsKey(string path, JsonObject section)
    {
        this.path = path;
        this.section = section;
    }

    public object? GetValue(string name)
    {
        if (registry is not null) return registry.GetValue(name);
        if (section?[name] is not JsonObject value) return null;
        if (value["i"] is JsonValue i && i.TryGetValue(out int number)) return number;
        if (value["s"] is JsonValue s && s.TryGetValue(out string? text)) return text;
        if (value["m"] is JsonArray m) return m.Select(x => x?.GetValue<string>() ?? "").ToArray();
        return null;
    }

    public void SetValue(string name, object value, RegistryValueKind kind = RegistryValueKind.Unknown)
    {
        if (registry is not null)
        {
            if (kind == RegistryValueKind.Unknown) registry.SetValue(name, value);
            else registry.SetValue(name, value, kind);
            return;
        }
        JsonObject node = value switch
        {
            int number => new JsonObject { ["i"] = number },
            string[] lines => new JsonObject { ["m"] = new JsonArray(lines.Select(l => (JsonNode?)JsonValue.Create(l)).ToArray()) },
            _ => new JsonObject { ["s"] = value.ToString() },
        };
        section![name] = node;
        changes[name] = node;
    }

    public void DeleteValue(string name, bool throwOnMissingValue = true)
    {
        if (registry is not null) { registry.DeleteValue(name, throwOnMissingValue); return; }
        section!.Remove(name);
        changes[name] = null;
    }

    public void Dispose()
    {
        if (registry is not null) registry.Dispose();
        else AppStorage.Commit(path, changes);
    }
}
