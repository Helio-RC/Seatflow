using System.Globalization;
using System.Text;
using FluentAssertions;
using SeatFlow.Presentation.Avalonia.Helpers;

namespace SeatFlow.Presentation.Tests;

/// <summary>
/// 工作台空态提示的数据层：inline i18n 语言回退、图标解析、占位符替换、容错。
/// </summary>
public class TipCatalogTests
{
    private static Stream Json(string body) => new MemoryStream(Encoding.UTF8.GetBytes(body));

    /// <summary>在指定 UI 文化下执行，结束后还原。</summary>
    private static T WithCulture<T>(string culture, Func<T> action)
    {
        var original = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo(culture);
            return action();
        }
        finally
        {
            CultureInfo.CurrentUICulture = original;
        }
    }

    [Fact]
    public void Load_FromEmbeddedResource_ReturnsTips()
    {
        var tips = TipCatalog.Load();

        tips.Should().NotBeEmpty("工作台空态提示由 Data/tips.json 定义");
        tips.Select(t => t.Id).Should().OnlyHaveUniqueItems("id 用于稳定标识，不能重复");
        tips.Should().OnlyContain(t => !string.IsNullOrWhiteSpace(t.Text));
    }

    /// <summary>
    /// 数据驱动校验：tips.json 里**声明了**的图标名都必须能解析成 FluentIcons 枚举成员。
    /// icon 是可选的（契约允许纯文字提示），所以只校验声明了的那些，不能要求每条都有。
    /// </summary>
    [Fact]
    public void TipsJson_EveryDeclaredIconNameParses()
    {
        using var stream = typeof(TipCatalog).Assembly.GetManifestResourceStream(TipCatalog.ResourceName);
        stream.Should().NotBeNull();

        using var doc = System.Text.Json.JsonDocument.Parse(stream!);
        var declared = doc.RootElement.GetProperty("tips").EnumerateArray()
            .Where(t => t.ValueKind == System.Text.Json.JsonValueKind.Object
                        && t.TryGetProperty("icon", out var icon)
                        && icon.ValueKind == System.Text.Json.JsonValueKind.String)
            .Select(t => t.GetProperty("icon").GetString()!)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .ToArray();

        declared.Should().NotBeEmpty("当前 tips.json 的每条提示都带图标");

        var unparsable = declared.Where(name => !ParsesToDefinedIcon(name)).ToArray();
        unparsable.Should().BeEmpty("tips.json 声明的图标名必须能解析成 FluentIcons 枚举成员");
    }

    private static bool ParsesToDefinedIcon(string name)
        => !int.TryParse(name, out _)
           && Enum.TryParse<FluentIcons.Common.Icon>(name, ignoreCase: true, out var parsed)
           && Enum.IsDefined(parsed);

    [Fact]
    public void Parse_SkipsNonObjectEntry_ButKeepsTheRest()
    {
        var tips = TipCatalog.Parse(Json("""
            { "tips": [ "手误写成字符串", { "id": "ok", "text": { "zh-CN": "正常" } } ] }
            """));

        tips.Should().ContainSingle("一条手误不应吞掉整份提示数据");
        tips[0].Id.Should().Be("ok");
    }

    [Fact]
    public void Parse_NumericIconName_IsRejected()
    {
        var tips = TipCatalog.Parse(Json("""
            { "tips": [ { "id": "a", "icon": "12", "text": { "zh-CN": "数字图标" } } ] }
            """));

        tips[0].Icon.Should().BeNull("Enum.TryParse 会把 \"12\" 静默当成第 12 个枚举成员，必须先挡掉");
    }

    [Fact]
    public void Parse_ResolvesExactCultureFirst()
    {
        const string json = """
            { "tips": [ { "id": "a", "text": { "zh-CN": "中文", "en-US": "English" } } ] }
            """;

        WithCulture("en-US", () => TipCatalog.Parse(Json(json))[0].Text).Should().Be("English");
        WithCulture("zh-CN", () => TipCatalog.Parse(Json(json))[0].Text).Should().Be("中文");
    }

    [Fact]
    public void Parse_FallsBackToLanguagePrefixThenZhCn()
    {
        const string json = """
            { "tips": [ { "id": "a", "text": { "zh-CN": "中文", "en-US": "English" } } ] }
            """;

        // en-GB → 无精确匹配 → 前缀 en → 命中 en-US
        WithCulture("en-GB", () => TipCatalog.Parse(Json(json))[0].Text).Should().Be("English");
        // ja-JP → 精确/前缀都不命中 → 回退 zh-CN
        WithCulture("ja-JP", () => TipCatalog.Parse(Json(json))[0].Text).Should().Be("中文");
    }

    [Fact]
    public void Parse_IsCaseInsensitiveOnCultureKeys()
    {
        const string json = """
            { "tips": [ { "id": "a", "text": { "ZH-cn": "中文" } } ] }
            """;

        WithCulture("zh-CN", () => TipCatalog.Parse(Json(json))[0].Text).Should().Be("中文");
    }

    [Fact]
    public void Parse_KeepsEntryWithoutIcon()
    {
        var tips = TipCatalog.Parse(Json("""
            { "tips": [ { "id": "a", "text": { "zh-CN": "无图标" } } ] }
            """));

        tips.Should().ContainSingle();
        tips[0].Icon.Should().BeNull();
    }

    [Fact]
    public void Parse_UnknownIconName_KeepsEntryButDropsIcon()
    {
        var tips = TipCatalog.Parse(Json("""
            { "tips": [ { "id": "a", "icon": "NotARealIcon", "text": { "zh-CN": "坏图标" } } ] }
            """));

        tips.Should().ContainSingle("图标写错不应吞掉整条提示");
        tips[0].Icon.Should().BeNull();
    }

    [Fact]
    public void Parse_ParsesKnownIconName()
    {
        var tips = TipCatalog.Parse(Json("""
            { "tips": [ { "id": "a", "icon": "ArrowSync", "text": { "zh-CN": "长按" } } ] }
            """));

        tips[0].Icon.Should().Be(FluentIcons.Common.Icon.ArrowSync);
    }

    [Fact]
    public void Parse_DropsEntryWithNoUsableText()
    {
        var tips = TipCatalog.Parse(Json("""
            { "tips": [
                { "id": "empty", "text": { "zh-CN": "   ", "en-US": "" } },
                { "id": "ok", "text": { "zh-CN": "有内容" } }
            ] }
            """));

        tips.Should().ContainSingle();
        tips[0].Id.Should().Be("ok");
    }

    [Fact]
    public void Parse_WithoutTipsArray_ReturnsEmpty()
    {
        TipCatalog.Parse(Json("""{ "version": "1.0" }""")).Should().BeEmpty();
    }

    [Fact]
    public void ApplyPlaceholders_ReplacesVersionAndTime()
    {
        var now = new DateTimeOffset(2026, 11, 28, 14, 32, 0, TimeSpan.FromHours(8));

        var text = WithCulture("zh-CN",
            () => TipCatalog.ApplyPlaceholders("SeatFlow {appVersion} · {time}", "9.9.9", now));

        text.Should().Be("SeatFlow 9.9.9 · 14:32");
    }

    [Fact]
    public void ApplyPlaceholders_LeavesUnknownPlaceholderUntouched()
    {
        var text = TipCatalog.ApplyPlaceholders("你好 {userName}", "1.0", DateTimeOffset.Now);

        text.Should().Be("你好 {userName}", "未知占位符原样保留，便于在界面上直接看到拼写错误");
    }

    [Fact]
    public void ApplyPlaceholders_EmptyTemplate_ReturnsAsIs()
    {
        TipCatalog.ApplyPlaceholders("", "1.0", DateTimeOffset.Now).Should().BeEmpty();
    }

    [Fact]
    public void LoadedTips_HaveNoUnresolvedKnownPlaceholder()
    {
        var rendered = TipCatalog.Load()
            .Select(t => TipCatalog.ApplyPlaceholders(t.Text, "1.0", DateTimeOffset.Now))
            .ToArray();

        rendered.Should().OnlyContain(
            t => !t.Contains(TipCatalog.AppVersionToken) && !t.Contains(TipCatalog.TimeToken));
    }
}
