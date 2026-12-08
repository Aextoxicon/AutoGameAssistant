using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core;
using AutoGameAssistant.Core.Config;

namespace AutoGameAssistant.Tests;

// --init的生成，模板查找与参数解析测试
public class ConfigInitializerTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "aga-init-" + Guid.NewGuid().ToString("N"));

    private string TemplatePath => Path.Combine(_root, "config", ConfigInitializer.ExampleName);
    private string SupersetPath => Path.Combine(_root, "config", ConfigInitializer.TemplateName);

    public ConfigInitializerTests()
    {
        string configDir = Path.Combine(_root, "config");
        Directory.CreateDirectory(configDir);
        File.Copy(FindRepoTemplate(ConfigInitializer.ExampleName), TemplatePath);
        File.Copy(FindRepoTemplate(ConfigInitializer.TemplateName), SupersetPath);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static string FindRepoTemplate(string name)
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "config", name);
            if (File.Exists(candidate)) { return candidate; }
            dir = dir.Parent;
        }

        throw new FileNotFoundException($"找不到 {name}");
    }

    [Fact]
    public void Run_GeneratesLoadableAndValidConfig()
    {
        InitResult result = ConfigInitializer.Run(TemplatePath, "asphalt", "狂野飙车", false);

        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.Equal(Path.Combine(_root, "config", "asphalt", "game.json"), result.Path);
        LoadResult load = ConfigLoader.Load(result.Path);
        Assert.True(load.Success, string.Join("; ", load.Errors));
        Assert.Empty(ConfigValidator.Validate(load.Config!));
    }

    [Fact]
    public void Run_RewritesMetaAndNamespace()
    {
        InitResult result = ConfigInitializer.Run(TemplatePath, "asphalt", "狂野飙车", false);

        GameConfig config = ConfigLoader.Load(result.Path).Config!;
        Assert.Equal("urn:autogame:game:asphalt", config.Meta.GameId);
        Assert.Equal("狂野飙车", config.Meta.GameName);
        Assert.Contains("urn:autogame:generic", config.Meta.Namespace);
        Assert.Contains(config.Meta.GameId, config.Meta.Namespace);
    }

    [Fact]
    public void Run_ResetsAllVerificationState()
    {
        InitResult result = ConfigInitializer.Run(TemplatePath, "asphalt", null, false);

        GameConfig config = ConfigLoader.Load(result.Path).Config!;
        Assert.All(config.SemanticTable, x =>
        {
            Assert.Equal(ExperienceStatus.Hypothesis, x.Status);
            Assert.Equal(0, x.PassCount);
            Assert.Equal(0, x.FailCount);
        });
        Assert.All(config.Loop, x => Assert.Equal(ExperienceStatus.Hypothesis, x.Status));
        Assert.All(config.Experience, x =>
        {
            Assert.Equal(ExperienceStatus.Hypothesis, x.Status);
            Assert.Equal(0, x.PassCount);
            Assert.Equal("", x.ContentHash);
            Assert.Empty(x.EvidenceRefs);
        });
        Assert.Empty(config.Provenance.Fixtures);
        Assert.Empty(config.Provenance.GoldenRefs);
        Assert.Equal("pending", config.Provenance.ReviewGate);
    }

    [Fact]
    public void Run_UsesSlugAsNameWhenDisplayNameMissing()
    {
        InitResult result = ConfigInitializer.Run(TemplatePath, "asphalt", null, false);

        Assert.Equal("asphalt", ConfigLoader.Load(result.Path).Config!.Meta.GameName);
    }

    [Fact]
    public void Run_RefusesOverwriteUnlessForced()
    {
        Assert.True(ConfigInitializer.Run(TemplatePath, "asphalt", null, false).Success);
        InitResult blocked = ConfigInitializer.Run(TemplatePath, "asphalt", null, false);
        Assert.False(blocked.Success);
        Assert.Contains(blocked.Errors, x => x.Contains("--force"));

        InitResult forced = ConfigInitializer.Run(TemplatePath, "asphalt", "新名字", true);
        Assert.True(forced.Success, string.Join("; ", forced.Errors));
        Assert.Equal("新名字", ConfigLoader.Load(forced.Path).Config!.Meta.GameName);
    }

    [Theory]
    [InlineData("")]
    [InlineData("../escape")]
    [InlineData("Asphalt")]
    [InlineData("-bad")]
    [InlineData("a b")]
    public void Run_RejectsInvalidSlug(string slug)
    {
        InitResult result = ConfigInitializer.Run(TemplatePath, slug, null, false);

        Assert.False(result.Success);
        Assert.NotEmpty(result.Errors);
        Assert.False(File.Exists(Path.Combine(_root, "config", slug, "game.json")));
    }

    [Fact]
    public void FindTemplate_WalksUpFromNestedDirectory()
    {
        string nested = Path.Combine(_root, "bin", "x64", "publish");
        Directory.CreateDirectory(nested);

        Assert.Equal(SupersetPath, ConfigInitializer.FindTemplate(nested));
        Assert.Equal(TemplatePath, ConfigInitializer.FindTemplate(nested, ConfigInitializer.ExampleName));
    }

    [Fact]
    public void ListTemplates_ReturnsSortedJsonNames()
    {
        IReadOnlyList<string> names = ConfigInitializer.ListTemplates(_root);

        Assert.Equal([ConfigInitializer.ExampleName, ConfigInitializer.TemplateName], names);
    }

    [Fact]
    public void ListTemplates_NoConfigDirReturnsEmpty()
    {
        string bare = Path.Combine(Path.GetTempPath(), "aga-bare-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(bare);
        try
        {
            Assert.Empty(ConfigInitializer.ListTemplates(bare));
        }
        finally
        {
            Directory.Delete(bare);
        }
    }

    [Fact]
    public void Run_FromSkeletonTemplate_ProducesEmptyCandidatePool()
    {
        InitResult skeleton = ConfigInitializer.Run(SupersetPath, "skeleton", null, false);
        InitResult sample = ConfigInitializer.Run(TemplatePath, "sample", null, false);

        Assert.True(skeleton.Success, string.Join("; ", skeleton.Errors));
        Assert.True(sample.Success, string.Join("; ", sample.Errors));
        GameConfig skeletonConfig = ConfigLoader.Load(skeleton.Path).Config!;
        GameConfig sampleConfig = ConfigLoader.Load(sample.Path).Config!;
        Assert.Empty(skeletonConfig.SemanticTable);
        Assert.Empty(skeletonConfig.CoordinateTable.Rois);
        Assert.Empty(skeletonConfig.CoordinateTable.Sentinels);
        Assert.Empty(skeletonConfig.Loop);
        Assert.NotEmpty(sampleConfig.SemanticTable);
        Assert.Empty(ConfigValidator.Validate(skeletonConfig));
        Assert.Empty(ConfigValidator.Validate(sampleConfig));
    }

    [Fact]
    public void Parse_ReadsInitOptions()
    {
        CliOptions options = Cli.Parse(["--init", "asphalt", "--name", "狂野飙车", "--force"]);

        Assert.Equal("asphalt", options.InitGame);
        Assert.Equal("狂野飙车", options.GameName);
        Assert.True(options.Force);
    }
}
