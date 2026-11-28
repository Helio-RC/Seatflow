using System.Text;
using System.Text.RegularExpressions;

namespace SeatFlow.Infrastructure.Utils;

/// <summary>
/// 单元格零宽标记：把"名单内重名学生的消歧下标"以不可见字符写在姓名尾部。
/// 约定：<c>U+2063</c> + 定长 12 位二进制（<c>U+200B</c>=0 / <c>U+2060</c>=1）+ <c>U+2063</c>。
/// 只用于重名格；显示宽度与打印效果不受影响，但复制粘贴会带走不可见字符，
/// 因此任何持久化文本写入前都必须先 <see cref="Strip"/>。
/// </summary>
public static class ZeroWidthMarkCodec
{
    /// <summary>起止哨兵字符。</summary>
    public const char Sentinel = '\u2063';

    /// <summary>二进制位 0。</summary>
    public const char Zero = '\u200B';

    /// <summary>二进制位 1。</summary>
    public const char One = '\u2060';

    private const int Bits = 12;

    private static readonly Regex InvisibleChars = new("[\u200B\u2060\u2063]", RegexOptions.Compiled);

    /// <summary>把下标写进文本尾部。</summary>
    public static string Append(string text, int index)
    {
        var bits = index & ((1 << Bits) - 1);
        var sb = new StringBuilder((text?.Length ?? 0) + Bits + 2);
        sb.Append(text);
        sb.Append(Sentinel);
        for (var i = Bits - 1; i >= 0; i--)
            sb.Append(((bits >> i) & 1) == 1 ? One : Zero);
        sb.Append(Sentinel);
        return sb.ToString();
    }

    /// <summary>剥离所有不可见标记字符（保留首尾空白，语义与归一化不同）。</summary>
    public static string Strip(string? text)
        => string.IsNullOrEmpty(text) ? string.Empty : InvisibleChars.Replace(text, string.Empty);

    /// <summary>从文本尾部读回下标；无标记时返回 false。</summary>
    public static bool TryReadIndex(string? text, out int index)
    {
        index = -1;
        if (string.IsNullOrEmpty(text) || text[^1] != Sentinel) return false;

        var start = text.Length - 1 - Bits - 1;
        if (start < 0 || text[start] != Sentinel) return false;

        var value = 0;
        for (var i = 0; i < Bits; i++)
        {
            var ch = text[start + 1 + i];
            if (ch == One) value = (value << 1) | 1;
            else if (ch == Zero) value <<= 1;
            else return false;
        }

        index = value;
        return true;
    }
}
