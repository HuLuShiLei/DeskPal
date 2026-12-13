using System.Text.Json;
using DeskPal.Shared;
using DeskPal.Shared.Api;

namespace DeskPal.Client.Services;

/// <summary>Local copy of the builtin rule library so classification works before the server answers.</summary>
public sealed class BuiltinRuleCache(string? directory = null)
{
    private readonly Lock _lock = new();
    private readonly string _path = Path.Combine(directory ?? SettingsStore.Directory, "builtin-rules.json");
    private RuleSetDto? _cached;

    public RuleSetDto Load()
    {
        lock (_lock)
        {
            return _cached ??= Read();
        }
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