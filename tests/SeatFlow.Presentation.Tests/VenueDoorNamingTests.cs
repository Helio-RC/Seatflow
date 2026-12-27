using Avalonia.Headless.XUnit;
using FluentAssertions;
using static SeatFlow.Presentation.Tests.VenueTestHarness;

namespace SeatFlow.Presentation.Tests;

/// <summary>门项 Id / 默认名 / 改名规范化与保存往返测试。</summary>
public class VenueDoorNamingTests
{
    [AvaloniaFact]
    public async Task 加载旧门_无名称回退默认名_有名称保留_Id复用()
    {
        var layout = GridLayout(
            rows: 2,
            columns: 2,
            doors: [Door("o1"), Door("o2", label: "后门"), Door("o3")]);

        var h = await CreateLoadedAsync(layout);

        h.Vm.DoorItems.Should().HaveCount(3);
        h.Vm.DoorItems[0].Label.Should().Be(DoorName(1));
        h.Vm.DoorItems[1].Label.Should().Be("后门");
        h.Vm.DoorItems[2].Label.Should().Be(DoorName(3));
        h.Vm.DoorItems.Select(d => d.Id).Should().Equal("o1", "o2", "o3");
        h.Vm.DoorItems[1].EffectiveLabel.Should().Be("后门");
    }

    [AvaloniaFact]
    public async Task 保存_写回门的Id名称与几何_空名回退默认名()
    {
        var layout = GridLayout(
            rows: 2,
            columns: 2,
            doors: [Door("o1", 10, 20), Door("o2", 30, 40, label: "后门"), Door("o3", 50, 60)]);
        var h = await CreateLoadedAsync(layout);

        h.Vm.DoorItems[0].Label = "   ";
        await h.Vm.SaveVenueCommand.ExecuteAsync(null);

        var saved = h.Saved.Should().ContainSingle().Subject;
        var savedDoors = saved.Obstacles.Where(o => o.Type == "Door").ToList();
        savedDoors.Should().HaveCount(3);
        savedDoors.Select(o => o.Id).Should().Equal("o1", "o2", "o3");
        savedDoors.Select(o => o.Label).Should().Equal(DoorName(1), "后门", DoorName(3));
        savedDoors.Select(o => o.Type).Should().AllBe("Door");
        savedDoors.Select(o => o.Width).Should().Equal(36d, 36d, 36d);
        savedDoors.Select(o => o.Height).Should().Equal(24d, 24d, 24d);
        savedDoors.Select(o => o.X).Should().Equal(10d, 30d, 50d);
        savedDoors.Select(o => o.Y).Should().Equal(20d, 40d, 60d);
    }

    [AvaloniaFact]
    public async Task 改名_标脏并在预览中显示新名称()
    {
        var layout = GridLayout(rows: 2, columns: 2, doors: [Door("o1"), Door("o2")]);
        var h = await CreateLoadedAsync(layout);
        h.Vm.DirtyTracker.IsDirty.Should().BeFalse();

        h.Vm.DoorItems[0].Label = "后门";

        h.Vm.DirtyTracker.IsDirty.Should().BeTrue();
        await WaitUntilAsync(() => h.Vm.PreviewSnapshot?.Overlays?
            .Any(o => o.IsDoor && o.Label == "后门") == true);
    }

    [AvaloniaFact]
    public async Task 名称规范化_去空白_空名回退默认名()
    {
        var layout = GridLayout(rows: 2, columns: 2, doors: [Door("o1")]);
        var h = await CreateLoadedAsync(layout);

        h.Vm.DoorItems[0].Label = "  后门  ";
        h.Vm.NormalizeDoorLabel(h.Vm.DoorItems[0]);
        h.Vm.DoorItems[0].Label.Should().Be("后门");

        h.Vm.DoorItems[0].Label = "   ";
        h.Vm.NormalizeDoorLabel(h.Vm.DoorItems[0]);
        h.Vm.DoorItems[0].Label.Should().Be(DoorName(1));
    }

    [AvaloniaFact]
    public async Task 删门后再新增_已有门不改名_新门序号不重复()
    {
        var layout = GridLayout(rows: 2, columns: 2, doors: [Door("o1"), Door("o2")]);
        var h = await CreateLoadedAsync(layout);

        h.Vm.RemoveDoorCommand.Execute(h.Vm.DoorItems[0]);
        h.Vm.ToggleDoorPlacingCommand.Execute(null);
        h.Vm.OnPreviewBoardClicked(PerimeterClick(h.Vm));

        h.Vm.DoorItems.Should().HaveCount(2);
        h.Vm.DoorItems[0].Label.Should().Be(DoorName(2), "删掉门 1 后，原门 2 不应被重排成门 1");
        h.Vm.DoorItems[1].Label.Should().Be(DoorName(3));
    }

    [AvaloniaFact]
    public async Task 清空所有门后新增_从门1重新开始递增()
    {
        var layout = GridLayout(
            rows: 2,
            columns: 2,
            doors: [Door("o1", label: DoorName(1)), Door("o2", label: DoorName(4)), Door("o3", label: DoorName(7))]);
        var h = await CreateLoadedAsync(layout);
        foreach (var door in h.Vm.DoorItems.ToList())
            h.Vm.RemoveDoorCommand.Execute(door);
        h.Vm.DoorItems.Should().BeEmpty();

        h.Vm.ToggleDoorPlacingCommand.Execute(null);
        h.Vm.OnPreviewBoardClicked(PerimeterClick(h.Vm));
        h.Vm.OnPreviewBoardClicked(PerimeterClick(h.Vm));

        h.Vm.DoorItems.Should().HaveCount(2);
        h.Vm.DoorItems[0].Label.Should().Be(DoorName(1), "清空所有门后，新门应从门 1 重新开始");
        h.Vm.DoorItems[1].Label.Should().Be(DoorName(2), "仍有门时继续递增");
    }

    [AvaloniaFact]
    public async Task 重载后未清空_新增门继续递增不复用空号()
    {
        var layout = GridLayout(rows: 2, columns: 2, doors: [Door("o1", label: DoorName(4))]);
        var h = await CreateLoadedAsync(layout);

        h.Vm.ToggleDoorPlacingCommand.Execute(null);
        h.Vm.OnPreviewBoardClicked(PerimeterClick(h.Vm));

        h.Vm.DoorItems.Should().HaveCount(2);
        h.Vm.DoorItems[0].Label.Should().Be(DoorName(4), "已有门名重载后保持不变");
        h.Vm.DoorItems[1].Label.Should().Be(DoorName(5));
    }

    [AvaloniaFact]
    public async Task 重载后新增门_不与既有门名重复()
    {
        var layout = GridLayout(
            rows: 2,
            columns: 2,
            doors: [Door("o1", label: DoorName(1)), Door("o2", label: DoorName(3))]);
        var h = await CreateLoadedAsync(layout);

        h.Vm.ToggleDoorPlacingCommand.Execute(null);
        h.Vm.OnPreviewBoardClicked(PerimeterClick(h.Vm));

        h.Vm.DoorItems.Should().HaveCount(3);
        h.Vm.DoorItems[0].Label.Should().Be(DoorName(1));
        h.Vm.DoorItems[1].Label.Should().Be(DoorName(3));
        h.Vm.DoorItems[2].Label.Should().Be(DoorName(4));
    }
}
