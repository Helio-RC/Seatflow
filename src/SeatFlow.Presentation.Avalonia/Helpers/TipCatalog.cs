using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using FluentIcons.Common;
using Microsoft.Extensions.Logging;

namespace SeatFlow.Presentation.Avalonia.Helpers;

/// <summary>工作台空态提示条目（文案已按当前 UI 文化本地化，占位符尚未替换）。</summary>
/// <param name="Id">稳定标识（埋点 / 下线单条时使用）。</param>
/// <param name="Text">已本地化文案，可能仍含 <c>{appVersion}</c> / <c>{time}</c> 占位符。</param>
/// <param name="Icon">图标；未声明或无法识别时为 <c>null</c>。</param>
public sealed record TipItem(string Id, string Text, Icon? Icon);

/// <summary>
/// 工作台空态提示的读取与格式化。
/// <para>
/// 数据源是嵌入资源 <c>Data/tips.json</c>：单数组 + 内联 i18n（<c>text</c> 为语言 → 文案的字典），
/// 与策略 manifest 同机制，语言回退直接复用 <see cref="LocalizeHelper.Resolve"/>。
/// </para>
/// <para>
/// 容错策略：文件缺失 / 解析失败 → 返回空列表（调用方回退到 resx 原文案）；
/// 单条文案全语言为空 → 丢弃该条；图标名无法识别 → 该条无图标（不丢整条）。
/// </para>
/// </summary>
public static class TipCatalog
{
    /// <summary>嵌入资源名（csproj 中以 <c>Data\tips.json</c> 登记）。</summary>
    internal const string ResourceName = "SeatFlow.Presentation.Avalonia.Data.tips.json";

    /// <summary>应用版本占位符。</summary>
    public const string AppVersionToken = "{appVersion}";

    /// <summary>当前本地时间占位符。</summary>
    public const string TimeToken = "{time}";

    /// <summary>读取并本地化全部提示；任何失败都退化为空列表，不抛出。</summary>
    public static IReadOnlyList<TipItem> Load(ILogger? logger = null)
    {
        try
        {
            using var stream = typeof(TipCatalog).Assembly.GetManifestResourceStream(ResourceName);
            if (stream is null)
            {
                logger?.LogWarning("无法加载 tips.json 嵌入资源");
                return [];
            }

            return Parse(stream, logger);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "解析 tips.json 失败");
            return [];
        }
    }

    /// <summary>解析 tips.json 内容（供测试直接喂数据）。</summary>
    internal static IReadOnlyList<TipItem> Parse(Stream stream, ILogger? logger = null)
    {
        using var doc = JsonDocument.Parse(stream);
        if (doc.RootElement.ValueKind != JsonValueKind.Object
            || !doc.RootElement.TryGetProperty("tips", out var tipsElement)
            || tipsElement.ValueKind != JsonValueKind.Array)
        {
            logger?.LogWarning("tips.json 缺少 tips 数组");
            return [];
        }

        var result = new List<TipItem>();
        foreach (var element in tipsElement.EnumerateArray())
        {
            // 非对象条目（如误写成字符串）跳过即可，不能让一条手误吞掉整份提示数据。
            if (element.ValueKind != JsonValueKind.Object)
            {
                logger?.LogWarning("tips.json 存在非对象条目（{Kind}），已跳过", element.ValueKind);
                continue;
            }

            var id = ReadString(element, "id");
            var text = LocalizeHelper.Resolve(ReadTextMap(element));

            if (string.IsNullOrWhiteSpace(text))
            {
                logger?.LogWarning("tips.json 条目 {TipId} 缺少可用文案，已跳过", id);
                continue;
            }

            result.Add(new TipItem(id, text, ResolveIcon(ReadString(element, "icon"), id, logger)));
        }

        return result;
    }

    /// <summary>
    /// 替换 <c>{appVersion}</c> 与 <c>{time}</c>；未知占位符原样保留，
    /// 便于编写者在界面上直接看到拼写错误。
    /// </summary>
    /// <param name="template">原始文案。</param>
    /// <param name="appVersion">当前应用版本。</param>
    /// <param name="now">当前时刻（本地时区）。每次轮换重算，避免显示过期时间。</param>
    public static string ApplyPlaceholders(string template, string appVersion, DateTimeOffset now)
    {
        if (string.IsNullOrEmpty(template))
            return template;

        var localTime = now.ToString("t", CultureInfo.CurrentUICulture);
        return template
            .Replace(AppVersionToken, appVersion, StringComparison.Ordinal)
            .Replace(TimeToken, localTime, StringComparison.Ordinal);
    }

    private static string ReadString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    /// <summary>读取内联 i18n 字典（跳过空值），大小写不敏感以便兼容 <c>zh-cn</c> 之类写法。</summary>
    private static Dictionary<string, string> ReadTextMap(JsonElement element)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!element.TryGetProperty("text", out var textElement) || textElement.ValueKind != JsonValueKind.Object)
            return map;

        foreach (var property in textElement.EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.String)
                continue;

            var value = property.Value.GetString();
            if (!string.IsNullOrWhiteSpace(value))
                map[property.Name] = value;
        }

        return map;
    }

    private static Icon? ResolveIcon(string name, string tipId, ILogger? logger)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;

        // Enum.TryParse 会把 "12" 这类数字字符串静默解析成第 12 个枚举成员，先挡掉。
        if (int.TryParse(name, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
        {
            logger?.LogWarning("tips.json 条目 {TipId} 的图标 {IconName} 不是合法图标名，已忽略图标", tipId, name);
            return null;
        }

        if (Enum.TryParse<Icon>(name, ignoreCase: true, out var icon) && Enum.IsDefined(icon))
            return icon;

        logger?.LogWarning("tips.json 条目 {TipId} 的图标 {IconName} 无法识别，已忽略图标", tipId, name);
        return null;
    }
}
