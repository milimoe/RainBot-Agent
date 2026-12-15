using System.Text.Json.Nodes;
using RainBot.Services.Bots;
using RainBot.Services.Config;
using RainBot.Services.Tools;
using RainBot.Services.Trigger;

namespace RainBot.Services.Voice;

/// <summary>
/// send_voice 工具：把一句话合成语音并作为语音消息发送（独立于文本回复）。
/// 仅在 Voice.Enabled=true 时注册（与 open_page 一致，启动时注册，改配置需重启）。
/// 语音作为额外一条消息入发送队列：带本轮被动 msg_id，语音失败由平台发送器降级为文字。
/// </summary>
public sealed class VoiceTools(TtsService tts, SendQueue queue, RuntimeConfig config)
{
    private readonly TtsService _tts = tts;
    private readonly SendQueue _queue = queue;
    private readonly RuntimeConfig _config = config;

    public void Register(ToolRegistry registry)
    {
        if (!_config.Config.Voice.Enabled) return;
        int maxChars = Math.Clamp(_config.Config.Voice.MaxChars, 10, 1000);
        registry.RegisterExternal("send_voice",
            $"把一句话合成语音，作为一条语音消息直接发到当前聊天（真人语音条）。" +
            $"是否发语音由你根据聊天内容自行判断，不必等别人明确要求：被要求发语音/用声音回答时当然要用，" +
            $"其他时候只要这句话用声音说比打字更自然（如道晚安、安慰哄人、撒娇卖萌、道谢、念一句短句），也可以主动发。" +
            $"纯信息问答、查资料结果、需要分点或较长的说明仍用文字，别为了发而发、别连续刷语音。" +
            $"text 要口语化，不超过 {maxChars} 字；语音发出后不要再用文字重复同一段话，也不要重复调用本工具。",
            new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["text"] = new JsonObject { ["type"] = "string", ["description"] = $"要朗读成语音的文字（口语化，不超过 {maxChars} 字）" }
                },
                ["required"] = new JsonArray("text")
            });
        registry.RegisterExecutor("send_voice", async (arguments, context) =>
        {
            JsonNode? value = ToolRegistry.ParseArguments(arguments)?["text"];
            string text = value is JsonValue json && json.TryGetValue<string>(out string? raw) ? raw.Trim() : "";
            if (text.Length == 0) return "参数 text 不能为空。";

            TtsResult result = await _tts.SynthesizeAsync(text);
            if (!result.Ok) return $"语音发送失败：{result.Error}";

            string botId = context.BotId.Length > 0 ? context.BotId : BotKeys.GetBotId(context.GroupOpenId);
            await _queue.EnqueueAsync(new SendTask
            {
                BotId = botId,
                GroupOpenId = context.GroupOpenId,
                IsPrivate = context.IsPrivate,
                MsgId = context.ReplyMsgId,
                Content = text,
                // 语音内容同样进模型历史，标上 [语音] 让模型知道自己说过这段
                ContextContent = $"[语音] {text}",
                Audio = result.Audio,
                AudioFormat = "wav"
            });
            return "语音已发送，对方已收到语音条。无需再说明「我发了语音」；如没有别的补充，本轮直接输出 (empty) 结束，不要再用文字重复这段内容或重复调用 send_voice。";
        });
    }
}
