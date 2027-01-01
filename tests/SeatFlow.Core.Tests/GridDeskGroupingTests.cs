namespace SeatFlow.Core.Tests;

public class GridDeskGroupingTests
{
    private static readonly int[] Pattern = [1, 2, 3, 2];

    [Fact]
    public void Resolve_按分组宽度还原桌号与桌边界()
    {
        var metadata = new GridLayoutMetadata
        {
            Columns = 8,
            SeatsPerDesk = 2,
            DeskGroupWidths = [.. Pattern],
        };

        var grouping = GridDeskGrouping.Resolve(metadata);

        grouping.GroupWidths.Should().Equal(Pattern);
        grouping.ColumnDeskNumbers.Should().Equal(1, 2, 2, 3, 3, 3, 4, 4);
        grouping.MaxDeskWidth.Should().Be(3);
        grouping.GetDeskSpans().Should().HaveCount(4);
        grouping.HasUnassigned.Should().BeFalse();
        grouping.IsDeskBoundaryAfter(1).Should().BeTrue();
        grouping.IsDeskBoundaryAfter(2).Should().BeFalse();
        grouping.IsDeskBoundaryAfter(3).Should().BeTrue();
        grouping.IsDeskBoundaryAfter(6).Should().BeTrue();
        grouping.IsDeskBoundaryAfter(8).Should().BeFalse();
        grouping.GetDeskBoundaryColumns().Should().Equal(1, 3, 6);
    }

    [Fact]
    public void Resolve_旧字段回退为均匀分组且保留尾桌()
    {
        var metadata = new GridLayoutMetadata
        {
            Columns = 7,
            SeatsPerDesk = 2,
            DeskGroupWidths = [],
        };

        var grouping = GridDeskGrouping.Resolve(metadata);

        grouping.GroupWidths.Should().Equal(2, 2, 2, 1);
        grouping.ColumnDeskNumbers.Should().Equal(1, 1, 2, 2, 3, 3, 4);
        grouping.MaxDeskWidth.Should().Be(2);
    }

    [Fact]
    public void Resolve_新字段存在时忽略旧每桌人数()
    {
        var metadata = new GridLayoutMetadata
        {
            Columns = 8,
            SeatsPerDesk = 6,
            DeskGroupWidths = [1, 2, 3, 2],
        };

        var grouping = GridDeskGrouping.Resolve(metadata);

        grouping.GroupWidths.Should().Equal(1, 2, 3, 2);
    }

    [Fact]
    public void Resolve_非法分组回退到旧字段()
    {
        var metadata = new GridLayoutMetadata
        {
            Columns = 6,
            SeatsPerDesk = 2,
            DeskGroupWidths = [1, 2], // 总和小于列数
        };

        var grouping = GridDeskGrouping.Resolve(metadata);

        grouping.GroupWidths.Should().Equal(2, 2, 2);
    }

    [Fact]
    public void Resolve_旧每桌人数超出新上限时按六列截断()
    {
        var metadata = new GridLayoutMetadata
        {
            Columns = 8,
            SeatsPerDesk = 8,
            DeskGroupWidths = [],
        };

        var grouping = GridDeskGrouping.Resolve(metadata);

        grouping.GroupWidths.Should().Equal(6, 2);
    }

    [Fact]
    public void Resolve_显式空字段按缺省回退()
    {
        var metadata = new GridLayoutMetadata
        {
            Columns = 4,
            SeatsPerDesk = 2,
        };
        metadata.DeskGroupWidths = null!;

        var grouping = GridDeskGrouping.Resolve(metadata);

        grouping.GroupWidths.Should().Equal(2, 2);
    }

    [Fact]
    public void 同桌_同一桌组内任意两列均成立()
    {
        var grouping = GridDeskGrouping.Resolve(new GridLayoutMetadata
        {
            Columns = 8,
            DeskGroupWidths = [.. Pattern],
        });

        grouping.AreColumnsInSameDesk(4, 6).Should().BeTrue("同一张三列桌的最左与最右仍是同桌");
        grouping.AreColumnsInSameDesk(2, 3).Should().BeTrue();
        grouping.AreColumnsInSameDesk(3, 4).Should().BeFalse("跨桌边界");
        grouping.AreColumnsInSameDesk(1, 1).Should().BeTrue();
    }

    [Fact]
    public void 同桌助手_同一桌内不要求相邻列且不跨行()
    {
        var grouping = GridDeskGrouping.Resolve(new GridLayoutMetadata
        {
            Columns = 6,
            DeskGroupWidths = [1, 2, 3],
        });
        var left = new GridSeat { Row = 1, Column = 4 };
        var right = new GridSeat { Row = 1, Column = 6 };
        var nextRow = new GridSeat { Row = 2, Column = 4 };

        SeatAdjacencyHelper.AreDeskMates(left, right, grouping).Should().BeTrue();
        SeatAdjacencyHelper.AreDeskMates(left, nextRow, grouping).Should().BeFalse();
    }

    [Fact]
    public void 同桌助手_非Grid布局允许空桌组()
    {
        var a = new PolarSeat { Ring = 1, Radius = 1, AngleDegrees = 0, LogicalGroup = "A" };
        var b = new PolarSeat { Ring = 1, Radius = 1, AngleDegrees = 45, LogicalGroup = "A" };

        SeatAdjacencyHelper.AreDeskMates(a, b, null).Should().BeTrue();
    }

    [Fact]
    public void 分桌_把连续未分配列划成一桌并重新编号()
    {
        var grouping = GridDeskGrouping.FromWidths([2, 2, 2, 2], 8)
            .UnassignDeskAtColumn(3);

        grouping.HasUnassigned.Should().BeTrue();
        grouping.ColumnDeskNumbers.Should().Equal(1, 1, 0, 0, 2, 2, 3, 3);
        grouping.UnassignDeskAtColumn(3).ColumnDeskNumbers.Should().Equal(1, 1, 0, 0, 2, 2, 3, 3);
        grouping.CanAssignDeskRange(3, 4).Should().BeTrue();

        var assigned = grouping.AssignDeskRange(3, 4);
        assigned.HasUnassigned.Should().BeFalse();
        assigned.GroupWidths.Should().Equal(2, 2, 2, 2);
        assigned.GetDeskNumber(3).Should().Be(2);
    }

    [Fact]
    public void 分桌_拒绝超过上限或包含已分配列的区间()
    {
        var full = GridDeskGrouping.FromWidths([2, 2, 2, 2], 8);
        full.CanAssignDeskRange(1, 2).Should().BeFalse();
        full.CanAssignDeskRange(1, 7).Should().BeFalse();
        var empty = GridDeskGrouping.Empty(8);
        empty.CanAssignDeskRange(1, 7).Should().BeFalse("单桌最多 6 列");
        empty.CanAssignDeskRange(1, 6).Should().BeTrue();

        var act = () => empty.AssignDeskRange(1, 7);
        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void 保存前补全_连续未分配段不超过六列合成一桌()
    {
        var grouping = GridDeskGrouping.Empty(8)
            .AssignDeskRange(1, 2)
            .CompleteUnassignedForSave();

        grouping.HasUnassigned.Should().BeFalse();
        grouping.GroupWidths.Should().Equal(2, 6);
    }

    [Fact]
    public void 保存前补全_超过六列的未分配段按两列一桌拆分()
    {
        var grouping = GridDeskGrouping.Empty(8).CompleteUnassignedForSave();

        grouping.GroupWidths.Should().Equal(2, 2, 2, 2);

        var seven = GridDeskGrouping.Empty(7).CompleteUnassignedForSave();
        seven.GroupWidths.Should().Equal(2, 2, 2, 1);
    }

    [Fact]
    public void 保存前补全_不跨过已分配桌组()
    {
        var grouping = GridDeskGrouping.FromWidths([1, 3, 4], 8)
            .UnassignDeskAtColumn(3)
            .CompleteUnassignedForSave();

        grouping.HasUnassigned.Should().BeFalse();
        grouping.GroupWidths.Should().Equal(new[] { 1, 3, 4 }, "三列未分配段合成一桌，不并入相邻桌");
    }

    [Fact]
    public void ApplyTo_写回桌组并同步旧最大桌宽字段()
    {
        var metadata = new GridLayoutMetadata { Columns = 8 };
        var grouping = GridDeskGrouping.FromWidths([1, 2, 3, 2], 8);

        grouping.ApplyTo(metadata);

        metadata.DeskGroupWidths.Should().Equal(1, 2, 3, 2);
        metadata.SeatsPerDesk.Should().Be(3);
    }

    [Fact]
    public void 列数变化_缩短裁掉越界并新增并入末组直到上限()
    {
        var grouping = GridDeskGrouping.FromWidths([1, 2, 3, 2], 8);

        grouping.AdaptToColumns(5).GroupWidths.Should().Equal(1, 2, 2);
        grouping.AdaptToColumns(10).GroupWidths.Should().Equal(1, 2, 3, 4);
        grouping.AdaptToColumns(12).GroupWidths.Should().Equal(1, 2, 3, 6);
        grouping.AdaptToColumns(13).GroupWidths.Should().Equal(1, 2, 3, 6, 1);
    }

    [Fact]
    public void 列数变化_末尾未分配时新增列保持未分配()
    {
        var grouping = GridDeskGrouping.FromWidths([2, 2], 4).UnassignDeskAtColumn(4);

        var expanded = grouping.AdaptToColumns(6);

        expanded.GroupWidths.Should().Equal(2);
        expanded.HasUnassigned.Should().BeTrue();
        expanded.ColumnDeskNumbers.Should().Equal(1, 1, 0, 0, 0, 0);
    }

    [Fact]
    public void 等宽回退_不限制列数并保持旧语义()
    {
        var grouping = GridDeskGrouping.UnboundedUniform(2);

        grouping.GetDeskNumber(1).Should().Be(1);
        grouping.GetDeskNumber(2).Should().Be(1);
        grouping.GetDeskNumber(3).Should().Be(2);
        grouping.GetDeskNumber(8).Should().Be(4);
        grouping.MaxDeskWidth.Should().Be(2);
        grouping.IsDeskBoundaryAfter(2).Should().BeTrue();
        grouping.IsDeskBoundaryAfter(3).Should().BeFalse();
    }
}
