using SeatFlow.Core.Models;

namespace SeatFlow.Core.DomainServices
{
    /// <summary>
    /// 网格布局的桌组划分。列从 1 开始计数；0 表示尚未分配桌组的列（仅编辑态使用）。
    /// <para>
    /// 保存后的网格布局每一列都必须属于某张桌。桌组宽度按从左到右的列数记录，
    /// 例如 <c>1,2,3,2</c> 表示第 1 列一桌、第 2-3 列一桌、第 4-6 列一桌、第 7-8 列一桌。
    /// </para>
    /// </summary>
    public sealed class GridDeskGrouping
    {
        /// <summary>单桌最多横跨的列数。</summary>
        public const int MaxColumnsPerDesk = 6;

        private readonly int[]? _deskNumbersByColumn;
        private readonly int[] _groupWidths;
        private readonly int _uniformColumnsPerDesk;

        private GridDeskGrouping(int[]? deskNumbersByColumn, int uniformColumnsPerDesk)
        {
            _deskNumbersByColumn = deskNumbersByColumn;
            _uniformColumnsPerDesk = uniformColumnsPerDesk;
            _groupWidths = deskNumbersByColumn is null ? [] : ComputeGroupWidths(deskNumbersByColumn);
        }

        /// <summary>列数；等宽回退模式未知列数时返回 0。</summary>
        public int ColumnCount => _deskNumbersByColumn?.Length ?? 0;

        /// <summary>每列所属的桌号（1 起；0 表示未分配）。等宽回退模式返回空集合。</summary>
        public IReadOnlyList<int> ColumnDeskNumbers => _deskNumbersByColumn ?? [];

        /// <summary>从左到右的桌组宽度列表。等宽回退模式返回空集合。</summary>
        public IReadOnlyList<int> GroupWidths => _groupWidths;

        /// <summary>是否仍有未分配桌组的列。</summary>
        public bool HasUnassigned => _deskNumbersByColumn is not null && _deskNumbersByColumn.Contains(0);

        /// <summary>是否为不限制列数的等宽回退（仅兼容旧策略测试/默认构造使用）。</summary>
        private bool IsUnboundedUniform => _deskNumbersByColumn is null;

        /// <summary>最大桌宽。</summary>
        public int MaxDeskWidth => IsUnboundedUniform ? _uniformColumnsPerDesk : (_groupWidths.Length == 0 ? 0 : _groupWidths.Max());

        /// <summary>
        /// 根据布局元数据解析桌组。新字段可用时以它为准；否则回退到旧的每桌人数。
        /// </summary>
        public static GridDeskGrouping Resolve(GridLayoutMetadata metadata)
        {
            ArgumentNullException.ThrowIfNull(metadata);
            int columns = Math.Max(0, metadata.Columns);
            int fallbackWidth = metadata.SeatsPerDesk > 0
                ? Math.Min(metadata.SeatsPerDesk, MaxColumnsPerDesk)
                : 2;
            if (columns == 0)
                return UnboundedUniform(fallbackWidth);

            if (TryFromWidths(metadata.DeskGroupWidths, columns, out var grouping))
                return grouping;

            return CreateUniform(columns, fallbackWidth);
        }

        /// <summary>按列数均匀分桌（旧模型与默认新建会场的口径）。</summary>
        public static GridDeskGrouping CreateUniform(int columnCount, int columnsPerDesk)
        {
            if (columnCount < 0)
                throw new ArgumentOutOfRangeException(nameof(columnCount));

            int width = Math.Clamp(columnsPerDesk, 1, MaxColumnsPerDesk);
            if (columnCount == 0)
                return Empty(0);

            var widths = new List<int>((columnCount + width - 1) / width);
            int remaining = columnCount;
            while (remaining > 0)
            {
                int take = Math.Min(width, remaining);
                widths.Add(take);
                remaining -= take;
            }

            return FromWidths(widths, columnCount);
        }

        /// <summary>
        /// 构建不限列数的等宽回退桌组，仅供旧策略 API 或未提供会场元数据的场景使用。
        /// </summary>
        public static GridDeskGrouping UnboundedUniform(int columnsPerDesk)
            => new(null, Math.Clamp(columnsPerDesk, 1, MaxColumnsPerDesk));

        /// <summary>构造一列都未分配的编辑态桌组。</summary>
        public static GridDeskGrouping Empty(int columnCount)
        {
            if (columnCount < 0)
                throw new ArgumentOutOfRangeException(nameof(columnCount));
            return new GridDeskGrouping(new int[columnCount], 0);
        }

        /// <summary>按宽度列表构造已完全分配的桌组。</summary>
        public static GridDeskGrouping FromWidths(IReadOnlyList<int> widths, int columnCount)
        {
            ArgumentNullException.ThrowIfNull(widths);
            if (columnCount < 0)
                throw new ArgumentOutOfRangeException(nameof(columnCount));

            if (widths.Count == 0 && columnCount == 0)
                return Empty(0);

            if (!HasValidWidths(widths, columnCount))
                throw new ArgumentException("桌组宽度必须为正、单桌 1-6 列且总和等于总列数。", nameof(widths));

            var deskNumbers = new int[columnCount];
            int column = 0;
            int deskNumber = 0;
            foreach (int width in widths)
            {
                deskNumber++;
                for (int i = 0; i < width; i++)
                    deskNumbers[column++] = deskNumber;
            }

            return new GridDeskGrouping(deskNumbers, 0);
        }

        /// <summary>尝试按宽度列表构造；不满足约束时返回 false。</summary>
        private static bool TryFromWidths(IReadOnlyList<int>? widths, int columnCount, out GridDeskGrouping grouping)
        {
            grouping = Empty(0);
            if (widths is null || !HasValidWidths(widths, columnCount))
                return false;

            grouping = FromWidths(widths, columnCount);
            return true;
        }

        private static bool HasValidWidths(IReadOnlyList<int> widths, int columnCount)
        {
            if (widths.Count == 0 || columnCount <= 0)
                return false;

            int total = 0;
            foreach (int width in widths)
            {
                if (width is < 1 or > MaxColumnsPerDesk)
                    return false;
                total += width;
                if (total > columnCount)
                    return false;
            }
            return total == columnCount;
        }

        /// <summary>列号对应的桌号；未分配或越界时返回 0。</summary>
        public int GetDeskNumber(int column)
        {
            if (column < 1)
                return 0;
            if (IsUnboundedUniform)
                return ((column - 1) / _uniformColumnsPerDesk) + 1;
            return column <= _deskNumbersByColumn!.Length ? _deskNumbersByColumn[column - 1] : 0;
        }

        /// <summary>判断两个列是否属于同一张桌（不判断行）。</summary>
        public bool AreColumnsInSameDesk(int columnA, int columnB)
        {
            int deskA = GetDeskNumber(columnA);
            return deskA != 0 && deskA == GetDeskNumber(columnB);
        }

        /// <summary>判断某列之后是否出现桌边界（用于桌间距与过道定位）。</summary>
        public bool IsDeskBoundaryAfter(int column)
        {
            if (column < 1)
                return false;
            if (IsUnboundedUniform)
                return column % _uniformColumnsPerDesk == 0;
            if (column >= _deskNumbersByColumn!.Length)
                return false;
            return _deskNumbersByColumn[column - 1] != _deskNumbersByColumn[column];
        }

        /// <summary>按列号从小到大返回所有桌边界（用于过道候选位置）。</summary>
        public IEnumerable<int> GetDeskBoundaryColumns()
        {
            for (int column = 1; column < ColumnCount; column++)
            {
                if (IsDeskBoundaryAfter(column))
                    yield return column;
            }
        }

        /// <summary>按当前列数适配桌组：缩短时裁掉超出部分，新增列尽量并入末组（上限 6）。</summary>
        public GridDeskGrouping AdaptToColumns(int newColumnCount)
        {
            if (newColumnCount < 0)
                throw new ArgumentOutOfRangeException(nameof(newColumnCount));
            if (IsUnboundedUniform)
                return CreateUniform(newColumnCount, _uniformColumnsPerDesk);
            if (newColumnCount == ColumnCount)
                return this;
            if (newColumnCount < ColumnCount)
                return CreateFromRawDeskNumbers(_deskNumbersByColumn![..newColumnCount]);

            var old = _deskNumbersByColumn!;
            var result = new int[newColumnCount];
            Array.Copy(old, result, old.Length);

            int lastDesk = old.Length > 0 ? old[^1] : 0;
            int nextDesk = old.Length == 0 ? 0 : old.Max();
            for (int column = ColumnCount; column < newColumnCount; column++)
            {
                if (lastDesk == 0)
                {
                    result[column] = 0;
                    continue;
                }

                int lastDeskWidth = 0;
                for (int i = column - 1; i >= 0 && result[i] == lastDesk; i--)
                    lastDeskWidth++;
                if (lastDeskWidth >= MaxColumnsPerDesk)
                    lastDesk = ++nextDesk;
                result[column] = lastDesk;
            }

            return CreateFromRawDeskNumbers(result);
        }

        /// <summary>
        /// 保存前补全未分配列：连续未分配段 ≤6 列合成一桌；超过 6 列按每 2 列一桌拆分，最后余 1 列单独一桌。
        /// </summary>
        public GridDeskGrouping CompleteUnassignedForSave()
        {
            if (!HasUnassigned)
                return this;

            var widths = new List<int>();
            var deskNumbers = _deskNumbersByColumn!;
            foreach (var (start, end, value) in EnumerateRuns(deskNumbers))
            {
                int length = end - start;
                if (value != 0)
                {
                    widths.Add(length);
                    continue;
                }

                if (length <= MaxColumnsPerDesk)
                {
                    widths.Add(length);
                }
                else
                {
                    while (length > 0)
                    {
                        int take = Math.Min(2, length);
                        widths.Add(take);
                        length -= take;
                    }
                }
            }

            return FromWidths(widths, deskNumbers.Length);
        }

        /// <summary>
        /// 把当前桌组写入会场元数据（保存前自动补全未分配列，并回填旧版最大桌宽字段）。
        /// </summary>
        public void ApplyTo(GridLayoutMetadata metadata)
        {
            ArgumentNullException.ThrowIfNull(metadata);
            if (IsUnboundedUniform)
                throw new InvalidOperationException("等宽回退桌组不能写回会场元数据。");

            var completed = CompleteUnassignedForSave();
            metadata.DeskGroupWidths = [.. completed.GroupWidths];
            metadata.SeatsPerDesk = Math.Max(1, completed.MaxDeskWidth);
        }

        /// <summary>把包含指定列的那张桌恢复为未分配列。</summary>
        public GridDeskGrouping UnassignDeskAtColumn(int column)
        {
            EnsureFinite();
            if (column < 1 || column > ColumnCount)
                throw new ArgumentOutOfRangeException(nameof(column));

            int desk = _deskNumbersByColumn![column - 1];
            if (desk == 0)
                return this;

            var result = (int[])_deskNumbersByColumn.Clone();
            for (int i = 0; i < result.Length; i++)
            {
                if (result[i] == desk)
                    result[i] = 0;
            }
            return CreateFromRawDeskNumbers(result);
        }

        /// <summary>判断区间是否由未分配列组成且不超过单桌上限。</summary>
        public bool CanAssignDeskRange(int startColumn, int endColumn)
        {
            if (IsUnboundedUniform || startColumn < 1 || endColumn < startColumn || endColumn > ColumnCount)
                return false;
            if (endColumn - startColumn + 1 > MaxColumnsPerDesk)
                return false;
            for (int column = startColumn; column <= endColumn; column++)
            {
                if (_deskNumbersByColumn![column - 1] != 0)
                    return false;
            }
            return true;
        }

        /// <summary>把一段连续的未分配列划成一张新桌。</summary>
        public GridDeskGrouping AssignDeskRange(int startColumn, int endColumn)
        {
            EnsureFinite();
            if (!CanAssignDeskRange(startColumn, endColumn))
                throw new InvalidOperationException("只能把连续的未分配列划成一桌，且单桌不能超过 6 列。");

            var result = (int[])_deskNumbersByColumn!.Clone();
            int newDesk = result.Max() + 1;
            for (int column = startColumn - 1; column < endColumn; column++)
                result[column] = newDesk;
            return CreateFromRawDeskNumbers(result);
        }

        /// <summary>按列号返回当前所有桌的区间（未分配列不在结果中）。</summary>
        public IReadOnlyList<GridDeskSpan> GetDeskSpans()
        {
            if (IsUnboundedUniform)
                return [];

            var spans = new List<GridDeskSpan>();
            foreach (var (start, end, value) in EnumerateRuns(_deskNumbersByColumn!))
                if (value != 0)
                    spans.Add(new GridDeskSpan(value, start + 1, end));
            return spans;
        }

        /// <summary>校验这是有限列桌组（编辑与保存路径使用）。</summary>
        private void EnsureFinite()
        {
            if (IsUnboundedUniform)
                throw new InvalidOperationException("等宽回退桌组不支持编辑操作。");
        }

        private static GridDeskGrouping CreateFromRawDeskNumbers(int[] rawDeskNumbers)
        {
            var normalized = new int[rawDeskNumbers.Length];
            int nextDesk = 0;
            foreach (var (start, end, value) in EnumerateRuns(rawDeskNumbers))
            {
                if (value == 0)
                    continue;

                nextDesk++;
                for (int i = start; i < end; i++)
                    normalized[i] = nextDesk;
            }

            return new GridDeskGrouping(normalized, 0);
        }

        private static int[] ComputeGroupWidths(int[] deskNumbersByColumn)
        {
            var widths = new List<int>();
            foreach (var (start, end, value) in EnumerateRuns(deskNumbersByColumn))
                if (value != 0)
                    widths.Add(end - start);
            return [.. widths];
        }

        /// <summary>按值切分连续等值区间，返回 [start, end) 与值。</summary>
        private static IEnumerable<(int Start, int End, int Value)> EnumerateRuns(int[] values)
        {
            int column = 0;
            while (column < values.Length)
            {
                int value = values[column];
                int start = column;
                while (column < values.Length && values[column] == value)
                    column++;
                yield return (start, column, value);
            }
        }
    }

    /// <summary>一张桌在列方向上的起止区间（列号 1 起，两端包含）。</summary>
    public readonly record struct GridDeskSpan(int DeskNumber, int StartColumn, int EndColumn)
    {
        /// <summary>该桌的列数。</summary>
        public int Width => EndColumn - StartColumn + 1;
    }
}
