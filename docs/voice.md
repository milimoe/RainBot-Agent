# 语音消息（TTS + `send_voice`）

机器人可以发真正的语音条：模型调用 `send_voice({"text":"…"})` → 文字合成 WAV → 按平台发语音消息。

## 为什么选 DeepSeek 官方 TTS

DeepSeek 官方 API 已提供语音合成（`POST https://api.deepseek.com/v1/tools/tts`，详见 [官方指南](https://api-docs.deepseek.com/zh-cn/guides/tts)），与对话共用同一个 API Key，无需再找免费方案：

| 项目 | 说明 |
|---|---|
| 音色 | `stella`（女声，默认）/ `tide`（男声）；语种按文本自动识别（普通话、粤语、英语、日语、韩语等） |
| 输出 | `wav`（24kHz / 16bit / 单声道）或 `pcm`，本项目统一用 `wav`（QQ 官方语音支持 silk/mp3/wav/ogg） |
| 限制 | 单次 ≤ 10000 计费字符、响应体 ≤ 64KiB 请求、最长 30 分钟音频；**不支持语速调节** |
| 计费 | 每 10000 计费字符 3 元（限时 5 折 1.5 元），汉字计 2 字符，其余 1 字符 |
| 并发 | 每账号同时最多 50 个请求，超出返回 429 |
| 常见错误 | `400` 文本未通过内容审核 / 无可朗读文本；`429` 并发超限；`503` 繁忙；`504` 超时 |

如果需要别的音色/厂商，可把 `Voice.Provider` 切到 `openai`，走 OpenAI 兼容的 `POST {Voice.BaseUrl}/audio/speech`（支持 OpenAI TTS、硅基流动 CosyVoice 等），在 WebUI 里填 BaseUrl / API Key / 模型 / 音色即可。

## 配置（WebUI「语音」分组 / `/admin set Voice.<键>`）

| 键 | 默认 | 说明 |
|---|---|---|
| `Voice.Enabled` | `false` | 总开关。**启动时注册工具**：开启后需重启才会出现 `send_voice` 工具；关闭时不占工具位 |
| `Voice.Provider` | `deepseek` | `deepseek` = 官方接口（复用 `Llm.ApiKey`）；`openai` = OpenAI 兼容接口 |
| `Voice.DeepSeekVoice` | `stella` | `stella` 女声 / `tide` 男声（包含「男」字的写法也映射到 tide） |
| `Voice.BaseUrl` | `https://api.openai.com/v1` | 仅 `Provider=openai`：兼容接口基址（含版本号），如 `https://api.siliconflow.cn/v1` |
| `Voice.ApiKey` | 空 | 仅 `Provider=openai`：第三方 API Key（WebUI 密码框，日志隐藏） |
| `Voice.Model` | `tts-1` | 仅 `Provider=openai`：模型名，如 `tts-1` / `gpt-4o-mini-tts` / `FunAudioLLM/CosyVoice2-0.5B` |
| `Voice.VoiceName` | `alloy` | 仅 `Provider=openai`：音色名，如 `alloy` / `FunAudioLLM/CosyVoice2-0.5B:alex` |
| `Voice.MaxChars` | `120` | 单条语音字数上限（超出返回错误让模型缩短，不静默截断） |
| `Voice.DailyLimit` | `100` | 每日语音合成次数上限（本地日期跨天重置；`0` = 不限制），计数存在 `search_usage` 表键 `voice` |

环境变量方式：`Rain__Voice__Enabled=true`、`Rain__Llm__ApiKey=sk-…`（DeepSeek 后端复用 LLM Key）；OpenAI 兼容后端另设 `Rain__Voice__ApiKey=sk-…`。

### 启用步骤

1. WebUI「配置 → 语音」打开「语音消息（send_voice）」并保存；
2. 默认 `Provider=deepseek` 时确认 `Llm.ApiKey` 已配置即可；用第三方则把 Provider 改 `openai` 并填 BaseUrl / ApiKey / Model / VoiceName；
3. 重启服务（工具在启动时注册）；
4. 群里对机器人说「发条语音说晚安」验证。

## 触发方式（模型自主）

**没有概率、关键词表、冷却或场景门槛**：是否发语音完全由模型根据聊天内容自行判断，只在 `send_voice` 工具描述里给出判断指引（开启语音后随工具 Schema 进入上下文）：

- 被要求发语音、用声音回答、念一句时使用；
- 其他时候只要这句话用声音说比打字更自然（道晚安、安慰哄人、撒娇卖萌、道谢、短句等），也可以主动发；
- 纯信息问答、查资料结果、需要分点或较长的说明仍用文字，别为了发而发、别连续刷语音。

模型调用并发出语音后，工具结果会提示「已发送、无需说明、无补充可输出 `(empty)` 结束」，避免再补一句「我发语音啦」或重复同一段文字；若模型还想用文字补充，正常输出即可（文字会作为回复发送）。

## 发送链路

- 模型调用 `send_voice` → `TtsService` 合成 WAV（朗读前清理 Markdown、代码块与多余空白）→ 作为一条独立消息入发送队列（带本轮被动 `msg_id` / `msg_seq`，不占主动消息额度）。
- 语音内容以 `[语音] …` 写入模型历史，模型知道自己说过这段；WebUI 聊天记录显示文本。
- **QQ 官方**：`POST /v2/groups/{group_openid}/files`（或单聊 `/v2/users/{openid}/files`）传 `file_type=3`、`file_name`、`file_data`（base64，5MB 上限），拿到 `file_info` 后 `POST …/messages` 发 `msg_type=7` + `media.file_info`。上传或发送失败自动降级为文本发送原句，并记 Warn 日志。
- **OneBot11**：发 `record` 消息段，`file` 为 `base64://<WAV>`（NapCat / LLOneBot 等实现会自行转码；是否可用取决于 OneBot 实现）。
- 语音合成失败（文本太长、内容审核、额度用完、网络/鉴权错误）时工具返回原因，模型可改写或改发文字，不发送任何语音。

## 成本与防护

- 默认每日上限 100 次（`Voice.DailyLimit`），按服务器本地日期重置；超限直接返回错误不再请求 TTS。
- 单条文本超过 `Voice.MaxChars` 直接报错（不截断，保证模型知道要缩短）。
- 音频超过 5MB（QQ 二进制直传上限）直接拒收/降级文本。
- 失败响应不写进日志原文，只记状态码与错误摘要；`Voice.ApiKey` 在设置日志里隐藏。

## 测试覆盖

`Tests/VoiceTtsTests.cs`（19 例）：两种后端的请求地址/鉴权/请求体、音色归一、审核 400 与 429 错误翻译、文本超长、每日上限、开关关闭、5MB 超限、朗读前文本清理。
`Tests/VoiceSendTests.cs`（9 例）：QQ 群语音上传+`msg_type=7`、上传失败降级文本、私聊语音走单聊接口、超 5MB 降级、OneBot `record` base64 段、`send_voice` 工具入队字段（`[语音]` 历史、`MsgId`、BotId）、合成失败不入队、工具描述包含自主判断指引、未开启时不注册工具。
