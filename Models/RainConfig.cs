namespace RainBot.Models;

/// <summary>
/// RainBot 运行配置（appsettings "Rain" 段，管理员可通过 /admin 指令热修改，
/// 修改值存 SQLite 的 settings 表覆盖默认值）
/// </summary>
public class RainConfig
{
    /// <summary>LLM（DeepSeek）配置</summary>
    public LlmConfig Llm { get; set; } = new();

    /// <summary>触发与节流配置</summary>
    public TriggerConfig Trigger { get; set; } = new();

    /// <summary>上下文与缓存配置</summary>
    public ContextConfig Context { get; set; } = new();

    /// <summary>风控与平台合规配置</summary>
    public SafetyConfig Safety { get; set; } = new();

    /// <summary>随机互动娱乐配置（移植自原版 RainBOT）</summary>
    public FunConfig Fun { get; set; } = new();

    /// <summary>MCP 工具服务器配置（Model Context Protocol）</summary>
    public McpConfig Mcp { get; set; } = new();

    /// <summary>
    /// 机器人实例种子（首次运行写入 bot_instances 表；之后以数据库为准，可在 WebUI 热管理）。
    /// 老版本 Bot 段（AppId/Secret）会自动迁移为默认实例 qq。
    /// </summary>
    public List<BotInstance> Bots { get; set; } = [];

    /// <summary>存储配置</summary>
    public StorageConfig Storage { get; set; } = new();

    /// <summary>群友画像配额与艾特活跃窗口</summary>
    public ProfileConfig Profile { get; set; } = new();

    /// <summary>默认模板的提示词 JSON 路径（首次运行生成，热重载）</summary>
    public string PromptPath { get; set; } = "Persona/prompt.json";

    /// <summary>默认人设模板路径（相对运行目录）</summary>
    public string PersonaPath { get; set; } = "Persona/persona.md";

    /// <summary>SayNo 反驳不词汇表 JSON 路径（相对运行目录，缺失时自动生成默认词表，编辑后热重载）</summary>
    public string SayNoPath { get; set; } = "sayno.json";

    /// <summary>
    /// 公网访问基址（域名，如 https://bot.example.com），只需设置一次。
    /// 所有静态资源（如 OSM 梗图）都以该域名 + wwwroot 相对路径对外提供。
    /// 留空时 OSM 梗图等依赖公网地址的功能自动禁用。
    /// </summary>
    public string PublicBaseUrl { get; set; } = "";

    /// <summary>
    /// 调试模式：开启后在每次对话输出末尾追加一行统计「x tokens, x tools」
    /// （x = 本轮输入+输出 token 总数、工具调用次数）。适合排查成本与工具行为。
    /// </summary>
    public bool DebugMode { get; set; } = false;

    /// <summary>
    /// 思维显示：需先开启 DebugMode。开启后把模型的思维内容（reasoning_content）用 ``` 包起来，
    /// 与回复内容一起发送，便于直接在群里观察推理过程（仅推理型模型会返回思维内容）。
    /// </summary>
    public bool DebugShowReasoning { get; set; } = false;

    /// <summary>
    /// Markdown 回复：开启后所有文本回复以 Markdown 消息（msg_type=2）发送到 QQ 网关，
    /// 而不是纯文本（msg_type=0）。调试模式的统计行同时改为块引用格式「&gt; x tokens, x tools」。
    /// </summary>
    public bool MarkdownReply { get; set; } = false;

    /// <summary>机器人自我维护的管理员 OpenID 列表（初始值来自配置，之后由 /admin 指令维护入库）</summary>
    public List<string> AdminOpenIds { get; set; } = [];

    /// <summary>联网搜索配置（web_search 工具后端）</summary>
    public SearchConfig Search { get; set; } = new();

    /// <summary>公网页面读取和 B 站文本链接预取；卡片接入暂未启用。</summary>
    public PageConfig Page { get; set; } = new();

    /// <summary>公开 GitHub 链接自动解析，独立于 B 站预取开关。</summary>
    public GitHubConfig GitHub { get; set; } = new();

    /// <summary>多段回复：一次触发拆成多条消息发送（模型自决分隔符 + 系统硬上限兜底）。</summary>
    public MultiReplyConfig MultiReply { get; set; } = new();

    /// <summary>调研子代理（delegate_research 工具）配置。</summary>
    public SubAgentConfig SubAgent { get; set; } = new();

    /// <summary>语音消息：TTS 合成 + send_voice 工具。</summary>
    public VoiceConfig Voice { get; set; } = new();
}

/// <summary>
/// 分步答复配置。开关是唯一权威：Enabled=false 时系统剥离分隔符强制单段，
/// 人设/prompt.json 里写「只回一次」不会覆盖系统能力，只影响模型是否选择输出分隔符。
/// 能力说明固定写在 Block A 末尾，不随本配置变化，避免破坏 DeepSeek 前缀缓存。
/// </summary>
public class MultiReplyConfig
{
    /// <summary>是否允许多段回复（false = 强制单段，剥离所有分隔符并忽略工具轮中间发言）</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>单次触发最多发送几条消息（含工具轮中间发言与收口段）；超出的段合并进最后一段。</summary>
    public int MaxSegments { get; set; } = 3;

    /// <summary>相邻两段之间的发送间隔（秒），0 = 连续发送。</summary>
    public int SegmentGapSeconds { get; set; } = 2;

    /// <summary>单次触发所有段合计的字符硬上限；超出的段合并进最后一段后按单段上限截断。</summary>
    public int MaxTotalChars { get; set; } = 400;
}

/// <summary>
/// 调研子代理配置。工具白名单固定为 web_search / open_page（代码常量，不可热改），
/// 工具注册始终存在，Enabled=false 时执行器直接返回禁用提示，避免 Block B 前缀随配置变动。
/// </summary>
public class SubAgentConfig
{
    /// <summary>是否启用 delegate_research 工具</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>子代理内部最多工具轮次（防死循环，触顶后收口输出摘要）</summary>
    public int MaxRounds { get; set; } = 5;

    /// <summary>回注主链路的摘要最大字符数</summary>
    public int MaxResultChars { get; set; } = 1200;
}

public class GitHubConfig
{
    public bool Enabled { get; set; } = true;
    public bool SendParsedContent { get; set; } = true;
    public int BudgetSeconds { get; set; } = 3;
    public int MaxLinksPerTurn { get; set; } = 2;
    public int MaxChars { get; set; } = 3000;
}

public class PageConfig
{
    /// <summary>启动期选项：使用固定公网 DoH 取代系统 DNS；默认关闭。</summary>
    public bool UsePublicDns { get; set; } = false;
    public bool PrefetchEnabled { get; set; } = true;
    public bool SendParsedContent { get; set; } = true;
    public int BudgetSeconds { get; set; } = 2;
    public int MaxLinksPerTurn { get; set; } = 2;
    public int LinkLookbackSeconds { get; set; } = 180;
    /// <summary>启动时注册 open_page；修改后需重启。</summary>
    public bool ToolEnabled { get; set; } = true;
    public int RequestTimeoutSeconds { get; set; } = 8;
    public int CacheMinutes { get; set; } = 10;
    public int MaxResponseKb { get; set; } = 512;
    public int MaxChars { get; set; } = 400;
    /// <summary>
    /// B 站请求 Cookie（如 "buvid3=…; buvid4=…"，可再附登录账号的 SESSDATA），优先于扫码凭据。
    /// 留空时自动调用 B 站 spi 接口免登录领取 buvid3/buvid4 并缓存 24 小时。
    /// </summary>
    public string BilibiliCookies { get; set; } = "";

    /// <summary>
    /// 直连读取失败（需要登录、靠脚本渲染、被反爬拦截）时改用 DeepSeek 官方抓取接口
    /// （/v1/tools/fetch，服务端渲染并返回 Markdown），与对话共用 Llm.ApiKey。
    /// 按成功请求计费（5 元 / 1000 次），默认关闭。风控与策略拦截的站点不参与兜底。
    /// </summary>
    public bool DeepSeekFetchFallback { get; set; } = false;

    /// <summary>DeepSeek 官方抓取每日调用上限（按服务器本地日期计，跨天重置；0 = 不限制）</summary>
    public int DeepSeekFetchDailyLimit { get; set; } = 200;
}

/// <summary>
/// 联网搜索（web_search 工具）配置。
/// 默认 bing：cn.bing.com 国内可直连；duckduckgo 在部分网络不可达；
/// searxng 适合自建实例；tavily 与 deepseek 为按次计费的 API（均有每日额度，用尽或失败自动回退 bing）。
/// </summary>
public class SearchConfig
{
    /// <summary>搜索后端：bing（默认）/ duckduckgo / searxng / tavily / deepseek（官方搜索接口）</summary>
    public string Provider { get; set; } = "bing";

    /// <summary>SearXNG 实例基址（Provider=searxng 时必填），如 https://searx.example.com</summary>
    public string SearxngBaseUrl { get; set; } = "";

    /// <summary>Tavily API Key（tvly- 开头；填写后把 Provider 设为 tavily 即优先使用它）</summary>
    public string TavilyApiKey { get; set; } = "";

    /// <summary>
    /// Tavily 每日调用次数上限（按服务器本地日期计，跨天自动重置；0 = 不限制）。
    /// 达到上限后自动回退 bing，不会因额度耗尽而搜不出结果。
    /// </summary>
    public int TavilyDailyLimit { get; set; } = 100;

    /// <summary>
    /// DeepSeek 官方搜索接口每日调用次数上限（同 Tavily 语义，独立计数）。
    /// 该接口按成功请求计费（5 元 / 1000 次），默认上限用于兜住失控调用；0 = 不限制。
    /// </summary>
    public int DeepSeekDailyLimit { get; set; } = 200;

    /// <summary>单次搜索超时（秒）：网络不通时快速失败，避免拖住整条回复</summary>
    public int TimeoutSeconds { get; set; } = 15;

    /// <summary>进上下文的搜索结果条数</summary>
    public int MaxResults { get; set; } = 3;
}

/// <summary>
/// 语音消息（send_voice 工具）配置。
/// 默认后端为 DeepSeek 官方语音合成接口（POST {Llm.BaseUrl}/v1/tools/tts，与对话共用 Llm.ApiKey，
/// 按计费字符收费：每万字符 3 元，限时 5 折）；也可切换为 OpenAI 兼容的 /v1/audio/speech
/// （自填 BaseUrl / ApiKey / 模型 / 音色，可接 OpenAI、硅基流动等第三方服务）。
/// </summary>
public class VoiceConfig
{
    /// <summary>语音功能总开关：开启后才注册 send_voice 工具（启动时注册，修改需重启生效）。</summary>
    public bool Enabled { get; set; } = false;

    /// <summary>TTS 后端：deepseek（默认，官方接口，复用 Llm.ApiKey）/ openai（OpenAI 兼容 /v1/audio/speech）</summary>
    public string Provider { get; set; } = "deepseek";

    /// <summary>DeepSeek 官方音色：stella（女声，默认）/ tide（男声）</summary>
    public string DeepSeekVoice { get; set; } = "stella";

    /// <summary>OpenAI 兼容接口基址（含版本号），如 https://api.openai.com/v1 或 https://api.siliconflow.cn/v1</summary>
    public string BaseUrl { get; set; } = "https://api.openai.com/v1";

    /// <summary>OpenAI 兼容接口的 API Key（仅 Provider=openai 时使用）</summary>
    public string ApiKey { get; set; } = "";

    /// <summary>OpenAI 兼容接口的模型名，如 tts-1 / gpt-4o-mini-tts / FunAudioLLM/CosyVoice2-0.5B</summary>
    public string Model { get; set; } = "tts-1";

    /// <summary>OpenAI 兼容接口的音色名，如 alloy / FunAudioLLM/CosyVoice2-0.5B:alex</summary>
    public string VoiceName { get; set; } = "alloy";

    /// <summary>单条语音最多朗读的字符数（超出返回错误让模型缩短，不静默截断）</summary>
    public int MaxChars { get; set; } = 120;

    /// <summary>每日语音合成次数上限（按服务器本地日期计，跨天重置；0 = 不限制）</summary>
    public int DailyLimit { get; set; } = 100;
}

public class LlmConfig
{
    /// <summary>DeepSeek API 地址（OpenAI 兼容）</summary>
    public string BaseUrl { get; set; } = "https://api.deepseek.com";

    /// <summary>API Key（推荐用环境变量 RAIN__LLM__APIKEY 注入，不写入配置文件）</summary>
    public string ApiKey { get; set; } = "";

    /// <summary>模型名（默认 deepseek-flash；deepseek-v4-flash 为官方已退役别名，仍可用但建议用新名）</summary>
    public string Model { get; set; } = "deepseek-flash";

    /// <summary>采样温度（对话/收口轮：保人设语气，应高于 ToolTemperature）</summary>
    public double Temperature { get; set; } = 0.9;

    /// <summary>
    /// 工具链中段采样温度（已产生工具结果、模型需消化结果并决定是否再调用时使用）。
    /// 低于 Temperature 以保证工具选择与参数生成稳定；首轮与收口轮仍用 Temperature。
    /// </summary>
    public double ToolTemperature { get; set; } = 0.2;

    /// <summary>单次请求超时（秒）</summary>
    public int TimeoutSeconds { get; set; } = 90;

    /// <summary>ReAct 工具调用最大轮次（防死循环；触顶后会自动补一次禁用工具的收口请求）</summary>
    public int MaxToolRounds { get; set; } = 3;

    /// <summary>
    /// 工具轮 max_tokens：需容纳「思考文本 + 工具调用参数 JSON」，
    /// 太小会把多参数调用截断成半截 JSON（当前 7 个内置工具中 admin_set_setting/update_user_profile 有 2~5 个参数）。
    /// 推理型模型的思维链也计入输出 token：预算太小时思考耗尽额度、content 为空（finish_reason=length），
    /// 表现为「ReAct 循环结束无文本输出」。收口轮共用该值。
    /// </summary>
    public int ToolRoundMaxTokens { get; set; } = 4096;

    /// <summary>输出强制最多行数（超出截断）</summary>
    public int MaxOutputLines { get; set; } = 2;

    /// <summary>输出强制最多字符数（超出截断）</summary>
    public int MaxOutputChars { get; set; } = 160;

    /// <summary>
    /// 视觉识图：开启后，带图消息会把图片（下载后 base64 内联）随多模态请求发给模型。
    /// 模型/端点不支持图片时建议关闭，否则该轮请求会失败（表现为对该消息不回复）。
    /// </summary>
    public bool EnableVision { get; set; } = true;
}

public class TriggerConfig
{
    /// <summary>积压消息最大时效，超过后仅统计入库；0 禁用。</summary>
    public int BacklogMaxAgeSeconds { get; set; } = 120;

    /// <summary>被动触发后的群冷却期（秒），冷却期内无视 @ 消息但仍入队统计</summary>
    public int PassiveCooldownSeconds { get; set; } = 30;

    /// <summary>
    /// 图片回溯窗口（秒，0 = 关闭）：触发消息本身没带图时，向前回溯**触发者本人**最近一张图并一起识图，
    /// 覆盖「先发图、再 @ 机器人让它分析」的跟进提问。
    /// </summary>
    public int ImageLookbackSeconds { get; set; } = 180;

    /// <summary>密度唤醒：时间窗口（分钟）</summary>
    public int DensityWindowMinutes { get; set; } = 1;

    /// <summary>密度唤醒：窗口内消息数阈值</summary>
    public int DensityThreshold { get; set; } = 10;

    /// <summary>沉默唤醒：群聊静默阈值（分钟）</summary>
    public int SilenceMinutes { get; set; } = 30;

    /// <summary>单群每小时主动发言次数上限</summary>
    public int ActivePerHour { get; set; } = 1;

    /// <summary>话题存活时间（分钟）：窗口内有消息且距最后消息不超过该值才可密度唤醒</summary>
    public int TopicAliveMinutes { get; set; } = 10;

    /// <summary>随机插嘴概率（%）：普通群消息（未 @）按此概率触发人设回复，0 = 关闭</summary>
    public int RandomChatProbability { get; set; } = 5;
    /// <summary>北京时间 09–12、14–18 点暂停概率插嘴，@ 回复不受影响。</summary>
    public bool RandomChatSkipPeakHours { get; set; }

    /// <summary>随机插嘴冷却（秒）：同群两次插嘴的最小间隔，与被动冷却相互独立</summary>
    public int RandomChatCooldownSeconds { get; set; } = 600;

    /// <summary>搜索结果本地缓存时长（分钟）</summary>
    public int SearchCacheMinutes { get; set; } = 10;

    /// <summary>互动增强：群友在该时间窗内出现过才会被 @（分钟）</summary>
    public int AtRecentWindowMinutes { get; set; } = 30;
}

public class ContextConfig
{
    /// <summary>最终请求的估算文本输入水位；超限兜底，不是正常压缩触发值。</summary>
    public int WatermarkTokens { get; set; } = 153600;

    /// <summary>存储兜底上限；超限后批量保留最新一半，正常历史由 token 软水位治理。</summary>
    public int MaxHistoryPerGroup { get; set; } = 10000;

    /// <summary>Block E 单次请求的历史预算；完整历史在裁剪前另行检查软水位。</summary>
    public int HistoryAssembleCapTokens { get; set; } = 128000;

    /// <summary>完整渲染历史达到此值时正常压缩，不进入降级。</summary>
    public int HistoryCompressAtTokens { get; set; } = 76800;

    /// <summary>正常压缩后保留原文的目标 token 数，须低于触发水位。</summary>
    public int HistoryTargetTokens { get; set; } = 38400;

    /// <summary>L1 锚点最大数量（Top 高互动用户）</summary>
    public int MaxAnchorCount { get; set; } = 5;

    /// <summary>压缩前防御第二步：锚点缩减到的数量</summary>
    public int MinAnchorCount { get; set; } = 2;

    /// <summary>手动压缩及应急降级后保留条数；正常压缩使用 HistoryTargetTokens。</summary>
    public int DistillKeepMessages { get; set; } = 3;

    /// <summary>降级运行：群聊静默该时长（分钟）后彻底重置上下文、重建缓存</summary>
    public int DegradeResetSilenceMinutes { get; set; } = 120;

    /// <summary>缓存命中率告警阈值（低于触发告警）</summary>
    public double CacheAlertThreshold { get; set; } = 0.6;

    /// <summary>蒸馏摘要最大字符数</summary>
    public int DistillMaxChars { get; set; } = 600;
}

public class SafetyConfig
{
    /// <summary>单群每分钟发送上限（官方 20 qpm，留余量）</summary>
    public int MaxQpmPerGroup { get; set; } = 15;

    /// <summary>消息去重窗口（秒），同一 msg_id 重复推送忽略</summary>
    public int DedupeWindowSeconds { get; set; } = 600;
}

/// <summary>
/// MCP（Model Context Protocol）工具服务器配置。
/// 配置段 Rain:Mcp（appsettings 或环境变量），启动时一次性连接并注册工具，
/// 改配置需重启生效（保 Block B 前缀稳定）。
/// </summary>
public class McpConfig
{
    /// <summary>是否启用 MCP 工具（默认启用；未配置任何 server 则自动跳过）</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>MCP server 列表</summary>
    public List<McpServerConfig> Servers { get; set; } = [];
}

/// <summary>单个 MCP server 连接配置</summary>
public class McpServerConfig
{
    /// <summary>server 名称（唯一；工具名前缀 mcp__{名称}__{工具名}）</summary>
    public string Name { get; set; } = "";

    /// <summary>传输类型：stdio（本地进程）或 http（streamable http / sse 端点）</summary>
    public string Transport { get; set; } = "stdio";

    /// <summary>stdio 传输：可执行文件（如 npx、python、dotnet）</summary>
    public string Command { get; set; } = "";

    /// <summary>stdio 传输：启动参数（如 -y @modelcontextprotocol/server-everything）</summary>
    public List<string> Arguments { get; set; } = [];

    /// <summary>http 传输：MCP 端点 URL</summary>
    public string Url { get; set; } = "";

    /// <summary>http 传输：请求头（如 Authorization: Bearer xxx）</summary>
    public Dictionary<string, string> Headers { get; set; } = [];

    /// <summary>工具调用超时（秒，0 = 用默认 60s）</summary>
    public int TimeoutSeconds { get; set; } = 60;
}

public class StorageConfig
{
    /// <summary>SQLite 数据库文件路径（相对运行目录）</summary>
    public string SqlitePath { get; set; } = "Data/rainbot.db";
}

/// <summary>
/// 随机互动配置（原版 RainBOT 概率：反驳是 40 / 反驳不 16 / 复读 7 / OSM 2 / 反向艾特 70 / 叫哥 4）
/// </summary>
public class FunConfig
{
    /// <summary>以全角句号结尾时反转末尾至多 50 个字符；先于其他随机互动。</summary>
    public bool EnableReversePeriod { get; set; }
    /// <summary>随机反驳是：消息 ==「是」时概率反驳</summary>
    public bool EnableReplyYes { get; set; } = true;
    public int ReplyYesProbability { get; set; } = 40;

    /// <summary>随机反驳不：词表抬杠（不/没/是/别/太/可以/能/可能/要/想）</summary>
    public bool EnableReplyNo { get; set; } = true;
    public int ReplyNoProbability { get; set; } = 16;

    /// <summary>
    /// 反驳不命中时，以该概率改用烂梗 API 回复（另一种随机表现形式）。
    /// 默认为空：留空不触发该分支，始终使用词表回复。
    /// </summary>
    public string ReplyNoMemeUrl { get; set; } = "";
    public int ReplyNoMemeProbability { get; set; } = 30;

    /// <summary>随机复读：延迟后原样复读（50% 概率加 desuwa～）</summary>
    public bool EnableRepeat { get; set; } = true;
    public int RepeatProbability { get; set; } = 7;
    public int RepeatDelayMinSeconds { get; set; } = 30;
    public int RepeatDelayMaxSeconds { get; set; } = 80;
    /// <summary>复读忽略内容（含这些词的文本不复读）</summary>
    public List<string> RepeatIgnoreWords { get; set; } = [];

    /// <summary>
    /// 随机 OSM：概率发送一张 OSM 梗图。
    /// 图片不再手动配置路径：自动扫描 wwwroot/osm/（含子目录），
    /// 对外地址 = Rain.PublicBaseUrl + 相对路径（域名只需设置一次）。
    /// </summary>
    public bool EnableOsm { get; set; } = true;
    public int OsmProbability { get; set; } = 2;

    /// <summary>反向艾特：@ 机器人时把 @ 弹回发送者（不阻断 AI 回复）</summary>
    public bool EnableReverseAt { get; set; } = true;
    public int ReverseAtProbability { get; set; } = 70;
    /// <summary>反向艾特忽略用户 openid（完整或前 8 位短 ID）</summary>
    public List<string> ReverseAtIgnoreOpenIds { get; set; } = [];

    /// <summary>随机叫哥：@ 发送者 + 名字随机截取 + 随机后缀</summary>
    public bool EnableCallBrother { get; set; } = true;
    public int CallBrotherProbability { get; set; } = 4;
    /// <summary>叫哥延迟（秒，原版用复读延迟区间）</summary>
    public int CallBrotherDelaySeconds { get; set; } = 30;
    /// <summary>叫哥忽略用户 openid（完整或前 8 位短 ID）</summary>
    public List<string> CallBrotherIgnoreOpenIds { get; set; } = [];
}

public class ProfileConfig
{
    public bool AutoRefreshEnabled { get; set; } = true;
    public int AutoRefreshMinutes { get; set; } = 5;
    public int MinActivityMessages { get; set; } = 8;
    public int RefreshAfterHours { get; set; } = 24;
    public int DailyUpdateLimit { get; set; } = 1;
    public int ActiveWindowHours { get; set; } = 168;
}

