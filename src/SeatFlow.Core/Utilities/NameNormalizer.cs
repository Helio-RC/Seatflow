using System.Text.RegularExpressions;

namespace SeatFlow.Core.Utilities;

/// <summary>
/// 人员姓名归一化：导出端（判断重名）与导入端（匹配名单）必须用同一口径，
/// 否则「张三」与「张三 」（尾空格）这类输入在导出时不判定为重名、导入时却被归一成同一人。
/// </summary>
public static partial class NameNormalizer
{
    /// <summary>去掉首尾空白、全角空格转半角、剥离零宽标记字符。</summary>
    public static string Normalize(string? text)
        => string.IsNullOrEmpty(text)
            ? string.Empty
            : InvisibleChars().Replace(text.Replace('\u3000', ' ').Trim(), string.Empty);

    [GeneratedRegex("[\u200B\u2060\u2063]")]
    private static partial Regex InvisibleChars();
}
