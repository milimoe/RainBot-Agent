using System.Text.Json;
using System.Text.Json.Nodes;
using RainBot.Models;
using RainBot.Services.Config;
using RainBot.Services.Llm;

namespace RainBot.Services.Tools;

/// <summary>
/// 工具注册表：工具定义（Block B 的 JSON Schema 来源）与执行分发。
/// 注册顺序固定 → Schema 序列化顺序固定 → 前缀稳定。
/// </summary>
public class ToolRegistry
{
    private readonly List<RegisteredTool> _tools = [];
    private readonly ILogger<ToolRegistry> _logger;
    private readonly ToolCallRecorder? _recorder;
    private string? _schemaJson;

    public ToolRegistry(ILogger<ToolRegistry> logger, ToolCallRecorder? recorder = null)
    {
        _logger = logger;
        _recorder = recorder;
        RegisterBuiltins();
    }

    private void RegisterBuiltins()
    {
        // 注意：注册顺序即 Block B 输出顺序，勿随意调整
        Register("web_search",
            "联网搜索实时信息。需要最新资讯、事实核查、不知道答案时调用。返回简短搜索结果列表。",
            Parameters(("query", "搜索关键词", true, "string"), ("topic", "话题分类（可选，用于缓存归类）", false, "string")));

        Register("get_user_profile",
            "了解群友的兴趣、习惯、过往话题。user 支持短标识、完整标识或昵称；暂无画像时，可从真实对话观察并用 update_user_profile 沉淀。",
            Parameters(("user", "群友短 ID（u 开头）或 openid", true, "string")));

        Register("update_user_profile",
            "根据真实对话沉淀群友标签、兴趣、习惯和总结；日常对话也可用，受每日配额限制。不要猜测或记录敏感信息。user 支持短标识、完整标识或昵称。",
            Parameters(("user", "群友短 ID（u 开头）或 openid", true, "string"),
                       ("tags", "标签数组，如 [\"装机\",\"显卡\"]", false, "array"),
                       ("interests", "兴趣描述", false, "string"),
                       ("habits", "表达习惯描述", false, "string"),
                       ("summary", "对 TA 的观察总结", false, "string")));

        Register("at_user", "为本轮回复添加真正的 @。user 支持当前触发者完整标识、群友短标识或昵称；歧义时先根据候选消歧。只能选择当前群近期活跃成员，每轮最后一次成功选择生效，不会单独发送消息。",
            Parameters(("user", "目标群友短标识、完整标识或昵称", true, "string")));

        Register("admin_set_setting",
            "修改机器人运行参数（仅管理员）。key 形如 Trigger.PassiveCooldownSeconds，value 为数值或字符串。修改即时生效并持久化。",
            Parameters(("key", "参数键", true, "string"), ("value", "参数值", true, "string")));

        Register("admin_get_stats",
            "查看机器人运行统计：各群缓存命中率、消息数、触发次数。",
            Parameters());

        Register("admin_mute_group",
            "静默指定群（仅管理员），静默期间不主动发言、不响应 @。minutes 为静默时长（分钟），缺省永久。",
            Parameters(("minutes", "静默时长（分钟），缺省永久", false, "integer")));

        Register("admin_unmute_group",
            "解除当前群静默（仅管理员）。",
            Parameters());

        // 追加在 builtin 末尾：注册顺序即 Block B 输出顺序，勿随意调整到中间
        Register("delegate_research",
            "把需要反复检索、多个关键词交叉核对或读多个页面的复杂调研任务派给子代理。子代理只能使用 web_search 与 open_page，返回一段精简事实摘要；简单问题直接自己搜，不要派单。",
            Parameters(("task", "一句话说明要查证的事实或问题", true, "string")));
    }

    /// <summary>
    /// 注册外部工具（如 MCP 工具），追加在 builtin 之后。
    /// 调用方需保证调用顺序确定（如按 server/tool 名排序），以维持 Block B 前缀稳定。
    /// </summary>
    public void RegisterExternal(string name, string description, JsonObject parameters)
    {
        _tools.Add(new RegisteredTool
        {
            Name = name,
            Description = description,
            Parameters = parameters
        });
        _schemaJson = null; // 失效缓存
    }

    private void Register(string name, string description, JsonObject parameters)
    {
        _tools.Add(new RegisteredTool
        {
            Name = name,
            Description = description,
            Parameters = parameters
        });
        _schemaJson = null; // 失效缓存
    }

    /// <summary>Block B：确定性序列化的工具 Schema（缓存）</summary>
    public string GetSchemaJson()
    {
        if (_schemaJson != null)
        {
            return _schemaJson;
        }
        List<ToolDef> defs = _tools.Select(t => new ToolDef
        {
            Function = new ToolFunction
            {
                Name = t.Name,
                Description = t.Description,
                Parameters = JsonSerializer.Deserialize<JsonElement>(t.Parameters.ToJsonString())
            }
        }).ToList();
        _schemaJson = JsonSerializer.Serialize(defs, new JsonSerializerOptions { WriteIndented = true });
        return _schemaJson;
    }

    /// <summary>发给 API 的 ToolDef 列表（顺序固定）</summary>
    public List<ToolDef> GetToolDefs()
    {
        return _tools.Select(t => new ToolDef
        {
            Function = new ToolFunction
            {
                Name = t.Name,
                Description = t.Description,
                Parameters = JsonSerializer.Deserialize<JsonElement>(t.Parameters.ToJsonString())
            }
        }).ToList();
    }

    /// <summary>执行工具（由 ReActLoop 调用）。统一埋点：所有工具调用（含 MCP）进 ToolCallRecorder。</summary>
    public async Task<string> ExecuteAsync(string name, string argumentsJson, ToolExecutionContext context)
    {
        System.Diagnostics.Stopwatch? sw = _recorder == null ? null : System.Diagnostics.Stopwatch.StartNew();
        string result;
        try
        {
            ToolExecutor? executor = _executors.GetValueOrDefault(name);
            if (executor == null)
            {
                result = $"未知工具：{name}";
            }
            else
            {
                result = await executor(argumentsJson, context);
            }
        }
        catch (JsonException ex)
        {
            _logger.LogWarning("工具 {Name} 参数解析失败：{Error}", name, ex.Message);
            result = $"工具参数解析失败：{ex.Message}";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "工具 {Name} 执行异常", name);
            result = $"工具执行异常：{ex.Message}";
        }
        _recorder?.Record(name, argumentsJson, result, sw!.ElapsedMilliseconds);
        return result;
    }

    // ---------- 执行器注册 ----------

    private readonly Dictionary<string, ToolExecutor> _executors = [];

    public delegate Task<string> ToolExecutor(string argumentsJson, ToolExecutionContext context);

    /// <summary>注册工具执行器</summary>
    public void RegisterExecutor(string name, ToolExecutor executor) => _executors[name] = executor;

    /// <summary>解析工具调用参数</summary>
    public static JsonObject? ParseArguments(string argumentsJson)
    {
        JsonNode? node = JsonNode.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
        return node as JsonObject;
    }

    private static JsonObject Parameters(params (string Name, string Description, bool Required, string Type)[] fields)
    {
        JsonObject properties = [];
        JsonArray required = [];
        foreach ((string name, string description, bool isRequired, string type) in fields)
        {
            JsonObject field = new()
            {
                ["type"] = type,
                ["description"] = description
            };
            if (type == "array")
            {
                field["items"] = new JsonObject { ["type"] = "string" };
            }
            properties[name] = field;
            if (isRequired)
            {
                required.Add(name);
            }
        }
        JsonObject schema = new()
        {
            ["type"] = "object",
            ["properties"] = properties,
            ["required"] = required
        };
        return schema;
    }
}

/// <summary>已注册工具</summary>
public class RegisteredTool
{
    public required string Name { get; init; }
    public required string Description { get; init; }
    public required JsonObject Parameters { get; init; }
}

/// <summary>工具执行上下文（由 ReActLoop 传入）</summary>
public class ToolExecutionContext
{
    public bool IsPrivate { get; init; }
    public string? RequestedAtUserId { get; set; }

    /// <summary>本轮触发所属机器人实例 Id（工具发独立消息时用于选发送器）</summary>
    public string BotId { get; init; } = "";

    /// <summary>本轮被动回复引用的原消息 ID（工具发独立消息时复用，避免占用主动消息额度）</summary>
    public string? ReplyMsgId { get; init; }

    public required string GroupOpenId { get; init; }
    public string? SenderOpenId { get; init; }
    public required bool IsAdmin { get; init; }
    public required bool AllowProfileUpdate { get; init; }
}
