using FluentAssertions;
using SeatFlow.Presentation.Avalonia.Services;

namespace SeatFlow.Presentation.Tests;

/// <summary>会场页预览响应式布局计算与视口状态测试。</summary>
public class VenuePreviewLayoutTests
{
    [Theory]
    [InlineData(899, false)]
    [InlineData(900, true)]
    [InlineData(901, true)]
    public void 并排阈值_900为最小并排宽度(double width, bool expected)
    {
        VenuePreviewLayout.IsSideBySide(width).Should().Be(expected);
    }

    [Theory]
    [InlineData(900, 380)]
    [InlineData(950, 380)]
    [InlineData(1200, 480)]
    [InlineData(1600, 520)]
    [InlineData(2000, 520)]
    public void 预览列宽_按40百分比并限制在380到520(double editorWidth, double expected)
    {
        VenuePreviewLayout.ColumnWidth(editorWidth).Should().BeApproximately(expected, 0.001);
    }

    [Theory]
    [InlineData(600, true, 468)]
    [InlineData(400, true, 380)]
    [InlineData(800, true, 668)]
    [InlineData(800, false, 380)]
    [InlineData(200, false, 380)]
    public void 画布高度_宽屏取视口减chrome且最小380_窄屏固定380(double height, bool sideBySide, double expected)
    {
        VenuePreviewLayout.CanvasHeight(height, sideBySide).Should().BeApproximately(expected, 0.001);
    }

    [Fact]
    public void 布局状态_更新宽高_切换布局与宽度高度()
    {
        var state = new VenuePreviewLayoutState();

        state.Update(899, 600);
        state.IsPreviewSideBySide.Should().BeFalse();
        state.PreviewColumnWidth.Should().Be(380);
        state.PreviewCanvasHeight.Should().Be(380);

        state.Update(1200, 600);
        state.IsPreviewSideBySide.Should().BeTrue();
        state.PreviewColumnWidth.Should().Be(480);
        state.PreviewCanvasHeight.Should().Be(468);

        state.Update(1200, 400);
        state.PreviewCanvasHeight.Should().Be(380, "视口很矮时画布高度仍有 380 下限");

        state.Update(1600, 800);
        state.PreviewColumnWidth.Should().Be(520);
        state.PreviewCanvasHeight.Should().Be(668);
    }

    [Fact]
    public void 布局状态_非正尺寸忽略_重复尺寸不重复通知()
    {
        var state = new VenuePreviewLayoutState();
        state.Update(1200, 600);
        var notified = new List<string?>();
        state.PropertyChanged += (_, e) => notified.Add(e.PropertyName);

        state.Update(0, 600);
        state.Update(1200, 0);
        state.Update(-10, -20);
        state.Update(1200, 600);

        notified.Should().BeEmpty();
        state.IsPreviewSideBySide.Should().BeTrue();
        state.PreviewColumnWidth.Should().Be(480);
        state.PreviewCanvasHeight.Should().Be(468);
    }
}
