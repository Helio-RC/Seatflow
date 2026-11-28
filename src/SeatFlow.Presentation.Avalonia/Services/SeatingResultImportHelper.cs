using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SeatFlow.Application.Interfaces;
using SeatFlow.Core.Models;
using SeatFlow.Presentation.Avalonia.Lang;

namespace SeatFlow.Presentation.Avalonia.Services;

/// <summary>
/// 「导入结果」的共享编排：解析 → 三选弹窗（临时修改 / 导入数据 / 取消）→ 提交。
/// 按钮与拖放共用；只负责弹窗与门面调用，页面状态同步留给 ViewModel。
/// </summary>
internal static class SeatingResultImportHelper
{
    /// <summary>支持的扩展名。</summary>
    internal const string FileExtension = ".xlsx";

    /// <summary>
    /// 执行完整导入流程。
    /// </summary>
    /// <returns>提交结果；用户取消或解析失败时返回 null（失败已由本方法提示）。</returns>
    internal static async Task<SeatingResultCommit?> ImportAsync(
        byte[] content,
        string fileName,
        IApplicationFacade facade,
        IDialogService dialog,
        ILogger? logger,
        CancellationToken ct)
    {
        try
        {
            var parse = await facade.ParseSeatingResultAsync(content, ct);
            if (parse.Status != SeatingResultStatus.Ok || parse.Payload is null)
            {
                await dialog.ShowErrorAsync(Resources.Seating_ImportTitle, MessageFor(parse.Status));
                return null;
            }

            var payload = parse.Payload;
            var seatCount = payload.Grid.Cells.Count(c => c.Kind == RecoveryGridCellKinds.Seat);
            var summary = string.Format(Resources.Seating_ImportSummaryFmt,
                payload.Venue.Name, payload.Roster.Name, seatCount, payload.ExportedAt.ToString("yyyy-MM-dd HH:mm"));
            var message = $"{summary}\n\n{Resources.Seating_ImportTemporaryHint}";

            var choice = await dialog.ShowMultiOptionAsync(Resources.Seating_ImportTitle, message,
                Resources.Seating_ImportOptionTemporary,
                Resources.Seating_ImportOptionCommit,
                Resources.Common_Cancel);
            if (choice is not (0 or 1)) return null;

            var mode = choice == 0 ? SeatingResultMode.Temporary : SeatingResultMode.Import;
            var plan = await facade.PrepareSeatingResultAsync(parse, ct);
            var description = string.Format(Resources.Seating_ImportSnapshotDescFmt,
                DateTime.Now.ToString("yyyy-MM-dd HH:mm"));
            var commit = await facade.CommitSeatingResultAsync(parse, plan, mode, ct, description);

            logger?.LogInformation("[Import] {File}: 模式={Mode}，分配 {Count} 条，问题 {Issues} 条",
                fileName, mode, plan.Assignments.Count, commit.Issues.Count);
            return commit;
        }
        catch (Exception ex) when (ex is TaskCanceledException or OperationCanceledException)
        {
            logger?.LogDebug(ex, "[Import] 导入取消: {File}", fileName);
            return null;
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "[Import] 导入失败: {File}", fileName);
            await dialog.ShowErrorAsync(Resources.Common_OperationFailed, ex.Message);
            return null;
        }
    }

    /// <summary>解析状态 → 用户可读文案。</summary>
    internal static string MessageFor(SeatingResultStatus status) => status switch
    {
        SeatingResultStatus.NotSeatFlow => Resources.Seating_ImportNotSeatFlow,
        SeatingResultStatus.Corrupted => Resources.Seating_ImportCorrupted,
        SeatingResultStatus.UnsupportedVersion => Resources.Seating_ImportUnsupportedVersion,
        SeatingResultStatus.StructureChanged => Resources.Seating_ImportStructureChanged,
        SeatingResultStatus.UnsupportedLayout => Resources.Seating_ImportUnsupportedLayout,
        _ => Resources.Common_OperationFailed
    };
}
