using Avalonia.Headless.XUnit;
using FluentAssertions;
using NSubstitute;
using SeatFlow.Application.Interfaces;
using SeatFlow.Core.Models;
using SeatFlow.Presentation.Avalonia.Services;
using SeatFlow.Presentation.Avalonia.ViewModels;

namespace SeatFlow.Presentation.Tests;

/// <summary>同桌分组策略的学生选择框数量按会场最大桌宽更新。</summary>
public class ConfigBlockEditorDeskWidthTests
{
    [AvaloniaFact]
    public async Task 选择会场_选择框数量使用最大桌宽()
    {
        var facade = Substitute.For<IApplicationFacade>();
        facade.LoadVenueAsync("v1", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<ClassroomLayoutDefinition?>(new ClassroomLayoutDefinition
            {
                Id = "v1",
                Name = "会场",
                LayoutType = LayoutType.Grid,
                Metadata = new GridLayoutMetadata
                {
                    Rows = 2,
                    Columns = 8,
                    DeskGroupWidths = [1, 2, 3, 2],
                },
            }));
        facade.LoadStrategyDatasetConfigsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new List<StrategyDatasetConfig>()));

        var editor = new ConfigBlockEditorViewModel(facade, NullDialogService.Instance);
        editor.Initialize(
            new StrategyCodeBlock
            {
                DataType = StrategyDataType.Both,
                ShowVenuePicker = true,
                StudentPickerCountFromVenue = true,
                StudentPickerCount = 2,
            },
            "DeskMate",
            [],
            [new DatasetItem { Id = "v1", Name = "会场" }]);

        editor.SelectedVenue = editor.AvailableVenues[0];

        await VenueTestHarness.WaitUntilAsync(() => editor.StudentPickerCount == 3);
        editor.StudentPickerCount.Should().Be(3, "最大桌宽为 3 列");
    }
}
