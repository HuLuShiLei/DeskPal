using DeskPal.Shared.Api;

namespace DeskPal.Server.Features.Rules;

public sealed class BuiltinRuleCache
{
    private BuiltinRulesResponse? _snapshot;

    public void Initialize(BuiltinRulesResponse snapshot) => _snapshot = snapshot;

    public BuiltinRulesResponse Get(int? version)
    {
        var snapshot = _snapshot ?? throw new InvalidOperationException("Builtin rules have not been loaded.");
        return version == snapshot.Version ? new BuiltinRulesResponse(snapshot.Version, null) : snapshot;
    }
}
