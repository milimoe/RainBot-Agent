using System.Text.RegularExpressions;

namespace RainBot.Services.Workflow;

/// <summary>
/// 「这轮不说话」的模型输出识别与清理。
/// 约定的空内容哨兵是 (empty) / （空），但模型常自由发挥成「（本条无需回复，保持安静。）」「（本轮结束）」等
/// 括号说明句；若直接当回复发出去，群里就会冒出这种元说明消息。本类统一处理：
/// - <see cref="IsSilent"/>：整段文本只是哨兵或括号元说明（允许代码块/引号/加粗包裹与句尾标点）→ 视为无内容；
/// - <see cref="StripTrailing"/>：去掉末尾或独立分段里的「无需回复 / 保持安静 / 本轮结束」类括号元说明，
///   保留前面的真实内容；清理后为空则整段丢弃。只认括号包住的整句，不会误伤「（笑）」「（思考中）」等正常语气。
/// </summary>
public static partial class SilenceMarker
{
    /// <summary>两端可比配剥离的包裹字符（空白、Markdown 强调、引号、代码块反引号）</summary>
    private static readonly char[] WrapperChars =
        [' ', '\t', '\r', '\n', '\u3000', '`', '"', '\'', '“', '”', '‘', '’', '*', '_', '~', '#', '>'];

    /// <summary>句子两端可忽略的标点</summary>
    private static readonly char[] EdgePunctuation =
        [' ', '\t', '\r', '\n', '\u3000', '。', '．', '.', '！', '!', '？', '?', '～', '~', '，', ',', '、', '…', '；', ';', '：', ':', '—', '-'];

    /// <summary>去掉空白与标点后完全相等的元说明短语（只在括号内判定，避免误伤正常闲聊）</summary>
    private static readonly HashSet<string> SilentPhrases = new(StringComparer.OrdinalIgnoreCase)
    {
        "空", "空内容", "空回复", "无回复", "暂无回复", "没有回复", "无话可说", "没有想说的", "没有要说的", "暂无内容",
        "无需回复", "不需要回复", "不用回复", "不必回复", "不回复", "无需回应", "不用回应", "无需理会",
        "跳过", "略过", "保持安静", "保持沉默", "静默", "不说话", "不发言", "不接话", "不插嘴",
        "本轮结束", "本轮对话结束", "本轮回复结束", "发言结束", "回复结束", "回合结束", "本轮完毕", "本轮无需回复", "结束", "完毕"
    };

    /// <summary>整段文本是否只是「不说话 / 本轮到结束」的哨兵或括号元说明。</summary>
    public static bool IsSilent(string? text)
    {
        string t = Unwrap(text);
        if (t.Length == 0) return false;
        string bare = TrimEdge(t);
        if (bare.Length == 0) return false;
        if (IsLiteralSentinel(bare)) return true;

        MatchCollection groups = BracketGroup().Matches(t);
        if (groups.Count == 0) return false;
        // 括号外还有真实文字时不算整段沉默（由 StripTrailing 只剥末尾元说明）
        string remainder = TrimEdge(BracketGroup().Replace(t, ""));
        if (remainder.Length > 0) return false;
        foreach (Match group in groups)
        {
            if (!IsSilentPhrase(UnwrapBracket(group.Value))) return false;
        }
        return true;
    }

    /// <summary>
    /// 去掉文本末尾的「无需回复 / 保持安静 / 本轮结束」类括号元说明（可连续多个）；
    /// 整段都是元说明时返回空串，调用方据此丢弃该段 / 静默。
    /// </summary>
    public static string StripTrailing(string? text)
    {
        string t = (text ?? "").Trim();
        if (t.Length == 0) return "";
        if (IsSilent(t)) return "";
        while (true)
        {
            string trimmed = t.TrimEnd(EdgePunctuation);
            Match match = TrailingBracketGroup().Match(trimmed);
            if (!match.Success) break;
            if (!IsSilentPhrase(UnwrapBracket(match.Value))) break;
            t = trimmed[..match.Index].Trim();
            if (t.Length == 0) return "";
        }
        return t;
    }

    /// <summary>约定的固定哨兵： (empty) / （empty） / [empty] / 【empty】 / (空) / （空） / [空] / 【空】 / empty</summary>
    private static bool IsLiteralSentinel(string bare)
    {
        string s = bare.Trim().ToLowerInvariant();
        return s is "(empty)" or "（empty）" or "[empty]" or "【empty】" or "empty"
            or "(空)" or "（空）" or "[空]" or "【空】";
    }

    private static string Unwrap(string? text)
    {
        string t = (text ?? "").Trim();
        for (int i = 0; i < 4; i++)
        {
            string previous = t;
            t = CodeFence().Replace(t, "$1").Trim();
            t = t.Trim(WrapperChars);
            if (t == previous) break;
        }
        return t;
    }

    private static string TrimEdge(string text) => text.Trim().Trim(EdgePunctuation).Trim();

    private static string UnwrapBracket(string group)
        => group.Length >= 2 ? group[1..^1].Trim() : "";

    private static bool IsSilentPhrase(string inner)
    {
        string norm = NormalizePhrase(inner).ToLowerInvariant();
        if (norm.Length == 0) return false;
        if (SilentPhrases.Contains(norm)) return true;
        if (norm.Length > 24) return false;
        return NoReplyPattern().IsMatch(norm)
            || QuietPattern().IsMatch(norm)
            || RoundEndPattern().IsMatch(norm)
            || SkipPattern().IsMatch(norm)
            || NoContentPattern().IsMatch(norm);
    }

    /// <summary>去掉空白与标点，只留下文字用于匹配</summary>
    private static string NormalizePhrase(string inner)
        => new(inner.Where(ch => !char.IsWhiteSpace(ch) && Array.IndexOf(EdgePunctuation, ch) < 0
            && ch is not ('（' or '）' or '(' or ')' or '【' or '】' or '[' or ']')).ToArray());

    [GeneratedRegex(@"^```[^\n]*\r?\n?([\s\S]*?)\r?\n?```$", RegexOptions.None, 100)]
    private static partial Regex CodeFence();

    [GeneratedRegex(@"[（(【\[][^（()）【】\[\]]*[）)】\]]", RegexOptions.None, 100)]
    private static partial Regex BracketGroup();

    [GeneratedRegex(@"[（(【\[][^（()）【】\[\]]*[）)】\]]$", RegexOptions.None, 100)]
    private static partial Regex TrailingBracketGroup();

    /// <summary>「（本条）无需/不用/不要回复（保持安静）」类</summary>
    [GeneratedRegex(@"^(本条|这条|此条|该条|这则|本消息|此消息|当前消息|本句话|本轮|这轮|此轮|这一轮|本回合|本次)?(无需|不需要|不用|不必|没必要|无须|不要|不|别)(再)?(回复|回应|回话|接话|说话|发言|插嘴|开口|理会|回答)(保持安静|保持沉默|安静|沉默|静默)?(啦|了|哦|呀|喔|的|就好|即可|就行|吧)*$", RegexOptions.None, 100)]
    private static partial Regex NoReplyPattern();

    /// <summary>「保持安静 / 保持沉默 / 静默」类</summary>
    [GeneratedRegex(@"^(请|先|暂时)?(保持|维持)?(安静|沉默|静默)(就好|即可|就行|吧|啦|了|一下)?$", RegexOptions.None, 100)]
    private static partial Regex QuietPattern();

    /// <summary>「本轮结束 / 回复完毕 / 到此结束」类</summary>
    [GeneratedRegex(@"^(本轮|这轮|此轮|这一轮|本回合|本次|这次)?(回复|发言|对话|回答|交流|聊天)?(到此)?(结束|完毕|完成)(啦|了|哦|吧)*$", RegexOptions.None, 100)]
    private static partial Regex RoundEndPattern();

    /// <summary>「跳过 / 略过本轮」类</summary>
    [GeneratedRegex(@"^(本轮|这次)?(跳过|略过)(本轮|这次|回复|发言)?$", RegexOptions.None, 100)]
    private static partial Regex SkipPattern();

    /// <summary>「无话可说 / 没有想说的 / 暂无内容」类（不匹配裸的「没有」「无」）</summary>
    [GeneratedRegex(@"^(暂时|暂无|目前|没有|无)(要说的|可说的|可回复的|话可说|想说的|回复|回应|内容)(了|啦)*$", RegexOptions.None, 100)]
    private static partial Regex NoContentPattern();
}
