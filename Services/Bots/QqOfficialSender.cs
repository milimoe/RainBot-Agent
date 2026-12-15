using RainBot.Models;
using RainBot.Services.QQ;

namespace RainBot.Services.Bots;

/// <summary>
/// QQ 官方平台发送器：把平台无关请求渲染为官方 API 调用。
/// 多实例下凭据按实例取（每个实例有自己的 AppId/Secret）。
/// </summary>
public class QqOfficialSender(QQBotService qqBotService, BotInstanceStore store, ILogger<QqOfficialSender> logger) : IBotSender
{
    private readonly QQBotService _qqBotService = qqBotService;
    private readonly BotInstanceStore _store = store;
    private readonly ILogger<QqOfficialSender> _logger = logger;

    public BotPlatform Platform => BotPlatform.QqOfficial;

    public async Task<SendResult> SendAsync(BotSendRequest request)
    {
        QqOfficialConfig? credentials = _store.Get(request.BotId)?.Qq;

        // 语音消息：上传二进制（file_type=3）→ msg_type=7 发送；失败降级为原文本，不让语音把回复吞掉
        if (request.Audio is { Length: > 0 })
        {
            return await SendVoiceAsync(request, credentials);
        }

        // C2C 私聊：官方不支持发送图片，OSM 梗图等自动降级纯文本
        if (request.IsPrivate)
        {
            if (!string.IsNullOrWhiteSpace(request.ImageUrl))
            {
                _logger.LogInformation("实例 {BotId} 私聊不支持图片，已降级为纯文本发送", request.BotId);
            }
            string c2cContent = BuildContent(request);
            return request.Markdown
                ? await _qqBotService.SendC2CMarkdownAsync(request.RawGroupId, c2cContent, request.ReplyMsgId, request.MsgSeq, credentials)
                : await _qqBotService.SendC2CTextAsync(request.RawGroupId, c2cContent, request.ReplyMsgId, request.MsgSeq, credentials);
        }

        string content = BuildContent(request);

        if (!string.IsNullOrWhiteSpace(request.ImageUrl))
        {
            return await SendImageAsync(request, credentials);
        }

        return request.Markdown
            ? await _qqBotService.SendGroupMarkdownAsync(request.RawGroupId, content, request.ReplyMsgId, request.MsgSeq, credentials)
            : await _qqBotService.SendGroupTextAsync(request.RawGroupId, content, request.ReplyMsgId, request.MsgSeq, credentials);
    }

    /// <summary>
    /// 发送语音：官方富媒体规定语音 file_type=3（支持 silk/mp3/wav/ogg），二进制直传上限 5MB；
    /// 群聊与单聊上传接口隔离。任一环节失败都降级为文本（request.Content），并记录原因。
    /// </summary>
    private async Task<SendResult> SendVoiceAsync(BotSendRequest request, QqOfficialConfig? credentials)
    {
        const int maxUploadBytes = 5 * 1024 * 1024;
        string format = string.IsNullOrWhiteSpace(request.AudioFormat) ? "wav" : request.AudioFormat.Trim().TrimStart('.').ToLowerInvariant();
        if (request.Audio!.Length > maxUploadBytes)
        {
            _logger.LogWarning("实例 {BotId} 语音超过 5MB 二进制直传上限（{Bytes} 字节），降级为文本", request.BotId, request.Audio.Length);
            return await SendTextFallbackAsync(request, credentials);
        }
        string fileName = "voice." + format;
        UploadMediaResult upload = request.IsPrivate
            ? await _qqBotService.UploadUserMediaBytesAsync(request.RawGroupId, 3, request.Audio, fileName, credentials)
            : await _qqBotService.UploadGroupMediaBytesAsync(request.RawGroupId, 3, request.Audio, fileName, credentials);
        if (string.IsNullOrEmpty(upload.Error) && !string.IsNullOrEmpty(upload.FileInfo))
        {
            SendResult sent = request.IsPrivate
                ? await _qqBotService.SendC2CMediaAsync(request.RawGroupId, upload.FileInfo, request.ReplyMsgId, request.MsgSeq, credentials)
                : await _qqBotService.SendGroupMediaAsync(request.RawGroupId, upload.FileInfo, request.ReplyMsgId, request.MsgSeq, credentials);
            if (sent.Success)
            {
                return sent;
            }
            _logger.LogWarning("QQ 官方语音消息发送失败（{Error}），降级为文本", sent.Error);
            return await SendTextFallbackAsync(request, credentials);
        }
        _logger.LogWarning("QQ 官方语音上传失败（{Error}），降级为文本", upload.Error);
        return await SendTextFallbackAsync(request, credentials);
    }

    private async Task<SendResult> SendTextFallbackAsync(BotSendRequest request, QqOfficialConfig? credentials)
    {
        string content = BuildContent(request);
        if (request.IsPrivate)
        {
            return await _qqBotService.SendC2CTextAsync(request.RawGroupId, content, request.ReplyMsgId, request.MsgSeq, credentials);
        }
        return await _qqBotService.SendGroupTextAsync(request.RawGroupId, content, request.ReplyMsgId, request.MsgSeq, credentials);
    }

    /// <summary>@ 语义在官方平台是文本标签 &lt;@!openid&gt;</summary>
    private static string BuildContent(BotSendRequest request)
        => string.IsNullOrWhiteSpace(request.AtUserId) ? request.Content : $"<@!{request.AtUserId}> {request.Content}";

    private async Task<SendResult> SendImageAsync(BotSendRequest request, QqOfficialConfig? credentials)
    {
        if (string.IsNullOrWhiteSpace(request.ImageUrl))
        {
            return SendResult.Fail("图片地址为空", retryable: false);
        }
        UploadMediaResult upload = await _qqBotService.UploadGroupMediaAsync(request.RawGroupId, 1, request.ImageUrl, credentials);
        if (string.IsNullOrEmpty(upload.Error) && !string.IsNullOrEmpty(upload.FileInfo))
        {
            return await _qqBotService.SendGroupImageAsync(request.RawGroupId, upload.FileInfo, request.ReplyMsgId, credentials);
        }
        _logger.LogWarning("QQ 官方图片上传失败，降级为文本：{Error}", upload.Error);
        return await _qqBotService.SendGroupTextAsync(request.RawGroupId, BuildContent(request), request.ReplyMsgId, request.MsgSeq, credentials);
    }
}
