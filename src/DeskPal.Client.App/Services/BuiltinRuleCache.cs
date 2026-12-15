using System.Text.Json;
using DeskPal.Shared;
using DeskPal.Shared.Api;

namespace DeskPal.Client.Services;

/// <summary>
/// Local copy of the builtin rule library so classification works before the server answers. The client also carries
/// the library it was built with (<see cref="ReadBundled"/>); of the two, the one with the higher version is used, so a
/// new install recognizes common apps without ever reaching a server.
/// </summary>
/// <param name="bundled">The library built into the client; null in tests that only look at the saved copy.</param>
public sealed class BuiltinRuleCache(string? directory = null, RuleSetDto? bundled = null)
{
    /// <summary>Logical name of the embedded copy of <c>src/DeskPal.Server/Features/Rules/builtin-rules.json</c>.</summary>
    public const string ResourceName = "DeskPal.Client.builtin-rules.json";

    private readonly Lock _lock = new();
    private readonly string _path = Path.Combine(directory ?? SettingsStore.Directory, "builtin-rules.json");
    private RuleSetDto? _cached;

    public RuleSetDto Load()
    {
        lock (_lock)
        {
            return _cached ??= Newer(Read(), bundled);
        }
    }

    /// <summary>The saved copy unless the bundled one has a higher version.</summary>
    public static RuleSetDto Newer(RuleSetDto saved, RuleSetDto? bundled) =>
        bundled is not null && bundled.Version > saved.Version ? bundled : saved;

    /// <summary>The library built into the client, written the way the server stores it; null when it cannot be read.</summary>
    public static RuleSetDto? ReadBundled()
    {
        try
        {
            using var stream = typeof(BuiltinRuleCache).Assembly.GetManifestResourceStream(ResourceName);
            return stream is null ? null : Parse(JsonSerializer.Deserialize<RuleSetDto>(stream, DeskPalJson.Options));
        }
        catch (Exception ex) when (ex is JsonException or IOException or FileLoadException or BadImageFormatException)
        {
            return null;
        }
    }

    /// <summary>
    /// Same clean-up as the server's seeder (<c>BuiltinRuleSeeder.SeedAsync</c>): normalized patterns without duplicates,
    /// folders with backslashes.
    /// </summary>
    internal static RuleSetDto? Parse(RuleSetDto? set)
    {
        if (set is null)
        {
            return null;
        }

        var seen = new HashSet<(RuleKind, string)>();
        var rules = new List<RuleDto>();
        foreach (var rule in set.Rules ?? [])
        {
            var pattern = RulePattern.Normalize(rule.Kind, rule.Pattern);
            if (seen.Add((rule.Kind, pattern)))
            {
                rules.Add(rule with { Pattern = pattern, Names = rule.Names is { Count: > 0 } ? rule.Names : null });
            }
        }

        var folders = (set.Folders ?? [])
            .Select(f => f with { Folder = f.Folder.Replace('/', '\\') })
            .Where(f => f.Folder.Length > 0)
            .DistinctBy(f => f.Folder, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new RuleSetDto(set.Version, rules, folders);
    }

    private RuleSetDto Read()
    {
        try
        {
            if (File.Exists(_path))
            {
                return JsonSerializer.Deserialize<RuleSetDto>(File.ReadAllText(_path), DeskPalJson.Options) ?? Empty;
            }
        }
        catch (JsonException)
        {
        }

        return Empty;
    }

    public void Save(RuleSetDto set)
    {
        lock (_lock)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, JsonSerializer.Serialize(set, DeskPalJson.Options));
            _cached = set;
        }
    }

    private static RuleSetDto Empty => new(0, []);
}
