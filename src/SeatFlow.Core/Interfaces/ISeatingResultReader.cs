using SeatFlow.Core.Models;

namespace SeatFlow.Core.Interfaces;

/// <summary>
/// 工作台 xlsx 产物中的恢复载荷读取契约。
/// 只读文件内容、不触碰仓储；解析失败以 <see cref="SeatingResultStatus"/> 表达，不抛异常。
/// </summary>
public interface ISeatingResultReader
{
    /// <summary>解析 xlsx 字节内容。</summary>
    /// <param name="content">xlsx 文件字节。</param>
    /// <returns>解析产物；失败时 <see cref="SeatingResultParse.Status"/> 非 Ok。</returns>
    SeatingResultParse Read(byte[] content);
}
