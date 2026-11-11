using System.Text.Json;
using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core;
using AutoGameAssistant.Core.Config;
using AutoGameAssistant.Core.Exec.Input;
using AutoGameAssistant.Core.Model;
using AutoGameAssistant.Core.Runtime;
using Handlers = AutoGameAssistant.Core.Handlers;

namespace AutoGameAssistant.Tests;

public class ConfigTests
{
    private static string ConfigPath => FindConfig();

    [Fact]
    public void ExampleConfig_Loads_And_Validates()
    {
        LoadResult load = ConfigLoader.Load(ConfigPath);
        Assert.True(load.Success);
        Assert.NotNull(load.Config);
        Assert.Empty(ConfigValidator.Validate(load.Config));
    }

    [Fact]
    public void NormalForm_RoundTrip_IsByteIdentical()
    {
        LoadResult load = ConfigLoader.Load(ConfigPath);
        GameConfig config = load.Config!;
        Assert.Equal(load.NormalForm, ConfigLoader.Normalize(config));
        Assert.Equal(load.NormalForm, ConfigLoader.Normalize(Clone(config)));
    }

    [Fact]
    public void ContentHash_HasExpectedShape()
    {
        LoadResult load = ConfigLoader.Load(ConfigPath);
        Assert.StartsWith("sha256:", load.ContentHash);
        Assert.Equal(71, load.ContentHash.Length);
    }

    [Fact]
    public void Validator_Rejects_RoiOutOfRange()
    {
        GameConfig config = Clone(Load().Config!);
        config.CoordinateTable.Rois[0].Pct[0] = 1.5;
        Assert.Contains(ConfigValidator.Validate(config), x => x.Contains("pct"));
    }

    [Fact]
    public void Validator_Rejects_BranchWithoutElse()
    {
        GameConfig config = Clone(Load().Config!);
        config.Loop[0].Branches.RemoveAt(1);
        Assert.Contains(ConfigValidator.Validate(config), x => x.Contains("else"));
    }

    [Fact]
    public void Validator_Rejects_UndeclaredVerb()
    {
        GameConfig config = Clone(Load().Config!);
        config.CoordinateTable.KeyMap["fly"] = "F";
        Assert.Contains(ConfigValidator.Validate(config), x => x.Contains("verb"));
    }

    [Fact]
    public void Validator_Rejects_DuplicateKey()
    {
        GameConfig config = Clone(Load().Config!);
        config.CoordinateTable.KeyMap["skill"] = "E";
        Assert.Contains(ConfigValidator.Validate(config), x => x.Contains("冲突"));
    }

    [Fact]
    public void Validator_Rejects_UnknownObservationSource()
    {
        GameConfig config = Clone(Load().Config!);
        config.Action.Atomic.AssertAfter[0] =
            new Predicate { Op = PredicateOp.SignalPresent, Source = "ghost" };
        Assert.Contains(ConfigValidator.Validate(config), x => x.Contains("未定义观测源"));
    }

    [Fact]
    public void Validator_Rejects_OcrContainsOnUnknownRoi()
    {
        GameConfig config = Clone(Load().Config!);
        config.SemanticTable[0] = ReplaceWhen(config.SemanticTable[0],
            new Predicate { Op = PredicateOp.OcrContains, Source = "no_such_roi", Text = "继续" });

        Assert.Contains(ConfigValidator.Validate(config), x => x.Contains("OcrContains"));
    }

    [Fact]
    public void Validator_Rejects_OcrContainsWithoutText()
    {
        GameConfig config = Clone(Load().Config!);
        config.SemanticTable[0] = ReplaceWhen(config.SemanticTable[0],
            new Predicate { Op = PredicateOp.OcrContains, Source = "c3" });

        Assert.Contains(ConfigValidator.Validate(config), x => x.Contains("缺少 text"));
    }

    [Fact]
    public void Validator_Rejects_ElementWhenPointingAtItself()
    {
        GameConfig config = Clone(Load().Config!);
        SemanticElement element = config.SemanticTable[0];
        config.SemanticTable[0] = ReplaceWhen(element,
            new Predicate { Op = PredicateOp.SignalPresent, Source = element.Id });

        Assert.Contains(ConfigValidator.Validate(config), x => x.Contains("自身"));
    }

    [Fact]
    public void Validator_Accepts_OcrContainsOnDeclaredRoi()
    {
        GameConfig config = Clone(Load().Config!);
        config.SemanticTable[0] = ReplaceWhen(config.SemanticTable[0],
            new Predicate { Op = PredicateOp.OcrContains, Source = "c3", Text = "继续" });

        Assert.Empty(ConfigValidator.Validate(config));
    }

    [Fact]
    public void Validator_Rejects_MissingAssertAfter()
    {
        GameConfig config = Clone(Load().Config!);
        config.Action.Atomic.AssertAfter.Clear();
        Assert.Contains(ConfigValidator.Validate(config), x => x.Contains("assert_after"));
    }

    [Fact]
    public void Validator_Rejects_PrematurePromotion()
    {
        GameConfig config = Clone(Load().Config!);
        config.Experience[0] = new ExperienceItem
        {
            Id = "anchor_enemy_hp_bar",
            Kind = "anchor",
            Status = ExperienceStatus.Verified,
            Origin = ConfigOrigin.Human,
            PassCount = 1,
            ContentHash = "sha256:x"
        };
        Assert.Contains(ConfigValidator.Validate(config), x => x.Contains("pass_count"));
    }

    [Fact]
    public void ParseConfig_AllowsUnderscoreMetaFields()
    {
        string json = InjectAfterBrace(File.ReadAllText(ConfigPath),
            "\"_schema_notes\": {\"_readme\": \"ignore\"}, ");

        GameConfig? config = AgaJson.ParseConfig(json);

        Assert.NotNull(config);
        Assert.Null(config!.Extra);
    }

    [Fact]
    public void ParseConfig_RejectsUnknownTopLevelKey()
    {
        string json = InjectAfterBrace(File.ReadAllText(ConfigPath), "\"metas\": {}, ");

        JsonException ex = Assert.Throws<JsonException>(() => AgaJson.ParseConfig(json));
        Assert.Contains("metas", ex.Message);
    }

    [Fact]
    public void ParseConfig_RejectsUnknownNestedKey()
    {
        string json = File.ReadAllText(ConfigPath).Replace("cooldown_ms", "cooldown_typo");

        Assert.Throws<JsonException>(() => AgaJson.ParseConfig(json));
    }

    [Fact]
    public void ParseConfig_MetaFieldsDoNotChangeContentHash()
    {
        string withMeta = InjectAfterBrace(File.ReadAllText(ConfigPath), "\"_schema_notes\": {\"x\": 1}, ");
        string temp = Path.Combine(Path.GetTempPath(), "aga-meta-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(temp, withMeta);
            LoadResult load = ConfigLoader.Load(temp);
            Assert.True(load.Success);
            Assert.Equal(ConfigLoader.Load(ConfigPath).ContentHash, load.ContentHash);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    [Fact]
    public void Validator_Rejects_UnknownErrorCode()
    {
        GameConfig config = Clone(Load().Config!);
        config.FailurePolicy.ErrorCodes = ["capture_lost", "captre_lost"];

        Assert.Contains(ConfigValidator.Validate(config), x => x.Contains("未知错误码"));
    }

    [Fact]
    public void Validator_Rejects_FocusLost()
    {
        GameConfig config = Clone(Load().Config!);
        config.FailurePolicy.ErrorCodes = ["capture_lost", "focus_lost"];

        Assert.Contains(ConfigValidator.Validate(config), x => x.Contains("未知错误码"));
    }

    [Fact]
    public void Validator_Rejects_RetiredPlannedCodes()
    {
        GameConfig config = Clone(Load().Config!);
        config.FailurePolicy.ErrorCodes = ["capture_lost", "window_minimized"];
        Assert.Contains(ConfigValidator.Validate(config), x => x.Contains("未知错误码"));

        config.FailurePolicy.ErrorCodes = ["capture_lost", "roi_out_of_range"];
        Assert.Contains(ConfigValidator.Validate(config), x => x.Contains("未知错误码"));
    }

    [Fact]
    public void FailureCodes_Unbacked_ListsOnlyDeclaredWithoutProducer()
    {
        IReadOnlyList<string> unbacked = FailureCodes.Unbacked(
            ["capture_lost", "ocr_unavailable", "not_foreground", "window_minimized"]);

        Assert.Equal(["window_minimized"], unbacked);
    }

    [Fact]
    public void FailureCodes_ProducersMatchEmittedReasons()
    {
        // 产出码目录必须与产出方声明一致，防止新增reason忘了登记
        Assert.Equal(FailureCodes.CaptureLost, HealthGate.CaptureLost);
        Assert.Equal(FailureCodes.OcrUnavailable, HealthGate.OcrUnavailable);
        Assert.Contains(FailureCodes.EmergencyStop, FailureCodes.Produced);
        Assert.Contains(FailureCodes.Throttled, FailureCodes.Produced);
        Assert.Contains(FailureCodes.FallbackUnavailable, FailureCodes.Produced);
        Assert.Contains(FailureCodes.FallbackExhausted, FailureCodes.Produced);
        Assert.Contains(FailureCodes.CircuitBreak, FailureCodes.Produced);
        // 决策侧停机码必须可声明，否则配置里写不进去
        Assert.Contains(FailureCodes.TableMiss, FailureCodes.Produced);
        Assert.Contains(FailureCodes.MaxTicks, FailureCodes.Produced);
        Assert.Contains(FailureCodes.VerbMissing, FailureCodes.Produced);
        Assert.Contains(FailureCodes.ClickTargetAbsent, FailureCodes.Produced);
        Assert.Contains(FailureCodes.JumpTargetMissing, FailureCodes.Produced);
        Assert.Contains(FailureCodes.SuspendRequested, FailureCodes.Produced);
        Assert.Contains(FailureCodes.ConsecutiveGap, FailureCodes.Produced);
    }

    [Fact]
    public void Compiler_Excludes_AllHypotheses()
    {
        LoadResult load = Load();
        BuildManifest manifest = ConfigCompiler.Compile(
            load.Config!, load.ContentHash, "2026-01-01T00:00:00.0000000Z");
        Assert.Equal(1, manifest.VerifiedElements);
        Assert.Equal(1, manifest.VerifiedLoops);
        Assert.Equal(1, manifest.VerifiedExperiences);
        Assert.Equal(3, manifest.ExcludedHypotheses);
        Assert.NotEmpty(ConfigLoader.Normalize(manifest));
    }

    [Fact]
    public void Catalog_Covers_AllEightRoots()
    {
        string[] roots =
        [
            "meta.", "provenance.", "semantic_table", "coordinate_table.",
            "action.", "loop", "failure_policy.", "experience"
        ];
        foreach (string root in roots)
        {
            Assert.Contains(ConfigCatalog.Items, x => x.Path.StartsWith(root, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Bootstrap_CheckOnly_ReturnsZero()
    {
        Assert.Equal(0, Bootstrap.Run(["--config", ConfigPath, "--check"]));
    }

    [Fact]
    public void Bootstrap_Runs_FakeEpisode_And_ReplayMatches()
    {
        Assert.Equal(0, Bootstrap.Run(["--config", ConfigPath, "--ticks", "6"]));
    }

    [Fact]
    public void TickLoop_Produces_OneTraceEventPerTick()
    {
        LoadResult load = Load();
        var actions = new RecordingActionSink();
        var context = new EpisodeContext
        {
            Config = load.Config!,
            Manifest = ConfigCompiler.Compile(load.Config!, load.ContentHash, ""),
            Frames = new FakeFrameSource(),
            Actions = actions,
            Trace = new NullTraceSink()
        };

        EpisodeResult result = new TickLoop().Run(context, 5);
        Assert.Equal(5, result.Ticks);
        Assert.Equal(5, result.Events.Count);
        Assert.Equal(5, actions.Recorded.Count);
        Assert.False(result.Suspended);
        Assert.All(result.Events, x => Assert.Equal(State.Success, x.Assert));
        Assert.True(TextReplay.Verify(load.Config!, result.Events, actions.Recorded));
    }

    [Fact]
    public void AssertAfter_UnreadableSignal_IsWarn()
    {
        State result = Handlers.Assert.CheckAfter(
            [new Predicate { Op = PredicateOp.SignalPresent, Source = "capture_ok" }],
            [new Observation("capture_ok", "", State.Warn)]);

        Assert.Equal(State.Warn, result);
    }

    [Fact]
    public void AssertAfter_MissingSignal_IsFail()
    {
        // 断言指向本帧根本不存在的信号，属配置或链路错，不能当看不清放过
        State result = Handlers.Assert.CheckAfter(
            [new Predicate { Op = PredicateOp.SignalPresent, Source = "capture_ok" }],
            [new Observation("distance", "10", State.Success)]);

        Assert.Equal(State.Fail, result);
    }

    [Fact]
    public void AssertAfter_EmptyPredicates_IsFail()
    {
        Assert.Equal(State.Fail, Handlers.Assert.CheckAfter([], [new Observation("distance", "1", State.Success)]));
    }

    [Fact]
    public void AssertAfter_NegateKeepsWarnAsWarn()
    {
        // 看不清不能被negate翻成通过，旧实现把Warn当false取反就成了true
        State result = Handlers.Assert.CheckAfter(
            [new Predicate { Op = PredicateOp.SignalPresent, Source = "capture_ok", Negate = true }],
            [new Observation("capture_ok", "", State.Warn)]);

        Assert.Equal(State.Warn, result);
    }

    [Fact]
    public void Decide_UsesBranchDo()
    {
        GameConfig config = Clone(Load().Config!);
        ElseBranch(config).Do = "confirm";

        ActionIntent? intent = Handlers.Evaluate.Decide(
            config, [new Observation("distance", "40", State.Success)])?.Action;

        Assert.NotNull(intent);
        Assert.Equal("confirm", intent.Value.Verb);
        // 非move_vec的动作按原子上限按住，不套摇杆占空比
        Assert.Equal(config.Action.Atomic.MaxMs, intent.Value.HoldMs);
        Assert.Equal(1, intent.Value.Burst);
    }

    [Fact]
    public void Decide_EmptyBranchDo_FallsBackToMoveVec()
    {
        GameConfig config = Clone(Load().Config!);
        ElseBranch(config).Do = "";

        ActionIntent? intent = Handlers.Evaluate.Decide(
            config, [new Observation("distance", "40", State.Success)])?.Action;

        Assert.NotNull(intent);
        Assert.Equal("move_vec", intent.Value.Verb);
        Assert.Equal(config.CoordinateTable.MoveVec.PwmMs, intent.Value.HoldMs);
    }

    [Fact]
    public void Decide_UnknownBranchDo_Suspends()
    {
        GameConfig config = Clone(Load().Config!);
        ElseBranch(config).Do = "no_such_verb";

        Decision? decision = Handlers.Evaluate.Decide(
            config, [new Observation("distance", "40", State.Success)]);

        Assert.Null(decision?.Action);
        Assert.Equal(Decision.Suspend, decision!.Next);
    }

    [Fact]
    public void Validator_RejectsUndeclaredBranchDo()
    {
        GameConfig config = Clone(Load().Config!);
        ElseBranch(config).Do = "no_such_verb";

        Assert.Contains(
            ConfigValidator.Validate(config), x => x.Contains("no_such_verb"));
    }

    [Fact]
    public void Validator_RejectsConditionalBranchWithoutGuard()
    {
        GameConfig config = Clone(Load().Config!);
        config.Loop.First(x => x.Id == "navigate").Branches[0].Guard = null;

        Assert.Contains(ConfigValidator.Validate(config), x => x.Contains("guard"));
    }

    [Fact]
    public void NegativeExpectations_GoldenIsClean()
    {
        Assert.Empty(ConfigValidator.NegativeExpectations(Load().Config!));
    }

    [Fact]
    public void NegativeExpectations_ListsNegateAndAbsentButNotDoubleNegative()
    {
        GameConfig config = Clone(Load().Config!);
        ElseBranch(config).Expect =
        [
            new Predicate { Op = PredicateOp.OcrContains, Source = "bottom_nav", Text = "x", Negate = true },
            new Predicate { Op = PredicateOp.SignalAbsent, Source = "focus" },
            new Predicate { Op = PredicateOp.SignalAbsent, Source = "focus", Negate = true }
        ];

        IReadOnlyList<string> found = ConfigValidator.NegativeExpectations(config);

        // 双重否定按正向处理，只列出前两条
        Assert.Equal(2, found.Count);
        Assert.Contains(found, x => x.Contains("expect[0]"));
        Assert.Contains(found, x => x.Contains("expect[1]"));
        Assert.DoesNotContain(found, x => x.Contains("expect[2]"));
    }

    [Fact]
    public void NegativeExpectations_AcknowledgedKeyIsSkipped()
    {
        GameConfig config = Clone(Load().Config!);
        ElseBranch(config).Expect =
            [new Predicate { Op = PredicateOp.SignalAbsent, Source = "focus" }];
        config.NegativeExpectAcknowledged = ["navigate|else|0"];

        Assert.Empty(ConfigValidator.NegativeExpectations(config));
    }

    [Fact]
    public void NegativeExpectations_KeyDriftRestoresWarning()
    {
        GameConfig config = Clone(Load().Config!);
        ElseBranch(config).Expect =
            [new Predicate { Op = PredicateOp.SignalAbsent, Source = "focus" }];
        config.NegativeExpectAcknowledged = ["navigate|else|99"];

        Assert.Contains(ConfigValidator.NegativeExpectations(config), x => x.Contains("expect[0]"));
    }

    [Fact]
    public void NegativeExpectations_MalformedAcknowledgedThrows()
    {
        string json = InjectAfterBrace(File.ReadAllText(ConfigPath),
            "\"_schema_notes\":{\"_known_negative_expects\":\"not-an-array\"},");

        Assert.Throws<JsonException>(() => AgaJson.ParseConfig(json));
    }

    [Fact]
    public void AcknowledgedMeta_DoesNotChangeContentHash()
    {
        string plain = File.ReadAllText(ConfigPath);
        string withAck = InjectAfterBrace(plain,
            "\"_schema_notes\":{\"_known_negative_expects\":[\"navigate|else|0\"]},");

        GameConfig a = AgaJson.ParseConfig(plain)!;
        GameConfig b = AgaJson.ParseConfig(withAck)!;
        Assert.Equal(ConfigLoader.Hash(ConfigLoader.Normalize(a)), ConfigLoader.Hash(ConfigLoader.Normalize(b)));
    }

    [Fact]
    public void AsphaltConfigs_HavePositiveCareerAnchor()
    {
        foreach (string name in new[] { "game.asphalt.json", "game.asphalt.ir.json" })
        {
            string path = Path.Combine(Path.GetDirectoryName(ConfigPath)!, name);
            GameConfig config = AgaJson.ParseConfig(File.ReadAllText(path))!;

            // 生涯锚点已转正：正向expect认“保证解锁”，无负向expect、无登记
            Assert.Empty(config.NegativeExpectAcknowledged);
            Assert.Empty(ConfigValidator.NegativeExpectations(config));
            Assert.Contains(config.CoordinateTable.Rois, x => x.Id == "career_unlock_banner");
            Assert.Contains(config.SemanticTable, x => x.Id == "banner_unlock");
            BranchDef seeCareer = config.Loop.First(x => x.Id == "enter_career")
                .Branches.First(x => x.When == "see_career");
            Predicate anchor = Assert.Single(seeCareer.Expect);
            Assert.Equal(PredicateOp.OcrContains, anchor.Op);
            Assert.Equal("career_unlock_banner", anchor.Source);
            Assert.Equal("保证解锁", anchor.Text);
            Assert.False(anchor.Negate);
        }
    }

    [Fact]
    public void Validator_RejectsExpectWithUnknownRoi()
    {
        GameConfig config = Clone(Load().Config!);
        ElseBranch(config).Expect =
        [
            new Predicate { Op = PredicateOp.OcrContains, Source = "no_such_roi", Text = "x" }
        ];

        Assert.Contains(ConfigValidator.Validate(config), x => x.Contains("no_such_roi"));
    }

    [Fact]
    public void Validator_RejectsNegativeSettleTicks()
    {
        GameConfig config = Clone(Load().Config!);
        config.Loop.First(x => x.Id == "navigate").EnterSettleTicks = -1;

        Assert.Contains(ConfigValidator.Validate(config), x => x.Contains("enter_settle_ticks"));
    }

    [Fact]
    public void Decide_GuardHit_LeavesLoopWithoutAction()
    {
        GameConfig config = Clone(Load().Config!);

        // navigate的DistanceLte分支next=exit，命中后本tick不动作但去向要透出
        Decision? decision = Handlers.Evaluate.Decide(
            config, [new Observation("distance", "2", State.Success)]);

        Assert.Null(decision?.Action);
        Assert.Equal(Decision.Exit, decision!.Next);
    }

    [Fact]
    public void Decide_GuardUnreadable_FallsBackToElse()
    {
        GameConfig config = Clone(Load().Config!);
        ElseBranch(config).Do = "dodge";

        // 值不是数字，guard判不出来，只能走else
        ActionIntent? intent = Handlers.Evaluate.Decide(
            config, [new Observation("distance", "far", State.Success)])?.Action;

        Assert.NotNull(intent);
        Assert.Equal("dodge", intent.Value.Verb);
    }

    [Fact]
    public void TextReplay_NeedsFullVectorToRebuild()
    {
        GameConfig config = Clone(Load().Config!);
        TraceEvent[] events =
        [
            new()
            {
                Tick = 0,
                LoopId = "navigate",
                SignalId = "focus",
                Value = "2",
                Tri = State.Success,
                Action = ""
            }
        ];

        // distance只出现在guard里，没进向量就命中不了exit分支，必须判不一致而不是按主信号蒙一个值
        Assert.False(TextReplay.Verify(config, events, []));
    }

    [Fact]
    public void TraceEvent_Normal_IsStable()
    {
        var traceEvent = new TraceEvent
        {
            Tick = 3,
            LoopId = "navigate",
            SignalId = "distance",
            Value = "37",
            ManifestHash = "sha256:test"
        };
        byte[] first = JsonSerializer.SerializeToUtf8Bytes(traceEvent, AgaJsonContext.Default.TraceEvent);
        byte[] second = JsonSerializer.SerializeToUtf8Bytes(traceEvent, AgaJsonContext.Default.TraceEvent);
        Assert.Equal(first, second);
        Assert.DoesNotContain((byte)'\n', first);
    }

    [Fact]
    public void JsonlTraceSink_Writes_OneLinePerEvent()
    {
        string path = Path.GetTempFileName();
        try
        {
            using (var sink = new JsonlTraceSink(path))
            {
                sink.Append(new TraceEvent { Tick = 0 });
                sink.Append(new TraceEvent { Tick = 1 });
            }

            string[] lines = File.ReadAllLines(path);
            Assert.Equal(2, lines.Length);
            Assert.All(lines, line => Assert.StartsWith("{", line));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static LoadResult Load() => ConfigLoader.Load(ConfigPath);

    private static BranchDef ElseBranch(GameConfig config) =>
        config.Loop.First(x => x.Id == "navigate").Branches
            .First(x => x.When.Equals("else", StringComparison.Ordinal));

    private static SemanticElement ReplaceWhen(SemanticElement source, Predicate when) => new()
    {
        Id = source.Id,
        Label = source.Label,
        Kind = source.Kind,
        When = when,
        State = source.State,
        Status = source.Status,
        Origin = source.Origin,
        PassCount = source.PassCount,
        FailCount = source.FailCount
    };

    [Fact]
    public void Validate_RequireContent_DistinguishesSkeletonFromEmptyIr()
    {
        GameConfig config = Clone(Load().Config!);
        config.SemanticTable.Clear();
        config.CoordinateTable.Rois.Clear();
        config.CoordinateTable.Sentinels.Clear();
        config.Loop.Clear();

        Assert.Empty(ConfigValidator.Validate(config));
        IReadOnlyList<string> strict = ConfigValidator.Validate(config, requireContent: true);
        Assert.Contains(strict, x => x.Contains("semantic_table"));
        Assert.Contains(strict, x => x.Contains("rois"));
        Assert.Contains(strict, x => x.Contains("loop"));
    }

    [Fact]
    public void Validate_RequireContent_AcceptsPopulatedConfig()
    {
        GameConfig config = Clone(Load().Config!);

        Assert.Empty(ConfigValidator.Validate(config, requireContent: true));
    }

    // 在根对象的第一个{后插入一段JSON字段，用来造未知键/元字段而不改磁盘配置
    private static string InjectAfterBrace(string json, string insert)
    {
        int at = json.IndexOf('{');
        Assert.True(at >= 0);
        return json[..(at + 1)] + insert + json[(at + 1)..];
    }

    private static GameConfig Clone(GameConfig source)
    {
        GameConfig copy = JsonSerializer.Deserialize(
            ConfigLoader.Normalize(source), AgaJsonContext.Default.GameConfig)!;
        copy.NegativeExpectAcknowledged = [.. source.NegativeExpectAcknowledged];
        return copy;
    }

    private static string FindConfig()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "config", "game.example.json");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new FileNotFoundException("找不到 config/game.example.json");
    }
}
