namespace AutoGameAssistant.Contracts;

public sealed class PageActionPlan
{
    public string Window { get; set; } = "";
    // 右上角关闭/跳过按钮的公用坐标，close动作默认点这里
    public double[] ClosePct { get; set; } = [0.96, 0.058];
    public Dictionary<string, PageActionPage> Pages { get; set; } = [];
    public List<PageActionStep> StartSteps { get; set; } = [];
    public PageActionLoop? Loop { get; set; }
    public List<GlobalClickRule> GlobalClicks { get; set; } = [];
    public List<GlobalPixelRule> GlobalPixels { get; set; } = [];
    public List<GlobalKeyRule> GlobalKeys { get; set; } = [];
    public PlanSpatialOptions? Spatial { get; set; }
    // 标签文字到坐标的映射，capture_label识别文字，click_label点对应坐标
    public Dictionary<string, double[]> LabelMap { get; set; } = [];
    // 连续失败达到该值即熔断，0表示首败即停
    public int MaxConsecutiveFailures { get; set; }
}

public sealed class PlanSpatialOptions
{
    // 顺序x0,y0,x1,y1
    public int[]? Roi { get; set; }
    public PlanHsvBand? ArrowBand { get; set; }
    public PlanHsvBand? TargetBand { get; set; }
    // 多方向箭头模板目录:含arrow-<deg>.gray与manifest.json
    public string? ArrowTemplatesDir { get; set; }
    public int[]? ArrowTemplateSize { get; set; }
    public double ArrowTemplateMinScore { get; set; } = 0.7;
    public int[]? ArrowTemplateAngles { get; set; }
    // 主画面目标标记:模板匹配灰度图，roi限定搜索区避开小地图与头像
    public string? MarkerTemplate { get; set; }
    public int[]? MarkerTemplateSize { get; set; }
    public double MarkerMinScore { get; set; } = 0.6;
    public int[]? MarkerRoi { get; set; }
    // 地面分类带:射线命中blocked的带记为障碍并绕行，名字进blocked_by
    public List<PlanGroundBand> GroundBands { get; set; } = [];
}

public sealed record PlanHsvBand(
    double HMin, double HMax,
    double SMin, double SMax,
    double VMin, double VMax);

public sealed record PlanGroundBand(
    string Name, PlanHsvBand Band, bool Blocked);

public sealed class GlobalKeyRule
{
    public List<string> Anchors { get; set; } = [];
    public string Key { get; set; } = "";
    public int CooldownMs { get; set; } = 2000;
    public List<string> ExcludePages { get; set; } = [];
    public double[]? RegionPct { get; set; }
}

public sealed class GlobalClickRule
{
    public List<string> Anchors { get; set; } = [];
    // 点击区域顺序x,y,w,h
    public double[]? RegionPct { get; set; }
    // 防连点
    public int CooldownMs { get; set; } = 2000;
    public int DelayMs { get; set; }
    public List<string> ExcludePages { get; set; } = [];
}

public sealed class GlobalPixelRule
{
    // 检测区域顺序x,y,w,h
    public double[] RegionPct { get; set; } = [];
    public double[] HsvMin { get; set; } = [];
    public double[] HsvMax { get; set; } = [];
    public double MinRatio { get; set; } = 0.05;
    public int CooldownMs { get; set; } = 2000;
    public List<string> ExcludePages { get; set; } = [];
    // 命中后点击的固定客户区坐标，servo模式不用
    public double[] AtPct { get; set; } = [];
    // servo模式按命中像素质心输出鼠标方向，不点固定坐标
    public bool Servo { get; set; }
    public double Gain { get; set; } = 1;
    public double DeadzonePct { get; set; } = 0.05;
    public int MaxDx { get; set; } = 100;
}

public sealed class PageActionPage
{
    public List<string> Anchors { get; set; } = [];
    public double[]? IdentityPct { get; set; }
}

public sealed class PageActionLoop
{
    public string Page { get; set; } = "";
    public int MaxIterations { get; set; } = 60;
    public string NextKey { get; set; } = "Right";
    public string BackKey { get; set; } = "Left";
    public bool ReturnToStart { get; set; } = true;
    public bool RequireAdvanceChange { get; set; }
    public List<PageActionStep> Steps { get; set; } = [];
    public List<PageActionStep> AdvanceSteps { get; set; } = [];
}

public sealed class GotoIfRule
{
    public string Page { get; set; } = "";
    public string Label { get; set; } = "";
}

// call_agent交付给harness/AI的现场包,全部是确定性可序列化字段
public sealed record AgentOcrLine(string Text, double Confidence, double X, double Y, double Width, double Height);

public sealed record AgentRequest(
    string Reason,
    string Prompt,
    string Path,
    int StepIndex,
    string? Page,
    IReadOnlyList<AgentOcrLine> OcrLines,
    string? Snapshot,
    string? SnapshotError,
    IReadOnlyList<string> PriorSteps);

// --patch-plan的补丁描述:只允许replace/insert/delete单步，全局段禁改
public sealed record PlanPatch(
    string Op,
    string Section,
    int Index,
    PageActionStep? Step,
    int? MinIndex,
    string? Baseline,
    bool? DryRun);

public sealed class PageActionStep
{
    public string Action { get; set; } = "";
    // label声明本步为跳转目标，goto_if按页面识别结果向前跳到该label
    public string? Label { get; set; }
    // goto_if命中Page时跳到Label所在步，只支持本列表内向前跳
    public GotoIfRule? GotoIf { get; set; }
    // call_agent:主动挂起并交付现场包给harness/AI,reason说明为何需要人工判定
    public string? Reason { get; set; }
    // call_agent给接手AI的提示词:任务+输入+期望输出格式,随现场包输出
    public string? Prompt { get; set; }
    // call_agent是否附带截帧BMP路径
    public bool IncludeSnapshot { get; set; }
    // call_agent只触发一次:loop内首轮挂起,后续轮次跳过
    public bool Once { get; set; }
    public string? Anchor { get; set; }
    public List<string> Anchors { get; set; } = [];
    public double[]? AtPct { get; set; }
    public string? Key { get; set; }
    public int Times { get; set; } = 1;
    public bool DoublePress { get; set; }
    public int PressGapMs { get; set; } = 80;
    // 按住时长，0表示点按
    public int HoldMs { get; set; }
    // 大于0时按该间隔重复press/next/click_at，直到expect页出现或timeout_ms耗尽
    public int IntervalMs { get; set; }
    public int TimeoutMs { get; set; }
    public bool Optional { get; set; }
    // click_if在条件锚点命中时点击，unless为真时反转条件
    public bool Unless { get; set; }
    public string? Expect { get; set; }
    public List<string> ExpectAny { get; set; } = [];
    public List<string> TimeoutExpectAny { get; set; } = [];
    public string? SkipIfPage { get; set; }
    public List<string> SkipIfPages { get; set; } = [];
    public string? ReturnPage { get; set; }
    public string Selection { get; set; } = "unique";
    public int WaitMs { get; set; }
    // wait按裸锚点文本轮询:until_gone为真时等锚点消失，否则等锚点出现
    public bool UntilGone { get; set; }
    public double[]? BackPct { get; set; }
    // drag两端为客户区pct(0~1)
    public double[]? FromPct { get; set; }
    public double[]? ToPct { get; set; }
    public int DragMs { get; set; } = 500;
    // mouse_move的相对位移像素，模拟裸鼠标移动转视角
    public int Dx { get; set; }
    public int Dy { get; set; }
    // stop_if/click_if按OCR抽数判定，pattern为空取第一个数
    public ReadoutDef? Readout { get; set; }
    public double? ValueMin { get; set; }
    public double? ValueMax { get; set; }
    // 数字所在区域pct[x,y,w,h]，限定参与抽数的行，空则全屏扫
    public double[]? ReadoutRoi { get; set; }
    // click_template:灰度模板匹配到图标后点击其中心
    public string? TemplatePath { get; set; }
    public int[]? TemplateSize { get; set; }
    public double TemplateMinScore { get; set; } = 0.7;
    public int[]? TemplateRoi { get; set; }
    public int TemplateMissLimit { get; set; } = 6;
    // click_template选项分支:匹配到选项UI就按OptionKey选第一个，优先于主模板
    public string? OptionTemplatePath { get; set; }
    public int[]? OptionTemplateSize { get; set; }
    public int[]? OptionTemplateRoi { get; set; }
    public double OptionMinScore { get; set; } = 0.7;
    public string OptionKey { get; set; } = "F";

    // turn_until_centered:持续转视角直到目标圈进入屏幕中间列,再执行对准后按键;颜色与按键全由plan给出
    public int CenterBand { get; set; } = 1; // 中间列宽度比例的分母:1/3屏宽居中
    public int TurnDx { get; set; } = 100; // 每拍转向像素
    public int TurnMaxTicks { get; set; } = 40;
    public int[]? TurnRoi { get; set; } // 青圈搜索ROI(像素)
    public PlanHsvBand? RingBand { get; set; } // 目标圈颜色,空则用spatial.target_band
    public string RefreshKey { get; set; } = ""; // 转向前刷新追踪的键,空则不按
    public string[]? CenterKeys { get; set; } // 对准后依次按的键
    public int CenterHoldMs { get; set; } // 对准后各键按住时长,0用默认20ms

    // tap_target:抓帧识别视野目标圈,用Windows触屏在圈心连续点击TapTimes次,触发游戏自动对齐
    public int TapTimes { get; set; } = 2;

    // navigate_to:按距离分层导航,>far_threshold_m走小地图黄线循线,否则走视野青圈对准
    // 数字区pct(避开行首▼干扰),正则用readout,颜色刻度H0~179/SV0~255
    public double[]? DistanceRoi { get; set; }
    public double FarThresholdM { get; set; } = 50;
    public PlanHsvBand? GuideBand { get; set; }
    public int[]? GuideRoi { get; set; }
    public string WalkKey { get; set; } = "W";
    public int WalkHoldMs { get; set; } = 1200;
    public double SteerDeadzoneDeg { get; set; } = 25;
    // 转向后等重新抓帧并识别方向的超时,0表示必须识别出来才走
    public int RecognitionTimeoutMs { get; set; } = 2000;

    // walk_to按小地图闭环走位:转向与前进交替，直到接近目标或停滞
    public double NavGain { get; set; } = 0.10;
    public double NavTol { get; set; } = 15;
    public int NavTicks { get; set; } = 120;
    public double NavArrivePx { get; set; } = 6;
    public int NavStallTicks { get; set; } = 10;
    // walk_to每拍前进的按住时长
    public int NavHoldMs { get; set; } = 800;
    // 开走前先转一格量出度/像素，视角切换后不必改配置
    public bool NavAutoGain { get; set; } = true;
    public int NavProbeDx { get; set; } = 200;
    // 游戏卡顿:转视角后等渲染落地的时长，其他动作之间的通用间隔
    public int NavTurnSettleMs { get; set; } = 500;
    public int NavGapMs { get; set; } = 200;
}
