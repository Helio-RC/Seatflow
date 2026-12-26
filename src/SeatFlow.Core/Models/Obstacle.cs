using System.Text.Json.Serialization;

namespace SeatFlow.Core.Models
{
    /// <summary>
    /// 教室中的障碍物，用于标记不可放置座位的区域（如柱子、讲台、门等）。
    /// 障碍物以矩形区域表示，由左上角坐标 (X, Y) 和宽高定义。
    /// </summary>
    public class Obstacle
    {
        /// <summary>障碍物唯一标识符。</summary>
        public string Id { get; set; } = System.Guid.NewGuid().ToString();

        /// <summary>障碍物左上角 X 坐标。</summary>
        public double X { get; set; }

        /// <summary>障碍物左上角 Y 坐标。</summary>
        public double Y { get; set; }

        /// <summary>障碍物宽度（向右延伸）。</summary>
        public double Width { get; set; }

        /// <summary>障碍物高度（向下延伸）。</summary>
        public double Height { get; set; }

        /// <summary>障碍物类型描述（如"柱子""讲台""门"）。</summary>
        public string Type { get; set; } = string.Empty;

        /// <summary>
        /// 障碍物显示名称（目前用于门）。旧文件没有该字段时为 null，
        /// 由界面回退为默认名；null 不写出到 JSON，保持无门名会场的哈希稳定。
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Label { get; set; }
    }
}
