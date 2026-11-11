using AutoGameAssistant.Contracts;

namespace AutoGameAssistant.Core.Config;

// 把验证态统计成build清单，裁剪本身在IrCompiler完成
public static class ConfigCompiler
{
    public static BuildManifest Compile(GameConfig config, string contentHash, string compileTimeUtc)
    {
        int verifiedElements = config.SemanticTable.Count(x => x.Status == ExperienceStatus.Verified);
        int verifiedLoops = config.Loop.Count(x => x.Status == ExperienceStatus.Verified);
        int verifiedExperiences = config.Experience.Count(x => x.Status == ExperienceStatus.Verified);

        int excluded = config.SemanticTable.Count(x => x.Status != ExperienceStatus.Verified)
            + config.Loop.Count(x => x.Status != ExperienceStatus.Verified)
            + config.Experience.Count(x => x.Status != ExperienceStatus.Verified);

        return new BuildManifest
        {
            SchemaVersion = ConfigValidator.CurrentSchemaVersion,
            GameId = config.Meta.GameId,
            ContentHash = contentHash,
            ParentHash = "",
            VerifiedElements = verifiedElements,
            VerifiedLoops = verifiedLoops,
            VerifiedExperiences = verifiedExperiences,
            ExcludedHypotheses = excluded,
            CompileTimeUtc = compileTimeUtc
        };
    }
}
