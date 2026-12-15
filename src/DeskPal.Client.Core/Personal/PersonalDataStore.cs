using System.Text.Json;
using DeskPal.Shared;

namespace DeskPal.Client.Core.Personal;

/// <summary>This computer's copy of each account's personal data, one file per account.</summary>
public sealed class PersonalDataStore(string directory)
{
    private readonly Lock _lock = new();

    /// <returns>null when this account has nothing saved here yet.</returns>
    public PersonalData? Load(Guid userId)
    {
        lock (_lock)
        {
            var path = PathOf(userId);
            try
            {
                return File.Exists(path) && JsonSerializer.Deserialize<PersonalData>(File.ReadAllText(path), DeskPalJson.Options) is { } data
                    ? data.Sanitize()
                    : null;
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }

    public void Save(Guid userId, PersonalData data)
    {
        lock (_lock)
        {
            Directory.CreateDirectory(directory);
            var path = PathOf(userId);
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(data, DeskPalJson.Options));
            File.Move(temp, path, overwrite: true);
        }
    }

    /// <summary>
    /// Keys (<see cref="PersonalData.Key(UserRuleDto)"/>) of the changes made while account sync was on but the server
    /// could not be reached, waiting to be uploaded. Empty when nothing waits.
    /// </summary>
    public IReadOnlyList<string> LoadPending(Guid userId)
    {
        lock (_lock)
        {
            var path = PendingPathOf(userId);
            try
            {
                return File.Exists(path) ? JsonSerializer.Deserialize<List<string>>(File.ReadAllText(path), DeskPalJson.Options)?.Where(k => k is not null).Distinct().ToList() ?? [] : [];
            }
            catch (JsonException)
            {
                return [];
            }
        }
    }

    public void SavePending(Guid userId, IReadOnlyCollection<string> keys)
    {
        lock (_lock)
        {
            var path = PendingPathOf(userId);
            if (keys.Count == 0)
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }

                return;
            }

            Directory.CreateDirectory(directory);
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(keys, DeskPalJson.Options));
            File.Move(temp, path, overwrite: true);
        }
    }

    private string PathOf(Guid userId) => Path.Combine(directory, $"{userId:N}.json");

    private string PendingPathOf(Guid userId) => Path.Combine(directory, $"{userId:N}.pending.json");
}