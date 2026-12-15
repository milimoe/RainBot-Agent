using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using RainBot.Models;
using RainBot.Services.Bots;
using RainBot.Services.Config;
using RainBot.Services.Llm;
using RainBot.Services.OneBot;
using RainBot.Services.QQ;
using RainBot.Services.Tools;
using RainBot.Services.Trigger;
using RainBot.Services.Voice;
using Xunit;

namespace RainBot.Tests;

/// <summary>
/// 语音发送链路：
/// QQ 官方（file_type=3 二进制直传 + msg_type=7，失败降级文本）、OneBot（record base64 段）、
/// send_voice 工具（合成后入发送队列，带被动 msg_id 与 [语音] 历史标记）。
/// </summary>
public class VoiceSendTests
{
    private const string BotId = "qq";
    private static readonly byte[] Wav = [0x52, 0x49, 0x46, 0x46, 9, 8, 7, 6];

    // ---------- QQ 官方 ----------

    private sealed class QqHandler : HttpMessageHandler
    {
        public List<(string Url, string Body)> Requests { get; } = [];
        public Func<string, HttpResponseMessage?>? Override { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string url = request.RequestUri?.ToString() ?? "";
            string body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((url, body));
            if (url.Contains("getAppAccessToken", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"access_token":"test-token","expires_in":"7200"}""")
                };
            }
            if (Override?.Invoke(url) is { } custom) return custom;
            if (url.EndsWith("/files", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"file_uuid":"uuid-1","file_info":"FILE-INFO","ttl":300}""")
                };
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
        }
    }

    private sealed class SingleClientFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    private static async Task<QqOfficialSender> BuildQqSenderAsync(QqHandler handler)
    {
        ServiceProvider sp = await TestHost.BuildReadyAsync();
        QQBotService qqBotService = new(
            sp.GetRequiredService<BotConfigService>(),
            NullLogger<QQBotService>.Instance,
            new SingleClientFactory(new HttpClient(handler)),
            new MemoryCache(new MemoryCacheOptions()));
        return new QqOfficialSender(qqBotService, sp.GetRequiredService<BotInstanceStore>(), NullLogger<QqOfficialSender>.Instance);
    }

    [Fact]
    public async Task QQ群语音_先二进制上传再msg_type7发送()
    {
        QqHandler handler = new();
        QqOfficialSender sender = await BuildQqSenderAsync(handler);

        SendResult result = await sender.SendAsync(new BotSendRequest
        {
            BotId = BotId,
            RawGroupId = "group_1",
            Content = "你好呀",
            ReplyMsgId = "msg_1",
            MsgSeq = 7,
            Audio = Wav,
            AudioFormat = "wav"
        });

        Assert.True(result.Success);
        List<(string Url, string Body)> sent = [.. handler.Requests.Where(r => !r.Url.Contains("getAppAccessToken"))];
        Assert.Equal(2, sent.Count);

        // 1) 上传二进制：file_type=3 语音，file_data 为 base64
        Assert.Equal("https://api.bot.qq.com/v2/groups/group_1/files", sent[0].Url);
        using (JsonDocument upload = JsonDocument.Parse(sent[0].Body))
        {
            JsonElement root = upload.RootElement;
            Assert.Equal(3, root.GetProperty("file_type").GetInt32());
            Assert.Equal("voice.wav", root.GetProperty("file_name").GetString());
            Assert.Equal(Convert.ToBase64String(Wav), root.GetProperty("file_data").GetString());
            Assert.False(root.GetProperty("srv_send_msg").GetBoolean());
        }

        // 2) 发送语音消息：msg_type=7 + media.file_info，带被动 msg_id 与 msg_seq
        Assert.Equal("https://api.bot.qq.com/v2/groups/group_1/messages", sent[1].Url);
        using (JsonDocument send = JsonDocument.Parse(sent[1].Body))
        {
            JsonElement root = send.RootElement;
            Assert.Equal(7, root.GetProperty("msg_type").GetInt32());
            Assert.Equal("FILE-INFO", root.GetProperty("media").GetProperty("file_info").GetString());
            Assert.Equal("msg_1", root.GetProperty("msg_id").GetString());
            Assert.Equal(7, root.GetProperty("msg_seq").GetInt32());
        }
    }

    [Fact]
    public async Task QQ群语音上传失败_降级为文本()
    {
        QqHandler handler = new()
        {
            Override = url => url.EndsWith("/files", StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("upload failed") }
                : null
        };
        QqOfficialSender sender = await BuildQqSenderAsync(handler);

        SendResult result = await sender.SendAsync(new BotSendRequest
        {
            BotId = BotId,
            RawGroupId = "group_1",
            Content = "语音转文字",
            ReplyMsgId = "msg_1",
            MsgSeq = 8,
            Audio = Wav
        });

        Assert.True(result.Success);
        (string url, string body) = handler.Requests[^1];
        Assert.Equal("https://api.bot.qq.com/v2/groups/group_1/messages", url);
        using JsonDocument doc = JsonDocument.Parse(body);
        Assert.Equal(0, doc.RootElement.GetProperty("msg_type").GetInt32()); // 纯文本
        Assert.Contains("语音转文字", doc.RootElement.GetProperty("content").GetString());
    }

    [Fact]
    public async Task QQ私聊语音_走单聊上传与发送接口()
    {
        QqHandler handler = new();
        QqOfficialSender sender = await BuildQqSenderAsync(handler);

        SendResult result = await sender.SendAsync(new BotSendRequest
        {
            BotId = BotId,
            RawGroupId = "user_abc",
            Content = "私聊语音",
            ReplyMsgId = "c2c_1",
            MsgSeq = 2,
            IsPrivate = true,
            Audio = Wav
        });

        Assert.True(result.Success);
        List<(string Url, string Body)> sent = [.. handler.Requests.Where(r => !r.Url.Contains("getAppAccessToken"))];
        Assert.Equal(2, sent.Count);
        Assert.Equal("https://api.bot.qq.com/v2/users/user_abc/files", sent[0].Url);
        Assert.Equal("https://api.bot.qq.com/v2/users/user_abc/messages", sent[1].Url);
        using JsonDocument doc = JsonDocument.Parse(sent[1].Body);
        Assert.Equal(7, doc.RootElement.GetProperty("msg_type").GetInt32());
        Assert.Equal("FILE-INFO", doc.RootElement.GetProperty("media").GetProperty("file_info").GetString());
    }

    [Fact]
    public async Task QQ语音超过5MB_不上传直接降级文本()
    {
        QqHandler handler = new();
        QqOfficialSender sender = await BuildQqSenderAsync(handler);

        SendResult result = await sender.SendAsync(new BotSendRequest
        {
            BotId = BotId,
            RawGroupId = "group_1",
            Content = "太长了",
            Audio = new byte[5 * 1024 * 1024 + 1]
        });

        Assert.True(result.Success);
        Assert.DoesNotContain(handler.Requests, r => r.Url.EndsWith("/files", StringComparison.Ordinal));
        (string url, string body) = handler.Requests[^1];
        Assert.EndsWith("/messages", url);
        using JsonDocument doc = JsonDocument.Parse(body);
        Assert.Equal(0, doc.RootElement.GetProperty("msg_type").GetInt32());
    }

    // ---------- OneBot ----------

    [Fact]
    public async Task OneBot语音_发送record段base64()
    {
        List<(string Url, string Body)> requests = [];
        ServiceProvider sp = await TestHost.BuildReadyAsync(req =>
        {
            string url = req.RequestUri!.AbsoluteUri;
            requests.Add((url, req.Content?.ReadAsStringAsync().GetAwaiter().GetResult() ?? ""));
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"status":"ok","retcode":0,"data":{"message_id":1}}""", Encoding.UTF8, "application/json")
            };
        });
        await sp.GetRequiredService<BotInstanceStore>().UpsertAsync(new BotInstance
        {
            Id = "ob",
            Name = "OneBot 测试",
            Platform = BotPlatform.OneBot11,
            Enabled = true,
            OneBot = new OneBotConfig
            {
                Http = new OneBotHttpConfig { Enabled = true, ApiUrl = "http://onebot.local:3000" }
            }
        });
        OneBotSender sender = new(sp.GetRequiredService<OneBotManager>(), NullLogger<OneBotSender>.Instance);

        SendResult result = await sender.SendAsync(new BotSendRequest
        {
            BotId = "ob",
            RawGroupId = "123456",
            Content = "语音文本",
            Audio = Wav
        });

        Assert.True(result.Success);
        (string url, string body) = Assert.Single(requests);
        Assert.Equal("http://onebot.local:3000/send_group_msg", url);
        using JsonDocument doc = JsonDocument.Parse(body);
        JsonElement message = doc.RootElement.GetProperty("params").GetProperty("message");
        JsonElement segment = Assert.Single(message.EnumerateArray());
        Assert.Equal("record", segment.GetProperty("type").GetString());
        string file = segment.GetProperty("data").GetProperty("file").GetString()!;
        Assert.StartsWith("base64://", file);
        Assert.Equal(Wav, Convert.FromBase64String(file["base64://".Length..]));
    }

    // ---------- send_voice 工具 ----------

    private static HttpResponseMessage AudioWav()
    {
        ByteArrayContent content = new(Wav);
        content.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private static ToolExecutionContext Context(string replyMsgId = "m1") => new()
    {
        GroupOpenId = "qq:group_1",
        BotId = "qq",
        ReplyMsgId = replyMsgId,
        IsPrivate = false,
        IsAdmin = false,
        AllowProfileUpdate = true
    };

    [Fact]
    public async Task send_voice工具_合成并入队语音任务()
    {
        int ttsCalls = 0;
        ServiceProvider sp = await TestHost.BuildReadyAsync(req =>
        {
            if (req.RequestUri!.AbsolutePath != "/v1/tools/tts") throw new InvalidOperationException("不应请求其它地址：" + req.RequestUri);
            ttsCalls++;
            return AudioWav();
        });
        RuntimeConfig config = sp.GetRequiredService<RuntimeConfig>();
        config.Config.Voice.Enabled = true;
        config.Config.Llm.ApiKey = "sk-test-key";
        SendQueue queue = sp.GetRequiredService<SendQueue>();
        ToolRegistry registry = sp.GetRequiredService<ToolRegistry>();
        new VoiceTools(
            new TtsService(config, sp.GetRequiredService<IHttpClientFactory>(), sp.GetRequiredService<Services.Storage.Database>(), NullLogger<TtsService>.Instance),
            queue, config).Register(registry);

        string result = await registry.ExecuteAsync("send_voice", """{"text":"晚安呀"}""", Context());

        Assert.Contains("已发送", result);
        Assert.Equal(1, ttsCalls);
        SendTask task = Assert.Single(queue.PeekPendingForTest());
        Assert.Equal(Wav, task.Audio);
        Assert.Equal("wav", task.AudioFormat);
        Assert.Equal("晚安呀", task.Content);
        Assert.Equal("[语音] 晚安呀", task.ContextContent);
        Assert.Equal("m1", task.MsgId);
        Assert.Equal("qq", task.BotId);
        Assert.Equal("qq:group_1", task.GroupOpenId);
    }

    [Fact]
    public async Task send_voice工具_合成失败不入队()
    {
        ServiceProvider sp = await TestHost.BuildReadyAsync(_ => new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("""{"error":{"message":"Content Exists Risk"}}""", Encoding.UTF8, "application/json")
        });
        RuntimeConfig config = sp.GetRequiredService<RuntimeConfig>();
        config.Config.Voice.Enabled = true;
        config.Config.Llm.ApiKey = "sk-test-key";
        SendQueue queue = sp.GetRequiredService<SendQueue>();
        ToolRegistry registry = sp.GetRequiredService<ToolRegistry>();
        new VoiceTools(
            new TtsService(config, sp.GetRequiredService<IHttpClientFactory>(), sp.GetRequiredService<Services.Storage.Database>(), NullLogger<TtsService>.Instance),
            queue, config).Register(registry);

        string result = await registry.ExecuteAsync("send_voice", """{"text":"违规内容"}""", Context());

        Assert.Contains("语音发送失败", result);
        Assert.Contains("审核", result);
        Assert.Empty(queue.PeekPendingForTest());
    }

    [Fact]
    public async Task send_voice工具_描述鼓励按聊天内容自主判断()
    {
        ServiceProvider sp = await TestHost.BuildReadyAsync();
        RuntimeConfig config = sp.GetRequiredService<RuntimeConfig>();
        config.Config.Voice.Enabled = true;
        ToolRegistry registry = sp.GetRequiredService<ToolRegistry>();
        new VoiceTools(
            new TtsService(config, sp.GetRequiredService<IHttpClientFactory>(), sp.GetRequiredService<Services.Storage.Database>(), NullLogger<TtsService>.Instance),
            sp.GetRequiredService<SendQueue>(), config).Register(registry);

        ToolDef def = Assert.Single(registry.GetToolDefs(), t => t.Function.Name == "send_voice");
        Assert.Contains("自行判断", def.Function.Description);
        Assert.Contains("晚安", def.Function.Description);
        Assert.Contains("仍用文字", def.Function.Description);
    }

    [Fact]
    public async Task send_voice工具_未开启时不注册()
    {
        ServiceProvider sp = await TestHost.BuildReadyAsync();
        RuntimeConfig config = sp.GetRequiredService<RuntimeConfig>(); // 默认 Voice.Enabled=false
        ToolRegistry registry = sp.GetRequiredService<ToolRegistry>();
        new VoiceTools(
            new TtsService(config, sp.GetRequiredService<IHttpClientFactory>(), sp.GetRequiredService<Services.Storage.Database>(), NullLogger<TtsService>.Instance),
            sp.GetRequiredService<SendQueue>(), config).Register(registry);

        string result = await registry.ExecuteAsync("send_voice", """{"text":"你好"}""", Context());

        Assert.Equal("未知工具：send_voice", result);
        Assert.DoesNotContain("send_voice", registry.GetSchemaJson());
    }
}
