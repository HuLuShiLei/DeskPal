using System.Text.Json;
using DeskPal.Client.Core.Classification;
using DeskPal.Client.Services;
using DeskPal.Shared;
using DeskPal.Shared.Api;
using DeskPal.Shared.Presence;

namespace DeskPal.Tests.Classification;

/// <summary>The builtin rule library built into the client, used before (or without) a server.</summary>
public class BundledRulesTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("deskpal-bundled-").FullName;

    private static readonly RuleSetDto File = JsonSerializer.Deserialize<RuleSetDto>(
        System.IO.File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Features", "Rules", "builtin-rules.json")),
        DeskPalJson.Options)!;

    [Fact]
    public void The_client_carries_the_servers_rule_file()
    {
        var bundled = BuiltinRuleCache.ReadBundled();
        Assert.NotNull(bundled);
        Assert.Equal(File.Version, bundled.Version);
        Assert.Equal(File.Rules.Count, bundled.Rules.Count);
        Assert.NotEmpty(bundled.Folders!);
    }

    [Fact]
    public void A_new_install_without_a_server_recognizes_common_apps()
    {
        var cache = new BuiltinRuleCache(_directory, BuiltinRuleCache.ReadBundled());
        var set = cache.Load();
        var classifier = new LayeredClassifier();
        classifier.SetBuiltin(new RuleSet(set.Rules));
        classifier.SetFolders(set.Folders);

        var result = classifier.Classify(TestData.App("devenv"));
        Assert.Equal(ActivityCategory.Work, result.Category);
        Assert.Equal(RuleLayer.Builtin, result.Layer);
        Assert.Equal(ActivityCategory.Communication, classifier.Classify(TestData.App("wechat")).Category);
    }

    [Theory]
    [InlineData(3, 10, 10)]
    [InlineData(12, 10, 12)]
    [InlineData(10, 10, 10)]
    [InlineData(0, 10, 10)]
    public void The_newer_of_the_saved_and_bundled_library_is_used(int saved, int bundled, int expected)
    {
        var cache = new BuiltinRuleCache(_directory, new RuleSetDto(bundled, [], []));
        if (saved > 0)
        {
            new BuiltinRuleCache(_directory).Save(new RuleSetDto(saved, [], []));
        }

        Assert.Equal(expected, cache.Load().Version);
    }

    [Fact]
    public void Without_a_bundle_the_saved_copy_is_used()
    {
        Assert.Equal(0, new BuiltinRuleCache(_directory).Load().Version);
        var saved = new RuleSetDto(1, []);
        Assert.Same(saved, BuiltinRuleCache.Newer(saved, null));
    }

    [Fact]
    public void Bundled_rules_are_cleaned_up_like_the_server_seeds_them()
    {
        var parsed = BuiltinRuleCache.Parse(new RuleSetDto(
            4,
            [new RuleDto(RuleKind.Process, "Foo.EXE", ActivityCategory.Work), new RuleDto(RuleKind.Process, "foo", ActivityCategory.Game)],
            [new FolderRuleDto("/Games/", ActivityCategory.Game), new FolderRuleDto("\\games\\", ActivityCategory.Game)]))!;

        var rule = Assert.Single(parsed.Rules);
        Assert.Equal(RulePattern.Normalize(RuleKind.Process, "Foo.EXE"), rule.Pattern);
        Assert.Equal(ActivityCategory.Work, rule.Category);
        Assert.Equal("\\Games\\", Assert.Single(parsed.Folders!).Folder);
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);
}
