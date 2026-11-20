using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core;
using AutoGameAssistant.Core.Config;

namespace AutoGameAssistant.Tests;

// 提名直接产出首版IR时的元信息与标识校验
public class NominationOutputTests
{
    [Fact]
    public void ApplyGameMeta_SetsIdNameNamespace()
    {
        GameConfig config = new();

        Bootstrap.ApplyGameMeta(config, "asphalt");

        Assert.Equal("urn:autogame:game:asphalt", config.Meta.GameId);
        Assert.Equal("asphalt", config.Meta.GameName);
        Assert.Equal(["urn:autogame:generic", "urn:autogame:game:asphalt"], config.Meta.Namespace);
    }

    [Theory]
    [InlineData("asphalt", true)]
    [InlineData("tut_01", true)]
    [InlineData("a-b", true)]
    [InlineData("Asphalt", false)]
    [InlineData("-bad", false)]
    [InlineData("", false)]
    [InlineData("有中文", false)]
    public void IsValidSlug_MatchesInitRules(string slug, bool expected)
    {
        Assert.Equal(expected, ConfigInitializer.IsValidSlug(slug));
    }
}
