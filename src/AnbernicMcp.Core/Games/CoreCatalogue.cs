using System.Text.Json;

namespace AnbernicMcp.Games;

public sealed record BiosFile(string File, string? Md5);

public sealed record SystemInfo(
    string Name, IReadOnlyList<string> Aliases, IReadOnlyList<BiosFile> Bios, string? DefaultCore, bool DefaultNeedsBios);

/// <summary>The systems the handheld knows, from its core.json.</summary>
public sealed class CoreCatalogue
{
    private CoreCatalogue(IReadOnlyCollection<SystemInfo> systems) => Systems = systems;

    public IReadOnlyCollection<SystemInfo> Systems { get; }

    public static CoreCatalogue Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var systems = new List<SystemInfo>();
        foreach (var entry in document.RootElement.EnumerateObject())
        {
            if (entry.Value.ValueKind != JsonValueKind.Object) continue;
            var system = entry.Value;

            var aliases = new List<string>(Strings(system, "friendly"));
            aliases.AddRange(new[] { Text(system, "name"), Text(system, "catalogue") }
                .OfType<string>().Where(name => name != entry.Name));

            var bios = new List<BiosFile>();
            if (system.TryGetProperty("bios", out var files) && files.ValueKind == JsonValueKind.Array)
                bios.AddRange(files.EnumerateArray()
                    .Where(file => Text(file, "file") is { Length: > 0 })
                    .Select(file => new BiosFile(Text(file, "file")!, Text(file, "hash") is { Length: > 0 } hash ? hash : null)));

            var core = Text(system, "default");
            var needsBios = core is not null
                && system.TryGetProperty("libretro", out var libretro)
                && libretro.TryGetProperty(core, out var settings)
                && settings.TryGetProperty("bios_required", out var required)
                && required.ValueKind == JsonValueKind.Number && required.GetInt32() == 1;

            systems.Add(new SystemInfo(entry.Name, aliases, bios, core, needsBios));
        }

        return new CoreCatalogue(systems);
    }

    public SystemInfo? Find(string nameOrAlias)
    {
        var wanted = FolderNames.Normalize(nameOrAlias);
        return Systems.FirstOrDefault(system => FolderNames.Normalize(system.Name) == wanted)
            ?? Systems.FirstOrDefault(system => system.Aliases.Any(alias => FolderNames.Normalize(alias) == wanted));
    }

    private static string? Text(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value)
        && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static IEnumerable<string> Strings(JsonElement element, string property) =>
        element.TryGetProperty(property, out var array) && array.ValueKind == JsonValueKind.Array
            ? array.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!)
            : [];
}

/// <summary>Which system each ROM folder belongs to.</summary>
public sealed class AssignMap
{
    private readonly Dictionary<string, string> _systems;

    private AssignMap(Dictionary<string, string> systems) => _systems = systems;

    public static AssignMap Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var systems = new Dictionary<string, string>();
        foreach (var entry in document.RootElement.EnumerateObject())
            if (entry.Value.ValueKind == JsonValueKind.String)
                systems.TryAdd(FolderNames.Normalize(entry.Name), entry.Value.GetString()!);
        return new AssignMap(systems);
    }

    public static AssignMap From(CoreCatalogue cores)
    {
        var systems = new Dictionary<string, string>();
        foreach (var system in cores.Systems)
            systems.TryAdd(FolderNames.Normalize(system.Name), system.Name);
        foreach (var system in cores.Systems)
            foreach (var alias in system.Aliases)
                systems.TryAdd(FolderNames.Normalize(alias), system.Name);
        return new AssignMap(systems);
    }

    /// <summary>Every folder name that is mapped, as the handheld compares it.</summary>
    public IReadOnlyCollection<string> Folders => _systems.Keys;

    public string? SystemFor(string folderName) => _systems.GetValueOrDefault(FolderNames.Normalize(folderName));
}
