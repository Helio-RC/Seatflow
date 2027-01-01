using System.Text.Json;
using SeatFlow.Application.Commands;
using SeatFlow.Application.Interfaces;
using SeatFlow.Core.DomainServices;
using SeatFlow.Core.Enums;
using SeatFlow.Core.Telemetry;
using System.Reflection;
using SeatFlow.Core.Exporters;
using SeatFlow.Core.Interfaces;
using SeatFlow.Core.Models;
using SeatFlow.Core.Models.SeatSets;
using SeatFlow.Core.Providers;
using SeatFlow.Core.Services;
using SeatFlow.Core.Strategies;
using SeatFlow.Core.Workspace;
using SeatFlow.Infrastructure.Layouts;
using SeatFlow.Infrastructure.Providers;
using SeatFlow.Infrastructure.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace SeatFlow.Application.Services
{
    /// <summary>
    /// 应用程序外观（Facade）的默认实现，协调数据加载、布局生成、策略执行、
    /// 冲突解决、快照管理等核心业务流程，为 UI/CLI 层提供统一的高层 API。
    /// </summary>
    /// <remarks>
    /// <see cref="ApplicationFacade"/> 封装了完整的座位编排工作流：
    /// <list type="number">
    ///   <item>加载学生数据（通过 <see cref="IStudentProvider"/>）</item>
    ///   <item>生成或加载座位布局（Grid / Polar / Freeform）</item>
    ///   <item>创建 <see cref="SeatingWorkspace"/> 工作区</item>
    ///   <item>获取内置策略与插件策略，按优先级排序后依次执行</item>
    ///   <item>通过 <see cref="IConflictResolver"/> 检测并自动修复冲突</item>
    ///   <item>保存 <see cref="SeatingSnapshot"/> 快照以支持回滚</item>
    /// </list>
    /// </remarks>
    public class ApplicationFacade(
        IServiceProvider serviceProvider,
        ISeatingSnapshotRepository snapshotRepository,
        IEnumerable<ISeatingPlanExporter> exporters,
        IAppSettingsRepository appSettingsRepo,
        IVenueRepository venueRepo,
        IStudentDatasetRepository datasetRepo,
        StrategyManifestProvider manifestProvider,
        StrategyConfigFileRepository strategyConfigRepo,
        StrategyDatasetConfigRepository datasetConfigRepo,
        ISeatSetsService seatSetsService,
        ILogger<ApplicationFacade> logger,
        ISeatingResultReader? resultReader = null) : IApplicationFacade
    {
        private readonly IServiceProvider _serviceProvider = serviceProvider ?? throw new ArgumentNullException(nameof(serviceProvider));
        private readonly ISeatingSnapshotRepository _snapshotRepository = snapshotRepository ?? throw new ArgumentNullException(nameof(snapshotRepository));
        private readonly IEnumerable<ISeatingPlanExporter> _exporters = exporters ?? throw new ArgumentNullException(nameof(exporters));
        private readonly CommandHistory _history = new();
        private readonly IAppSettingsRepository _appSettingsRepo = appSettingsRepo ?? throw new ArgumentNullException(nameof(appSettingsRepo));
        private readonly IVenueRepository _venueRepo = venueRepo ?? throw new ArgumentNullException(nameof(venueRepo));
        private readonly IStudentDatasetRepository _datasetRepo = datasetRepo ?? throw new ArgumentNullException(nameof(datasetRepo));
        private readonly StrategyManifestProvider _manifestProvider = manifestProvider ?? throw new ArgumentNullException(nameof(manifestProvider));
        private readonly StrategyConfigFileRepository _strategyConfigRepo = strategyConfigRepo ?? throw new ArgumentNullException(nameof(strategyConfigRepo));
        private readonly StrategyDatasetConfigRepository _datasetConfigRepo = datasetConfigRepo ?? throw new ArgumentNullException(nameof(datasetConfigRepo));
        private readonly ISeatSetsService _seatSetsService = seatSetsService ?? throw new ArgumentNullException(nameof(seatSetsService));
        private readonly ISeatingResultReader? _resultReader = resultReader;
        private SeatingResultParse? _importedParse;
        private SeatingWorkspace? _currentWorkspace;
        // 注意：以下字段假定单线程访问（桌面 UI 线程）。
        // 并发调用 GenerateSeatingAsync 等操作不受支持。
        private ClassroomLayoutDefinition? _currentLayout;

        /// <summary>当前工作区使用的人员数据集 ID，创建快照时写入快照。</summary>
        private string? _currentDatasetId;
        // 注意：以下缓存假设 DI 容器在应用生命周期内保持稳定。
        // 若运行时热加载了新策略/插件，需调用对应刷新方法重建缓存。
        private List<ISeatingStrategy>? _cachedStrategies;
        private List<IDependentSeatingStrategy>? _cachedDependentStrategies;

        // GetStrategiesAsync 短期缓存，避免侧栏切换时频繁 I/O 和 DI 解析
        private List<StrategyDisplayInfo>? _cachedStrategyDisplayInfos;
        private DateTime _cachedStrategyDisplayInfosAt = DateTime.MinValue;
        private static readonly TimeSpan StrategyDisplayCacheDuration = TimeSpan.FromSeconds(30);

        /// <inheritdoc />
        public Task<AppConfiguration> LoadConfigurationAsync(string path, CancellationToken cancellationToken = default)
            => Task.FromResult(new AppConfiguration());

        /// <inheritdoc />
        public Task<AppSettings> LoadAppSettingsAsync(CancellationToken cancellationToken = default)
            => _appSettingsRepo.LoadAsync(cancellationToken);

        /// <inheritdoc />
        public Task SaveAppSettingsAsync(AppSettings settings, CancellationToken cancellationToken = default)
            => _appSettingsRepo.SaveAsync(settings, cancellationToken);

        /// <inheritdoc />
        public Task SaveVenueAsync(string venueId, ClassroomLayoutDefinition layout, CancellationToken cancellationToken = default)
            => _venueRepo.SaveAsync(venueId, layout, cancellationToken);

        /// <inheritdoc />
        public Task<ClassroomLayoutDefinition?> LoadVenueAsync(string venueId, CancellationToken cancellationToken = default)
            => _venueRepo.LoadAsync(venueId, cancellationToken);

        /// <inheritdoc />
        public Task<string?> GetVenueHashAsync(string venueId, CancellationToken ct = default)
            => _venueRepo.GetContentHashAsync(venueId, ct);

        /// <inheritdoc />
        public Task<IEnumerable<string>> ListVenueIdsAsync(CancellationToken cancellationToken = default)
            => _venueRepo.ListVenueIdsAsync(cancellationToken);

        /// <inheritdoc />
        public Task<IReadOnlyList<VenueSummary>> ListVenueSummariesAsync(CancellationToken cancellationToken = default)
            => _venueRepo.ListVenueSummariesAsync(cancellationToken);

        /// <inheritdoc />
        public async Task RenameVenueAsync(string venueId, string newName, CancellationToken cancellationToken = default)
        {
            var layout = await _venueRepo.LoadAsync(venueId, cancellationToken)
                ?? throw new InvalidOperationException($"会场不存在: {venueId}");
            layout.Name = newName;
            await _venueRepo.SaveAsync(venueId, layout, cancellationToken);

            // 若该会场正是当前工作区布局，同步名称，避免后续读取到旧名称
            if (_currentLayout?.Id == venueId)
                _currentLayout.Name = newName;

            logger.LogInformation("会场已重命名：{VenueId} → {Name}", venueId, newName);
        }

        /// <inheritdoc />
        public Task DeleteVenueAsync(string venueId, CancellationToken cancellationToken = default)
            => _venueRepo.DeleteAsync(venueId, cancellationToken);

        /// <inheritdoc />
        public async Task<List<Student>> LoadStudentsAsync(string source, CancellationToken cancellationToken = default)
        {
            var provider = _serviceProvider.GetService<IStudentProvider>();
            if (provider == null) return new List<Student>();
            return await provider.LoadAsync(source, cancellationToken);
        }

        /// <inheritdoc />
        public async Task<List<Student>> LoadStudentsAsync(string source, int maxRows, int maxCols, CancellationToken ct = default)
        {
            var provider = _serviceProvider.GetService<IStudentProvider>();
            if (provider == null) return new List<Student>();
            return await provider.LoadAsync(source, maxRows, maxCols, ct);
        }

        /// <inheritdoc />
        public async Task<(int Rows, int Cols)> GetDataSourceDimensionsAsync(string source, CancellationToken ct = default)
        {
            if (string.IsNullOrEmpty(source) || !File.Exists(source))
                return (0, 0);

            var provider = _serviceProvider.GetService<IStudentProvider>();
            if (provider == null) return (0, 0);
            return await provider.GetDimensionsAsync(source, ct);
        }

        /// <inheritdoc />
        public async Task ExportStudentsAsync(string path, IEnumerable<Student> students, ExportFormat format, CancellationToken cancellationToken = default)
        {
            var writers = _serviceProvider.GetServices<IStudentWriter>();
            IStudentWriter writer = format switch
            {
                ExportFormat.Excel => writers.OfType<XlsxStudentWriter>().FirstOrDefault()
                    ?? throw new InvalidOperationException("未注册 XlsxStudentWriter"),
                ExportFormat.Csv => writers.OfType<CsvStudentWriter>().FirstOrDefault()
                    ?? throw new InvalidOperationException("未注册 CsvStudentWriter"),
                ExportFormat.Json => writers.OfType<JsonStudentWriter>().FirstOrDefault()
                    ?? throw new InvalidOperationException("未注册 JsonStudentWriter"),
                _ => throw new NotSupportedException($"不支持的导出格式: {format}")
            };
            await writer.WriteAsync(path, students, cancellationToken);
        }

        /// <inheritdoc />
        public async Task<SeatingWorkspace> GenerateSeatingAsync(
            SeatingRequest request,
            IProgress<SeatingProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            logger.LogInformation("开始生成座位：数据集={DataSource}，会场={VenueId}",
                request.StudentDataSource ?? "当前", request.LayoutId ?? "当前");
            using var stateGuard = new GenerationStateGuard(this);

            // 1. 加载学生数据
            var studentProvider = _serviceProvider.GetService<IStudentProvider>();
            var students = studentProvider == null
                ? new List<Student>()
                : await studentProvider.LoadAsync(request.StudentDataSource ?? string.Empty, cancellationToken);

            // 2. 生成座位布局
            List<Seat> seats;
            ClassroomLayoutDefinition? venueLayout = null;
            if (!string.IsNullOrEmpty(request.LayoutId))
            {
                // 从已保存的会场加载布局
                venueLayout = await _venueRepo.LoadAsync(request.LayoutId, cancellationToken);
                // 临时导入的会场尚未落盘：回退到内存中的同 ID 布局，避免"一按生成就空"
                if (venueLayout == null && _currentLayout != null && _currentLayout.Id == request.LayoutId)
                    venueLayout = _currentLayout;
                _currentLayout = venueLayout;
                if (venueLayout != null)
                {
                    seats = venueLayout.Seats;
                    // 应用障碍物 (已在保存时处理，但为确保安全再次处理)
                    ObstacleProcessor.ApplyObstacles(venueLayout);
                }
                else
                {
                    seats = new List<Seat>();
                }
            }
            else
            {
                seats = BuildSeatsFromRequest(request);
            }

            // 3. 创建工作区（座位克隆：工作区以 IsAvailable 表示占用，避免污染 _currentLayout 的物理可用性）
            var workspace = new SeatingWorkspace(students, CloneSeatsForWorkspace(seats),
                _serviceProvider.GetService<ILogger<SeatingWorkspace>>());
            _currentWorkspace = workspace;
            _currentDatasetId = request.DatasetId;

            // 3b. 清理已删除数据源的策略配置（避免无效配置残留磁盘）
            if (!string.IsNullOrEmpty(request.LayoutId))
                await CleanupOrphanedDatasetConfigsAsync(cancellationToken);

            // 3c. 从历史快照恢复前排历史，实现跨会话轮换
            if (!string.IsNullOrEmpty(request.LayoutId))
            {
                var frontRowStrategy = _serviceProvider
                    .GetServices<ISeatingStrategy>().OfType<FrontRowRotationStrategy>().FirstOrDefault();
                int windowSize = frontRowStrategy?.Config.HistoryWindowSize ?? 10;
                var historyLoader = _serviceProvider.GetRequiredService<FrontRowHistoryLoader>();
                await historyLoader.PopulateFrontRowHistoryAsync(
                    workspace, request.LayoutId, windowSize, cancellationToken);

                // 3d. 加载同桌不重复历史（过去的同桌对）
                var noRepeat = _serviceProvider.GetServices<IDependentSeatingStrategy>()
                    .OfType<NoRepeatDeskMateStrategy>().FirstOrDefault();
                if (noRepeat != null && noRepeat.IsEnabled)
                {
                    var ndLoader = _serviceProvider.GetRequiredService<NoRepeatDeskMateHistoryLoader>();
                    await ndLoader.PopulateDeskMateHistoryAsync(
                        workspace, request.LayoutId, noRepeat.Config.HistoryWindowSize, noRepeat, cancellationToken);
                }
            }

            // 4. 获取内置策略（缓存 - 内置策略，不变异）
            var builtInStrategies = _cachedStrategies ??= [.. _serviceProvider.GetServices<ISeatingStrategy>()];

            // 4b. 获取内置依赖策略（提前解析，供配置恢复和后续步骤共用）
            var builtInDependents = _cachedDependentStrategies ??= [.. _serviceProvider.GetServices<IDependentSeatingStrategy>()];

            // 4c. 恢复持久化的策略配置（Priority、IsEnabled、Parameters），覆盖重启后默认值
            await RestorePersistedStrategyConfigsAsync(
                builtInStrategies, builtInDependents, cancellationToken);

            // 5. 排除标记为不可见（visible=false）的策略
            var strategies = new List<ISeatingStrategy>(builtInStrategies);
            var invisibleIds = _manifestProvider.GetBuiltInManifests()
                .Where(m => !m.Visible)
                .Select(m => m.Id)
                .ToHashSet();
            strategies = [.. strategies.Where(s => !invisibleIds.Contains(s.Id))];

            // 6a. 互斥归一化：在按请求过滤策略之前先按完整可见配置解析，
            // 使 UI 的有效策略判定与生成结果使用同一口径；同时纳入依赖策略。
            var manifestMap = _manifestProvider.GetBuiltInManifests()
                .GroupBy(m => m.Id, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            var visibleDependents = builtInDependents
                .Where(d => !invisibleIds.Contains(d.Id))
                .ToList();
            var activationEntries = StrategyActivationEntryBuilder.Build(
                strategies,
                visibleDependents,
                manifestMap);
            var conflictResolution = StrategyConflictRules.Resolve(activationEntries);
            var disabledByConflict = conflictResolution.DisabledByConflictIds;
            if (disabledByConflict.Count > 0)
            {
                foreach (var disabledId in disabledByConflict)
                {
                    logger.LogWarning(
                        "策略 {StrategyId} 与已启用的互斥策略冲突，本次生成跳过该策略并保留原有策略",
                        disabledId);
                    if (string.Equals(disabledId, RowShiftStrategy.StrategyId, StringComparison.Ordinal))
                    {
                        workspace.LogWarning(
                            RowShiftStrategy.StrategyId,
                            RowShiftStrategy.DisplayNameConst,
                            RowShiftStrategy.ConflictAutoDisabledMessageKey);
                    }
                }

                strategies = [.. strategies.Where(s => !disabledByConflict.Contains(s.Id))];
                visibleDependents = [.. visibleDependents.Where(d => !disabledByConflict.Contains(d.Id))];
            }

            // 6. 按请求过滤策略
            if (!request.UseDefaultStrategies && request.StrategyIds.Count != 0)
            {
                strategies = [.. strategies.Where(s => request.StrategyIds.Contains(s.Id))];
            }

            // 6b. 同步 FrontRowCount / SeatsPerDesk 到策略配置
            if (venueLayout?.Metadata is GridLayoutMetadata gridMeta)
            {
                var frontRowStrategy = strategies.OfType<FrontRowRotationStrategy>().FirstOrDefault();
                frontRowStrategy?.SetFrontRowCount(gridMeta.FrontRowCount);

                var deskMate = _serviceProvider.GetServices<IDependentSeatingStrategy>()
                    .OfType<DeskMateStrategy>().FirstOrDefault();
                deskMate?.SetSeatsPerDesk(gridMeta.SeatsPerDesk);

                var noRepeat = _serviceProvider.GetServices<IDependentSeatingStrategy>()
                    .OfType<NoRepeatDeskMateStrategy>().FirstOrDefault();
                noRepeat?.SetSeatsPerDesk(gridMeta.SeatsPerDesk);

                var genderDeskMate = _serviceProvider.GetServices<IDependentSeatingStrategy>()
                    .OfType<GenderDeskMateStrategy>().FirstOrDefault();
                genderDeskMate?.SetSeatsPerDesk(gridMeta.SeatsPerDesk);

                var noDeskMate = _serviceProvider.GetServices<IDependentSeatingStrategy>()
                    .OfType<NoDeskMateStrategy>().FirstOrDefault();
                noDeskMate?.SetSeatsPerDesk(gridMeta.SeatsPerDesk);
            }
            else if (venueLayout?.Metadata is PolarLayoutMetadata polarMeta)
            {
                var frontRowStrategy = strategies.OfType<FrontRowRotationStrategy>().FirstOrDefault();
                frontRowStrategy?.SetFrontRowCount(polarMeta.FrontRowCount);
            }

            // 6c. 加载代码块配置并应用到 FixedSeat / DeskMate 策略
            await ApplyCodeBlockConfigsAsync(strategies, request, venueLayout, cancellationToken);

            // 6c-b. 收集约束学生 ID 并注入 DefragStrategy（固定座位 + DeskMate 组）
            var defragStrategy = strategies.OfType<DefragStrategy>().FirstOrDefault();
            if (defragStrategy != null && defragStrategy.IsEnabled)
            {
                var constrainedIds = new HashSet<string>();
                // 固定座位上的学生
                foreach (var seat in workspace.FindSeats(s => s.IsFixed && s.OccupantId is not null))
                    constrainedIds.Add(seat.OccupantId!);
                // DeskMate 组内学生
                var deskMate = _serviceProvider.GetServices<IDependentSeatingStrategy>()
                    .OfType<DeskMateStrategy>().FirstOrDefault();
                if (deskMate != null)
                {
                    foreach (var group in deskMate.Config.Groups)
                    {
                        foreach (var sid in group.StudentIds)
                            constrainedIds.Add(sid);
                    }
                }
                defragStrategy.SetConstrainedStudentIds(constrainedIds);
                logger.LogInformation("Defrag：已注入 {Count} 个约束学生 ID", constrainedIds.Count);
            }

            // 6d. 收集依赖策略并注入到 RandomFill
            var dependentStrategies = new List<IDependentSeatingStrategy>();
            dependentStrategies.AddRange(visibleDependents);

            // 注入依赖策略到 RandomFill
            var randomFill = strategies.OfType<RandomFillStrategy>().FirstOrDefault();
            if (randomFill != null && dependentStrategies.Count > 0)
            {
                randomFill.LoadDependentStrategies(dependentStrategies);
                logger.LogInformation("已将 {Count} 个依赖策略注入 RandomFill", dependentStrategies.Count);
            }

            // 7. 执行策略管道
            var pipeline = new StrategyExecutionPipeline(strategies);
            var effectiveRowShift = strategies.OfType<RowShiftStrategy>().FirstOrDefault();
            if (effectiveRowShift is not null && effectiveRowShift.IsEnabled)
            {
                bool layoutSupported = !string.IsNullOrEmpty(request.LayoutId)
                    ? venueLayout is not null
                        && RowShiftSupport.IsSupportedLayout(venueLayout.Metadata, venueLayout.Seats)
                    : RowShiftSupport.IsSupportedRequest(request.LayoutType, seats);
                if (!layoutSupported)
                {
                    throw new InvalidOperationException(RowShiftSupport.UnsupportedLayoutMessage);
                }

                var gridMetadata = venueLayout?.Metadata as GridLayoutMetadata;
                int gridRows = gridMetadata?.ColumnRowCounts is { Count: > 0 }
                    ? gridMetadata.ColumnRowCounts.Max()
                    : gridMetadata?.Rows ?? 0;
                int gridColumns = gridMetadata?.Columns ?? 0;
                foreach (var gridSeat in workspace.FindSeats(_ => true).OfType<GridSeat>())
                {
                    gridRows = Math.Max(gridRows, gridSeat.Row);
                    gridColumns = Math.Max(gridColumns, gridSeat.Column);
                }
                workspace.Context.GridRows = gridRows > 0 ? gridRows : null;
                workspace.Context.GridColumns = gridColumns > 0 ? gridColumns : null;

                var historyLoader = _serviceProvider.GetService<RowShiftHistoryLoader>();
                RowShiftBaseSnapshot? baseSnapshot = null;
                if (historyLoader is not null && !string.IsNullOrEmpty(request.LayoutId))
                {
                    baseSnapshot = await historyLoader.LoadLatestAsync(
                        request.LayoutId,
                        request.DatasetId ?? string.Empty,
                        cancellationToken);
                }

                workspace.Context.PreviousSeatIds = baseSnapshot?.SeatIds;
                workspace.Context.PreviousAssignments = baseSnapshot?.Assignments;
            }

            await pipeline.ExecuteAsync(workspace, progress, cancellationToken);

            // 8. 解决冲突
            var conflictResolver = _serviceProvider.GetService<IConflictResolver>();
            if (conflictResolver != null)
            {
                var conflictResult = conflictResolver.Resolve(workspace);
                if (!conflictResult.Success)
                {
                    progress?.Report(new SeatingProgress
                    {
                        CurrentStep = 1,
                        TotalSteps = 1,
                        StatusMessage = $"检测到 {conflictResult.Conflicts.Count} 个冲突，已自动处理"
                    });
                }
            }

            // 9. 快照不再自动保存，由用户手动触发 SaveToSnapshot 命令
            // CreateSnapshotAsync 会在保存时生成完整的元数据（哈希、嵌入会场等）

            progress?.Report(new SeatingProgress
            {
                CurrentStep = 1,
                TotalSteps = 1,
                StatusMessage = "座位生成完成"
            });

            // 记录排座生成遥测
            try
            {
                var telemetry = _serviceProvider.GetService<ITelemetryService>();
                telemetry?.RecordSeatingGeneration(
                    success: true,
                    studentCount: students.Count,
                    venueCount: seats.Count,
                    strategyCount: strategies.Count);
            }
            catch { /* 遥测未注册时静默处理 */ }

            stateGuard.Commit();
            return workspace;
        }

        /// <inheritdoc />
        public async Task ExportSeatingPlanAsync(
    SeatingWorkspace workspace,
    ClassroomLayoutDefinition? layout,
    string path,
    ExportOptions options,
    CancellationToken cancellationToken = default)
        {
            logger.LogInformation("开始导出座位：格式={Format}，路径={Path}", options.Format, path);
            try
            {
                ISeatingPlanExporter? exporter = _exporters.FirstOrDefault(e => e.Format == options.Format) ?? throw new NotSupportedException($"No exporter registered for format {options.Format}.");
                if (layout != null)
                {
                    if (options.Format == ExportFormat.Excel)
                        options.Recovery = await BuildRecoveryPayloadAsync(layout, workspace, options, cancellationToken);
                    var assignments = workspace.BuildSeatingPlan().Assignments;
                    var studentNames = workspace.Students.ToDictionary(s => s.Id, s => s.Name);
                    var model = LayoutSeatingExportModel.FromLayout(layout, assignments, studentNames, options.Texts);
                    model.ApplyPerspective(options.Perspective);
                    await exporter.ExportLayoutAsync(model, path, options, cancellationToken);
                }
                else
                {
                    var plan = workspace.BuildSeatingPlan();
                    await exporter.ExportAsync(plan, path, options, cancellationToken);
                }
                logger.LogInformation("座位导出完成：格式={Format}，路径={Path}", options.Format, path);

                // 记录导出成功遥测
                try
                {
                    var telemetry = _serviceProvider.GetService<ITelemetryService>();
                    telemetry?.RecordExport(options.Format.ToString(), success: true);
                }
                catch { /* 遥测未注册时静默处理 */ }
            }
            catch (Exception ex)
            {
                // 记录导出失败遥测
                try
                {
                    var telemetry = _serviceProvider.GetService<ITelemetryService>();
                    telemetry?.RecordExport(options.Format.ToString(), success: false);
                    telemetry?.RecordError("export", ex.Message.Length > 200 ? ex.Message[..200] : ex.Message);
                }
                catch { /* 遥测未注册时静默处理 */ }
                throw;
            }
        }

        /// <summary>
        /// 导出座位安排为字节流（WASM/浏览器端）：模型构建逻辑与文件版一致。
        /// </summary>
        public async Task<byte[]> ExportSeatingPlanBytesAsync(
            SeatingWorkspace workspace,
            ClassroomLayoutDefinition? layout,
            ExportOptions options,
            CancellationToken cancellationToken = default)
        {
            ISeatingPlanExporter? exporter = _exporters.FirstOrDefault(e => e.Format == options.Format)
                ?? throw new NotSupportedException($"No exporter registered for format {options.Format}.");
            if (layout != null)
            {
                if (options.Format == ExportFormat.Excel)
                    options.Recovery = await BuildRecoveryPayloadAsync(layout, workspace, options, cancellationToken);
                var assignments = workspace.BuildSeatingPlan().Assignments;
                var studentNames = workspace.Students.ToDictionary(s => s.Id, s => s.Name);
                var model = LayoutSeatingExportModel.FromLayout(layout, assignments, studentNames, options.Texts);
                model.ApplyPerspective(options.Perspective);
                return await exporter.ExportLayoutBytesAsync(model, options, cancellationToken);
            }
            var plan = workspace.BuildSeatingPlan();
            return await exporter.ExportBytesAsync(plan, options, cancellationToken);
        }

        /// <summary>
        /// 构建 xlsx 恢复载荷：会场与名单**一律取自内存**（当前布局 + 工作区学生），不读仓储原文。
        /// 这样"从快照回滚后""临时导入后"导出的产物不会出现"网格来自 A 版布局、载荷是 B 版"的错版。
        /// </summary>
        private async Task<SeatingRecoveryPayload> BuildRecoveryPayloadAsync(
            ClassroomLayoutDefinition layout,
            SeatingWorkspace workspace,
            ExportOptions options,
            CancellationToken ct)
        {
            var students = workspace.Students.ToList();

            var venueFile = new VenueFile
            {
                Version = SeatFlow.Infrastructure.Migration.FileVersionInfo.GetCurrentVersion("venue"),
                VenueId = layout.Id,
                Layout = layout
            };
            venueFile.ContentHash = SeatFlow.Infrastructure.Utils.ContentHashHelper.ComputeVenueContentHash(venueFile);

            var datasetName = await ResolveDatasetNameAsync(ct);
            var rosterFile = new RosterFile
            {
                Version = SeatFlow.Infrastructure.Migration.FileVersionInfo.GetCurrentVersion("roster"),
                Description = datasetName,
                Students = students
            };
            rosterFile.StudentsHash = SeatFlow.Infrastructure.Utils.ContentHashHelper.ComputeRosterStudentsHash(students);

            // 重名判定与导入端同一归一化口径（Trim / 全角空格 / 零宽字符）
            var duplicateNames = students
                .GroupBy(s => SeatFlow.Core.Utilities.NameNormalizer.Normalize(s.Name), StringComparer.Ordinal)
                .Where(g => g.Count() > 1)
                .Select(g => g.Key)
                .ToHashSet(StringComparer.Ordinal);

            return new SeatingRecoveryPayload
            {
                AppVersion = GetAppVersion(),
                Perspective = options.Perspective.ToString(),
                Venue = new RecoveryVenue
                {
                    Id = layout.Id,
                    Name = layout.Name,
                    ContentHash = venueFile.ContentHash,
                    File = venueFile
                },
                Roster = new RecoveryRoster
                {
                    Id = _currentDatasetId ?? string.Empty,
                    Name = datasetName,
                    StudentsHash = rosterFile.StudentsHash,
                    File = rosterFile
                },
                Grid = BuildRecoveryGrid(layout, workspace, options.Texts),
                ExpectedAssignments = workspace.BuildSeatingPlan().Assignments,
                Marks = students
                    .Where(s => duplicateNames.Contains(SeatFlow.Core.Utilities.NameNormalizer.Normalize(s.Name)))
                    .Select(s => s.Id)
                    .ToList(),
                Texts = new RecoveryTexts
                {
                    Unassigned = options.Texts.Unassigned,
                    Podium = options.Texts.Podium
                }
            };
        }

        /// <summary>
        /// 把学生视角的可视网格（讲台/过道/座位/空白）映射成"格子 → 座位 ID"，
        /// 供导入端按行列还原座位，不依赖文案或重新推算布局。
        /// </summary>
        private static RecoveryGrid BuildRecoveryGrid(
            ClassroomLayoutDefinition layout,
            SeatingWorkspace workspace,
            ExportTexts texts)
        {
            var studentNames = workspace.Students.ToDictionary(s => s.Id, s => s.Name);
            var model = LayoutSeatingExportModel.FromLayout(
                layout, workspace.BuildSeatingPlan().Assignments, studentNames, texts);

            var grid = new RecoveryGrid
            {
                LayoutType = model.LayoutType.ToString(),
                RowCount = model.Rows.Count,
                ColCount = model.Rows.Count > 0 ? model.Rows.Max(r => r.Cells.Count) : 0,
                LeftMargin = model.HasLeftMargin,
                RightMargin = model.HasRightMargin
            };

            for (var r = 0; r < model.Rows.Count; r++)
            {
                var row = model.Rows[r];
                for (var c = 0; c < row.Cells.Count; c++)
                {
                    var cell = row.Cells[c];
                    string? kind = cell.IsSeat ? RecoveryGridCellKinds.Seat
                        : cell.IsAisle ? RecoveryGridCellKinds.Aisle
                        : cell.IsPodium ? RecoveryGridCellKinds.Podium
                        : null;
                    if (kind is null) continue;

                    grid.Cells.Add(new RecoveryGridCell
                    {
                        R = r + 1,
                        C = c + 1,
                        Kind = kind,
                        SeatId = cell.SeatId
                    });
                }
            }

            return grid;
        }

        private async Task<string> ResolveDatasetNameAsync(CancellationToken ct)
        {
            if (string.IsNullOrEmpty(_currentDatasetId)) return string.Empty;
            try
            {
                var datasets = await _datasetRepo.ListAsync(ct);
                return datasets?.FirstOrDefault(d => d.Id == _currentDatasetId)?.Name ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        private static string GetAppVersion()
            => typeof(ApplicationFacade).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
               ?? string.Empty;

        /// <inheritdoc />
        public async Task<bool> ExecuteCommandAsync(IUndoableCommand command, CancellationToken cancellationToken = default, bool recordInHistory = true)
        {
            if (_currentWorkspace == null) return false;

            if (!recordInHistory)
            {
                // 直接在工作区上执行命令，不记录到 CommandHistory，避免与 ViewModel 的快照历史双重累积
                return await command.ExecuteAsync(_currentWorkspace, cancellationToken);
            }

            return await _history.ExecuteAsync(command, _currentWorkspace, cancellationToken);
        }

        /// <inheritdoc />
        public Task<bool> UndoAsync(CancellationToken cancellationToken = default)
        {
            if (_currentWorkspace == null) return Task.FromResult(false);
            return _history.UndoAsync(_currentWorkspace, cancellationToken);
        }

        /// <inheritdoc />
        public Task<bool> RedoAsync(CancellationToken cancellationToken = default)
        {
            if (_currentWorkspace == null) return Task.FromResult(false);
            return _history.RedoAsync(_currentWorkspace, cancellationToken);
        }

        /// <inheritdoc />
        public Task<SeatingWorkspace?> GetCurrentWorkspaceAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(_currentWorkspace);

        /// <inheritdoc />
        public Task<ClassroomLayoutDefinition?> GetCurrentLayoutAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(_currentLayout);

        /// <inheritdoc />
        public void ClearWorkspace()
        {
            _currentWorkspace = null;
            _currentLayout = null;
            _currentDatasetId = null;
            _importedParse = null;
        }

        /// <inheritdoc />
        public async Task<SeatingWorkspace> CreateEmptyWorkspaceAsync(
            string layoutId, string datasetId, CancellationToken cancellationToken = default)
        {
            // 1. 加载会场布局
            var layout = await _venueRepo.LoadAsync(layoutId, cancellationToken);
            _currentLayout = layout;

            // 2. 加载学生数据
            var students = await _datasetRepo.LoadAsync(datasetId, cancellationToken) ?? [];

            // 3. 获取座位列表
            List<Seat> seats;
            if (layout != null)
            {
                seats = layout.Seats;
                ObstacleProcessor.ApplyObstacles(layout);
            }
            else
            {
                seats = [];
            }

            // 4. 创建工作区（不执行策略管道；同样克隆座位避免污染布局对象）
            var workspace = new SeatingWorkspace(students, CloneSeatsForWorkspace(seats),
                _serviceProvider.GetService<ILogger<SeatingWorkspace>>());
            _currentWorkspace = workspace;
            _currentDatasetId = datasetId;

            logger.LogDebug("空白工作区已创建：{LayoutId}，{StudentCount} 学生，{SeatCount} 座位",
                layoutId, students.Count, seats.Count);

            return workspace;
        }

        // ──────────────────────────── 工作台 xlsx 产物恢复 ────────────────────────────

        /// <inheritdoc />
        public async Task<SeatingResultParse> ParseSeatingResultAsync(byte[] content, CancellationToken ct = default)
        {
            var reader = _resultReader ?? _serviceProvider.GetService<ISeatingResultReader>()
                ?? throw new InvalidOperationException("未注册 ISeatingResultReader，无法解析恢复载荷");

            // EPPlus 解析是同步且可能较慢：放到线程池，保证 UI 侧的超时/取消能真正生效
            return await Task.Run(() => reader.Read(content), ct).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<SeatingResultPlan?> PreviewImportedSaveAsync(CancellationToken ct = default)
            => _importedParse is null ? null : await PrepareSeatingResultAsync(_importedParse, ct).ConfigureAwait(false);

        /// <inheritdoc />
        public async Task<SeatingResultPlan> PrepareSeatingResultAsync(SeatingResultParse parse, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            if (parse.Status != SeatingResultStatus.Ok || parse.Payload is null)
                throw new InvalidOperationException("恢复载荷未成功解析，无法准备导入");

            var payload = parse.Payload;
            var students = payload.Roster.File.Students;

            var byName = new Dictionary<string, List<Student>>(StringComparer.Ordinal);
            foreach (var student in students)
            {
                var key = NormalizeName(student.Name);
                if (!byName.TryGetValue(key, out var list))
                    byName[key] = list = [];
                list.Add(student);
            }
            var byId = students.GroupBy(s => s.Id, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

            var unassignedText = NormalizeName(payload.Texts.Unassigned);
            var assignments = new Dictionary<string, string>(StringComparer.Ordinal);
            var taken = new HashSet<string>(StringComparer.Ordinal);
            var issues = new List<SeatingResultIssue>();

            foreach (var cell in parse.CellTexts)
            {
                var text = NormalizeName(cell.Text);
                if (text.Length == 0 || text == unassignedText) continue;

                string? studentId = null;
                if (cell.MarkIndex is { } mark && mark >= 0 && mark < payload.Marks.Count)
                {
                    var markedId = payload.Marks[mark];
                    if (byId.ContainsKey(markedId)) studentId = markedId;   // 标记可能指向已不存在的学生
                }

                if (studentId is null)
                {
                    if (!byName.TryGetValue(text, out var candidates) || candidates.Count == 0)
                    {
                        issues.Add(new SeatingResultIssue(SeatingResultIssueKind.UnknownText, cell.SeatId, cell.Text, []));
                        continue;
                    }
                    if (candidates.Count > 1)
                    {
                        issues.Add(new SeatingResultIssue(SeatingResultIssueKind.AmbiguousName, cell.SeatId, cell.Text,
                            candidates.Select(c => c.Name).Distinct(StringComparer.Ordinal).ToList()));
                        continue;
                    }
                    studentId = candidates[0].Id;
                }

                if (!taken.Add(studentId))
                {
                    var id = studentId;
                    issues.Add(new SeatingResultIssue(SeatingResultIssueKind.DuplicateSeat, cell.SeatId, cell.Text,
                        [byId.TryGetValue(id, out var dup) ? dup.Name : cell.Text]));
                    continue;
                }

                assignments[cell.SeatId] = studentId;

                if (payload.ExpectedAssignments.TryGetValue(cell.SeatId, out var expectedId) &&
                    !string.Equals(expectedId, studentId, StringComparison.Ordinal))
                {
                    issues.Add(new SeatingResultIssue(SeatingResultIssueKind.TextDiffersFromExport, cell.SeatId, cell.Text,
                        [byId.TryGetValue(expectedId, out var expected) ? expected.Name : expectedId]));
                }
            }

            // 会场落盘计划：缺失才写、哈希一致跳过、内容不同不覆盖
            var venueWrite = SeatingVenueWrite.Write;
            string? existingVenueHash = null;
            try
            {
                existingVenueHash = await _venueRepo.GetContentHashAsync(payload.Venue.Id, ct);
            }
            catch (Exception ex)
            {
                // 半截/损坏的会场文件不应让后续每次导入都失败：按"本机缺失"处理
                logger.LogWarning(ex, "读取会场哈希失败，按缺失处理：{VenueId}", payload.Venue.Id);
            }
            if (!string.IsNullOrEmpty(existingVenueHash))
            {
                venueWrite = string.Equals(existingVenueHash, payload.Venue.ContentHash, StringComparison.OrdinalIgnoreCase)
                    ? SeatingVenueWrite.Skip
                    : SeatingVenueWrite.Conflict;
                if (venueWrite == SeatingVenueWrite.Conflict)
                    issues.Add(new SeatingResultIssue(SeatingResultIssueKind.VenueConflict, null, payload.Venue.Name, []));
            }

            // 名单落盘计划：缺失才写、哈希一致跳过、内容不同写副本
            var rosterWrite = SeatingRosterWrite.Write;
            if (!string.IsNullOrEmpty(payload.Roster.Id))
            {
                var existing = await _datasetRepo.LoadAsync(payload.Roster.Id, ct);
                if (existing is not null)
                {
                    var hash = SeatFlow.Infrastructure.Utils.ContentHashHelper.ComputeRosterStudentsHash(existing);
                    rosterWrite = string.Equals(hash, payload.Roster.StudentsHash, StringComparison.OrdinalIgnoreCase)
                        ? SeatingRosterWrite.Skip
                        : SeatingRosterWrite.Copy;
                }
            }

            return new SeatingResultPlan
            {
                Assignments = assignments,
                Issues = issues,
                VenueWrite = venueWrite,
                RosterWrite = rosterWrite,
                SeatCount = parse.CellTexts.Count,
                ExpectedCount = payload.ExpectedAssignments.Count
            };
        }

        /// <inheritdoc />
        public async Task<SeatingResultCommit> CommitSeatingResultAsync(
            SeatingResultParse parse,
            SeatingResultPlan plan,
            SeatingResultMode mode,
            CancellationToken ct = default,
            string? snapshotDescription = null)
        {
            if (parse.Status != SeatingResultStatus.Ok || parse.Payload is null)
                throw new InvalidOperationException("恢复载荷未成功解析，无法提交导入");

            var payload = parse.Payload;
            var issues = plan.Issues.ToList();
            var students = payload.Roster.File.Students;
            var persisted = new ImportPersistence(
                payload.Venue.Id,
                payload.Venue.Name,
                string.IsNullOrEmpty(payload.Roster.Id) ? NewDatasetId() : payload.Roster.Id,
                payload.Roster.Name,
                false,
                false);

            if (mode == SeatingResultMode.Import)
            {
                persisted = await PersistImportedFilesAsync(payload, plan, ct);
                issues.AddRange(persisted.Issues);
            }

            var venueId = persisted.VenueId;
            var datasetId = persisted.DatasetId;
            var datasetName = persisted.DatasetName;
            var venueWritten = persisted.VenueWritten;
            var rosterWritten = persisted.RosterWritten;

            // 重建工作区（内存）
            var layout = payload.Venue.File.Layout;
            ObstacleProcessor.ApplyObstacles(layout);
            _currentLayout = layout;
            _currentWorkspace = new SeatingWorkspace(
                students,
                CloneSeatsForWorkspace(layout.Seats),
                _serviceProvider.GetService<ILogger<SeatingWorkspace>>());
            _currentWorkspace.ApplySnapshotAssignments(plan.Assignments);
            _currentDatasetId = datasetId;
            _importedParse = parse;

            string? snapshotId = null;
            if (mode == SeatingResultMode.Import)
            {
                var extraMetadata = new Dictionary<string, object>
                {
                    ["importedFrom"] = new Dictionary<string, object?>
                    {
                        ["exportedAt"] = payload.ExportedAt.ToString("O"),
                        ["payloadSha256"] = parse.PayloadSha256 ?? string.Empty,
                        ["venueName"] = payload.Venue.Name,
                        ["datasetName"] = payload.Roster.Name
                    }
                };
                var description = snapshotDescription
                    ?? $"从 xlsx 导入 {DateTime.Now:yyyy-MM-dd HH:mm}";
                var snapshot = await SaveSnapshotCoreAsync(description, extraMetadata, ct);
                snapshotId = snapshot?.Id;
            }

            logger.LogInformation("工作台恢复完成：模式={Mode}，会场={VenueId}，名单={DatasetId}，分配 {Count} 条",
                mode, venueId, datasetId, plan.Assignments.Count);

            return new SeatingResultCommit
            {
                VenueId = venueId,
                VenueName = payload.Venue.Name,
                DatasetId = datasetId,
                DatasetName = datasetName,
                VenueWritten = venueWritten,
                RosterWritten = rosterWritten,
                SnapshotId = snapshotId,
                Issues = issues,
                Mode = mode
            };
        }

        /// <inheritdoc />
        public async Task<SeatingResultCommit?> SaveImportedResultAsync(
            CancellationToken ct = default,
            string? snapshotDescription = null,
            bool saveVenueAsNew = false,
            string venueCopySuffix = " (导入)")
        {
            if (_importedParse?.Payload is null) return null;

            var payload = _importedParse.Payload;
            var plan = await PrepareSeatingResultAsync(_importedParse, ct);

            // 只补写文件 + 针对"当前工作区"写快照：绝不重放载荷里的分配，
            // 否则用户在临时态下做的微调会被 xlsx 的内容静默覆盖。
            var persisted = await PersistImportedFilesAsync(payload, plan, ct, saveVenueAsNew, venueCopySuffix);

            if (persisted.VenueWritten)
                _currentLayout = payload.Venue.File.Layout;
            _currentDatasetId = persisted.DatasetId;

            var extraMetadata = new Dictionary<string, object>
            {
                ["importedFrom"] = new Dictionary<string, object?>
                {
                    ["exportedAt"] = payload.ExportedAt.ToString("O"),
                    ["payloadSha256"] = _importedParse.PayloadSha256 ?? string.Empty,
                    ["venueName"] = payload.Venue.Name,
                    ["datasetName"] = payload.Roster.Name
                }
            };
            var description = snapshotDescription ?? $"从 xlsx 导入 {DateTime.Now:yyyy-MM-dd HH:mm}";
            var snapshot = await SaveSnapshotCoreAsync(description, extraMetadata, ct);

            return new SeatingResultCommit
            {
                VenueId = persisted.VenueId,
                VenueName = persisted.VenueName,
                DatasetId = persisted.DatasetId,
                DatasetName = persisted.DatasetName,
                VenueWritten = persisted.VenueWritten,
                RosterWritten = persisted.RosterWritten,
                SnapshotId = snapshot?.Id,
                Issues = persisted.Issues,
                Mode = SeatingResultMode.Import
            };
        }

        /// <summary>导入落盘结果（供 Commit 与 SaveImportedResult 共用）。</summary>
        private sealed record ImportPersistence(
            string VenueId,
            string VenueName,
            string DatasetId,
            string DatasetName,
            bool VenueWritten,
            bool RosterWritten)
        {
            public IReadOnlyList<SeatingResultIssue> Issues { get; init; } = [];
        }

        /// <summary>
        /// 按计划补写会场/名单：会场缺失才写、哈希一致跳过、内容不同不覆盖（可另存新会场）；
        /// 名单内容不同写副本。写失败抛出带上下文的异常，绝不写快照。
        /// </summary>
        private async Task<ImportPersistence> PersistImportedFilesAsync(
            SeatingRecoveryPayload payload,
            SeatingResultPlan plan,
            CancellationToken ct,
            bool saveVenueAsNew = false,
            string venueCopySuffix = " (导入)")
        {
            var issues = plan.Issues
                .Where(i => i.Kind is not (SeatingResultIssueKind.RosterCopied or SeatingResultIssueKind.VenueConflict))
                .ToList();

            var venueId = payload.Venue.Id;
            var venueName = payload.Venue.Name;
            var venueWrite = plan.VenueWrite;

            if (saveVenueAsNew && venueWrite == SeatingVenueWrite.Conflict)
            {
                venueId = NewDatasetId();
                venueName = payload.Venue.Name + venueCopySuffix;
                var layout = payload.Venue.File.Layout;
                layout.Id = venueId;
                layout.Name = venueName;
                payload.Venue.File.VenueId = venueId;
                payload.Venue.File.ContentHash = SeatFlow.Infrastructure.Utils.ContentHashHelper
                    .ComputeVenueContentHash(payload.Venue.File);
                payload.Venue.Id = venueId;
                payload.Venue.Name = venueName;
                payload.Venue.ContentHash = payload.Venue.File.ContentHash;
                venueWrite = SeatingVenueWrite.Write;
            }

            var datasetId = string.IsNullOrEmpty(payload.Roster.Id) ? NewDatasetId() : payload.Roster.Id;
            var datasetName = payload.Roster.Name;
            var venueWritten = false;
            var rosterWritten = false;

            if (venueWrite == SeatingVenueWrite.Write)
            {
                // 障碍物先应用：它影响座位 IsAvailable，进而影响内容哈希（否则写完立刻"布局变更"）
                ObstacleProcessor.ApplyObstacles(payload.Venue.File.Layout);
                try
                {
                    await _venueRepo.SaveAsync(venueId, payload.Venue.File.Layout, ct);
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException($"写入会场「{venueName}」失败：{ex.Message}", ex);
                }
                venueWritten = true;

                // 语义级保真：写完回读哈希，不一致则告警（不改写、不静默）
                try
                {
                    var writtenHash = await _venueRepo.GetContentHashAsync(venueId, ct);
                    if (!string.IsNullOrEmpty(writtenHash) &&
                        !string.Equals(writtenHash, payload.Venue.ContentHash, StringComparison.OrdinalIgnoreCase))
                    {
                        issues.Add(new SeatingResultIssue(SeatingResultIssueKind.VenueConflict, null, venueName, []));
                    }
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "回读会场哈希失败：{VenueId}", venueId);
                }
            }
            else if (venueWrite == SeatingVenueWrite.Conflict)
            {
                issues.Add(new SeatingResultIssue(SeatingResultIssueKind.VenueConflict, null, venueName, []));
            }

            if (plan.RosterWrite is SeatingRosterWrite.Write or SeatingRosterWrite.Copy)
            {
                if (plan.RosterWrite == SeatingRosterWrite.Copy)
                {
                    datasetId = NewDatasetId();
                    datasetName = $"{datasetName} (导入)";
                    issues.Add(new SeatingResultIssue(SeatingResultIssueKind.RosterCopied, null, datasetName, []));
                }

                var originalFileName = payload.Roster.File.Metadata.TryGetValue("originalFileName", out var ofn)
                    ? ofn?.ToString()
                    : null;
                try
                {
                    await _datasetRepo.SaveAsync(datasetId, datasetName, payload.Roster.File.Students, originalFileName, ct);
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException($"写入名单「{datasetName}」失败：{ex.Message}", ex);
                }
                rosterWritten = true;
            }

            return new ImportPersistence(venueId, venueName, datasetId, datasetName, venueWritten, rosterWritten)
            {
                Issues = issues
            };
        }

        /// <summary>由当前内存布局构造会场文件（哈希与落盘端同口径）。</summary>
        private static VenueFile BuildVenueFileFromCurrentLayout(ClassroomLayoutDefinition layout)
        {
            var file = new VenueFile
            {
                Version = SeatFlow.Infrastructure.Migration.FileVersionInfo.GetCurrentVersion("venue"),
                VenueId = layout.Id,
                Layout = layout
            };
            file.ContentHash = SeatFlow.Infrastructure.Utils.ContentHashHelper.ComputeVenueContentHash(file);
            return file;
        }

        /// <summary>文本归一：与导出端的重名判定共用同一实现。</summary>
        private static string NormalizeName(string? text) => SeatFlow.Core.Utilities.NameNormalizer.Normalize(text);

        private static string NewDatasetId() => Guid.NewGuid().ToString("N")[..8];

        /// <summary>轮转旧快照：超出上限删除最旧的。</summary>
        private async Task RotateSnapshotsAsync(string venueId, CancellationToken ct)
        {
            var settings = await _appSettingsRepo.LoadAsync(ct);
            int max = settings.MaxSnapshotsPerVenue;
            if (max <= 0) return;

            var snapshots = (await _snapshotRepository.ListByVenueAsync(venueId, ct))
                .OrderBy(s => s.CreatedAt).ToList();
            while (snapshots.Count > max)
            {
                try { await _snapshotRepository.DeleteAsync(snapshots[0].Id, ct); }
                catch (Exception ex) { logger.LogWarning(ex, "快照轮转删除失败：{Id}", snapshots[0].Id); }
                snapshots.RemoveAt(0);
            }
        }

        /// <summary>检查快照关联会场的完整性。返回 (exists, hashMatch)。</summary>
        public async Task<(bool Exists, bool HashMatch)> CheckVenueIntegrityAsync(
            string venueId, string? snapshotVenueHash, CancellationToken ct = default)
        {
            var curHash = await _venueRepo.GetContentHashAsync(venueId, ct);
            if (curHash == null) return (false, false); // 会场文件不存在
            if (snapshotVenueHash == null) return (true, true); // 旧快照无哈希，默认匹配
            return (true, curHash == snapshotVenueHash);
        }

        /// <summary>将快照中嵌入的会场布局恢复/导入为会场文件。</summary>
        public async Task<string> ImportVenueFromSnapshotAsync(
            string venueLayoutJson, string? newName = null, CancellationToken ct = default)
        {
            var layout = SnapshotLayoutHelper.DeserializeVenueFromEmbeddedJson(venueLayoutJson)
                ?? throw new InvalidOperationException("无法反序列化快照中的会场布局");
            var venueId = Guid.NewGuid().ToString("N")[..8];
            layout.Id = venueId;
            if (newName != null) layout.Name = newName;
            await _venueRepo.SaveAsync(venueId, layout, ct);
            return venueId;
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<SeatingSnapshot>> GetSnapshotsAsync(string venueId, CancellationToken cancellationToken = default)
        {
            // 从存储库中按 venueId 过滤快照
            return await _snapshotRepository.ListByVenueAsync(venueId, cancellationToken);
        }

        /// <inheritdoc />
        public async Task DeleteSnapshotAsync(string snapshotId, CancellationToken cancellationToken = default)
            => await _snapshotRepository.DeleteAsync(snapshotId, cancellationToken);

        /// <inheritdoc />
        public bool HasActiveWorkspace => _currentWorkspace != null;

        /// <inheritdoc />
        public Task<SeatingSnapshot?> CreateSnapshotAsync(string description, CancellationToken cancellationToken = default)
            => SaveSnapshotCoreAsync(description, extraMetadata: null, cancellationToken);

        /// <summary>按当前工作区写快照；<paramref name="extraMetadata"/> 用于记录导入来源等附加信息。</summary>
        private async Task<SeatingSnapshot?> SaveSnapshotCoreAsync(
            string description,
            Dictionary<string, object>? extraMetadata,
            CancellationToken cancellationToken = default)
        {
            logger.LogInformation("开始创建快照：描述={Description}", description);
            if (_currentWorkspace == null) return null;

            var plan = _currentWorkspace.BuildSeatingPlan();
            var studentNames = _currentWorkspace.Students
                .Where(s => plan.Assignments.ContainsValue(s.Id))
                .ToDictionary(s => s.Id, s => s.Name);
            var studentHash = SeatFlow.Infrastructure.Utils.ContentHashHelper.ComputeSha256(
                string.Concat(_currentWorkspace.Students.Where(s => plan.Assignments.ContainsValue(s.Id)).OrderBy(s => s.Id).Select(s => $"{s.Id}|{s.Name}")));
            var snapshotMeta = new Dictionary<string, object> { ["studentNames"] = studentNames, ["studentHash"] = studentHash };
            var venueId = _currentLayout?.Id;
            if (_currentLayout != null)
            {
                // 会场嵌入与哈希一律取自当前内存布局：临时导入态（会场尚未落盘）也能写出自包含快照
                var venueFile = BuildVenueFileFromCurrentLayout(_currentLayout);
                snapshotMeta["venueHash"] = venueFile.ContentHash!;
                snapshotMeta["venueFile"] = System.Text.Json.Nodes.JsonNode.Parse(
                    JsonSerializer.Serialize(venueFile, SeatFlow.Infrastructure.Utils.ContentHashHelper.VenueSerializerOptions))!;
            }

            if (extraMetadata != null)
            {
                foreach (var (key, value) in extraMetadata)
                    snapshotMeta[key] = value;
            }
            var snapshot = new SeatingSnapshot
            {
                Description = description,
                LayoutId = venueId ?? (plan.Assignments.Count > 0 ? "current" : "empty"),
                DatasetId = _currentDatasetId ?? string.Empty,
                SeatAssignments = plan.Assignments,
                Metadata = snapshotMeta
            };
            await _snapshotRepository.SaveAsync(snapshot, cancellationToken);
            if (!string.IsNullOrEmpty(venueId))
                await RotateSnapshotsAsync(venueId, cancellationToken);
            logger.LogInformation("快照已创建：{SnapshotId}，{Count} 条分配", snapshot.Id, snapshot.SeatAssignments.Count);
            return snapshot;
        }

        /// <inheritdoc />
        public async Task RollbackToSnapshotAsync(string snapshotId, CancellationToken cancellationToken = default)
        {
            logger.LogInformation("开始回滚快照：{SnapshotId}", snapshotId);
            var snapshot = await _snapshotRepository.LoadAsync(snapshotId, cancellationToken) ?? throw new InvalidOperationException($"Snapshot {snapshotId} not found");

            // 回滚前自动保存当前状态为备份快照，确保可撤销
            if (_currentWorkspace != null)
            {
                try
                {
                    await SaveSnapshotCoreAsync(
                        $"回滚前的自动备份 - {DateTime.Now:yyyy-MM-dd HH:mm}",
                        new Dictionary<string, object>
                        {
                        [SnapshotLayoutHelper.SnapshotKindMetadataKey] = SnapshotLayoutHelper.RollbackBackupSnapshotKind
                        },
                        cancellationToken);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "回滚前自动备份快照失败，继续回滚");
                }
            }

            // 优先使用快照中嵌入的会场布局（自包含，不依赖外部会场文件）
            ClassroomLayoutDefinition? layout = null;
            layout = SnapshotLayoutHelper.ReadEmbeddedLayout(snapshot).Layout;

            // 无嵌入时回退到加载会场文件
            if (layout == null
                && !string.IsNullOrEmpty(snapshot.LayoutId)
                && snapshot.LayoutId != "unknown"
                && snapshot.LayoutId != "empty"
                && snapshot.LayoutId != "current")
            {
                try { layout = await venueRepo.LoadAsync(snapshot.LayoutId, cancellationToken); } catch { }
            }

            _currentLayout = layout;

            var seats = layout?.Seats ?? new List<Seat>();
            var studentIds = snapshot.SeatAssignments.Values
                .Where(v => !string.IsNullOrEmpty(v))
                .Distinct()
                .ToList();
            var students = await BuildStudentsForSnapshotAsync(studentIds, cancellationToken);

            // 工作区以 IsAvailable 作为“占用槽位”标记（TryAssignSeat/ApplySnapshotAssignments 会置 false/true），
            // 若与 _currentLayout 共享 Seat 实例会污染其“物理可用性”（回滚后画布过滤为空，M4 实机定位）。
            // 因此工作区使用座位克隆，_currentLayout 保持原始可用性语义。
            _currentWorkspace = new SeatingWorkspace(students, CloneSeatsForWorkspace(seats));
            _currentWorkspace.ApplySnapshotAssignments(snapshot.SeatAssignments);
            _currentDatasetId = string.IsNullOrEmpty(snapshot.DatasetId) ? null : snapshot.DatasetId;

            // 把回滚后的可见状态记为最新普通快照，避免下一次整排移动误用回滚前备份。
            try
            {
                await SaveSnapshotCoreAsync(
                    $"回滚后状态 - {DateTime.Now:yyyy-MM-dd HH:mm}",
                    new Dictionary<string, object>
                    {
                        [SnapshotLayoutHelper.SnapshotKindMetadataKey] = SnapshotLayoutHelper.RollbackResultSnapshotKind
                    },
                    cancellationToken);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "回滚后状态快照保存失败");
            }

            logger.LogInformation("快照回滚完成：{SnapshotId}，{StudentCount} 学生，{SeatCount} 座位",
                snapshotId, students.Count, seats.Count);
        }

        /// <summary>座位克隆序列化选项（与快照/会场反序列化保持一致：camelCase + Seat 多态转换器）。</summary>
        private static readonly JsonSerializerOptions SeatCloneOptions = CreateSeatCloneOptions();

        private static JsonSerializerOptions CreateSeatCloneOptions()
        {
            var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
            options.Converters.Add(new SeatFlow.Infrastructure.Serialization.SeatJsonConverter());
            return options;
        }

        /// <summary>深拷贝座位集合（供工作区独占修改 IsAvailable，不污染布局对象）。</summary>
        private static List<Seat> CloneSeatsForWorkspace(List<Seat> seats)
        {
            var result = new List<Seat>(seats.Count);
            foreach (var seat in seats)
            {
                var json = JsonSerializer.Serialize(seat, typeof(Seat), SeatCloneOptions);
                var clone = JsonSerializer.Deserialize<Seat>(json, SeatCloneOptions)
                    ?? throw new InvalidOperationException($"座位克隆失败：{seat.Id}");
                result.Add(clone);
            }
            return result;
        }

        /// <summary>
        /// 从已保存的学生数据集中尽可能匹配真实学生信息，无法匹配的用 ID 作为名称的存根学生。
        /// </summary>
        private async Task<List<Student>> BuildStudentsForSnapshotAsync(List<string> studentIds, CancellationToken ct)
        {
            if (studentIds.Count == 0)
                return [];

            var idSet = new HashSet<string>(studentIds);
            var studentMap = new Dictionary<string, Student>();

            // 尝试从所有已保存的学生数据集加载真实数据
            try
            {
                var datasets = await _datasetRepo.ListAsync(ct);
                foreach (var ds in datasets)
                {
                    var loaded = await _datasetRepo.LoadAsync(ds.Id, ct);
                    if (loaded != null)
                    {
                        foreach (var s in loaded)
                        {
                            if (idSet.Contains(s.Id) && !studentMap.ContainsKey(s.Id))
                                studentMap[s.Id] = s;
                        }
                    }
                }
            }
            catch { /* 数据集读取失败不影响回滚 */ }

            return [.. studentIds.Select(id =>
                studentMap.TryGetValue(id , out var real) ? real : new Student { Id = id , Name = id } )];
        }

        public async Task<string> SaveStudentDatasetAsync(string name, List<Student> students, string? originalFileName = null, CancellationToken ct = default)
        {
            var id = Guid.NewGuid().ToString("N");
            await _datasetRepo.SaveAsync(id, name, students, originalFileName, ct);
            return id;
        }

        public Task UpdateStudentDatasetAsync(string id, string name, List<Student> students, string? originalFileName = null, CancellationToken ct = default)
        {
            // 与 SaveStudentDatasetAsync 的关键区别：不生成新 GUID，直接使用传入的 id 覆写已有文件
            return _datasetRepo.SaveAsync(id, name, students, originalFileName, ct);
        }

        public Task<List<Student>?> LoadStudentDatasetAsync(string id, CancellationToken ct = default)
            => _datasetRepo.LoadAsync(id, ct);

        public Task<IReadOnlyList<StudentDatasetInfo>> ListStudentDatasetsAsync(CancellationToken ct = default)
            => _datasetRepo.ListAsync(ct);

        public Task DeleteStudentDatasetAsync(string id, CancellationToken ct = default)
            => _datasetRepo.DeleteAsync(id, ct);

        /// <inheritdoc />
        public Task RenameStudentDatasetAsync(string id, string newName, CancellationToken ct = default)
            => _datasetRepo.RenameAsync(id, newName, ct);

        /// <inheritdoc />
        public async Task<List<StrategyDisplayInfo>> GetStrategiesAsync(CancellationToken ct = default)
        {
            // 短期缓存：侧栏频繁切换时避免重复 I/O 和 DI 解析
            if (_cachedStrategyDisplayInfos is not null
                && DateTime.Now - _cachedStrategyDisplayInfosAt < StrategyDisplayCacheDuration)
            {
                logger.LogDebug("GetStrategiesAsync：返回缓存结果（{Age:F0}s 前）",
                    (DateTime.Now - _cachedStrategyDisplayInfosAt).TotalSeconds);
                return _cachedStrategyDisplayInfos;
            }

            var persisted = await _strategyConfigRepo.LoadAllAsync(ct);
            var result = new List<StrategyDisplayInfo>();

            // 收集内置策略（Manifest + 运行时实例配置）
            var builtInManifests = _manifestProvider.GetBuiltInManifests();
            var builtInInstances = _cachedStrategies ??= [.. _serviceProvider.GetServices<ISeatingStrategy>()];
            var builtInDependents = _serviceProvider.GetServices<IDependentSeatingStrategy>().ToList();

            foreach (var manifest in builtInManifests)
            {
                // 优先从独立策略查找，其次从依赖策略查找
                var runtimeStrategy = builtInInstances.FirstOrDefault(s => s.Id == manifest.Id);
                var depStrategy = builtInDependents.FirstOrDefault(d => d.Id == manifest.Id);

                var info = BuildDisplayInfo(manifest, "builtin", persisted, runtimeStrategy, depStrategy);
                result.Add(info);
            }

            // 独立策略和依赖策略按各自的 Priority 分组排序，不交叉比较
            var independents = result.Where(d => d.IsIndependent).OrderByDescending(d => d.Priority).ToList();
            var dependents = result.Where(d => !d.IsIndependent).OrderByDescending(d => d.Priority).ToList();
            var indCount = independents.Count;
            var depCount = dependents.Count;
            // 独立策略在前（外部管道），依赖策略在后（将被 ViewModel 嵌套到宿主下）
            independents.AddRange(dependents);
            logger.LogInformation("加载策略列表：内置 {BuiltIn} 个，独立 {Ind} 个，依赖 {Dep} 个",
                builtInManifests.Count, indCount, depCount);
            _cachedStrategyDisplayInfos = independents;
            _cachedStrategyDisplayInfosAt = DateTime.Now;
            return independents;
        }

        /// <inheritdoc />
        public async Task<StrategyConflictRules.StrategyExecutionResolution> GetEffectiveStrategySelectionAsync(
            CancellationToken ct = default)
        {
            var infos = await GetStrategiesAsync(ct);
            var entries = StrategyConflictRules.CreateActivationEntries(infos);
            return StrategyConflictRules.Resolve(entries);
        }

        /// <inheritdoc />
        public async Task SaveStrategyConfigAsync(string strategyId, StrategyConfig config, CancellationToken ct = default)
        {
            _cachedStrategyDisplayInfos = null; // 使 GetStrategiesAsync 缓存失效
            // 如果 Parameters 为 null（仅保存优先级/开关），保留已有参数
            if (config.Parameters == null)
            {
                var existing = await _strategyConfigRepo.LoadAsync(strategyId, ct);
                config.Parameters = existing?.Parameters ?? [];
            }

            logger.LogInformation("保存策略配置：{Id}，优先级 {Priority}，启用 {Enabled}",
                strategyId, config.Priority, config.IsEnabled);

            // 配置路由：内置策略 → StrategyConfigFileRepository
            await _strategyConfigRepo.SaveAsync(strategyId, config, ct);

            var builtInInstances = _cachedStrategies ??= [.. _serviceProvider.GetServices<ISeatingStrategy>()];
            var strategy = builtInInstances.FirstOrDefault(s => s.Id == strategyId);
            if (strategy is not null)
            {
                ApplyPersistedConfigToInstance(config, strategy, null);
                return;
            }

            // 尝试从依赖策略查找（缓存，与独立策略对称）
            var cachedDeps = _cachedDependentStrategies ??= [.. _serviceProvider.GetServices<IDependentSeatingStrategy>()];
            var depStrategy = cachedDeps.FirstOrDefault(d => d.Id == strategyId);
            if (depStrategy is not null)
            {
                ApplyPersistedConfigToInstance(config, null, depStrategy);
            }
        }

        /// <inheritdoc />
        public async Task<List<StrategyDatasetConfig>> LoadStrategyDatasetConfigsAsync(string strategyId, CancellationToken ct = default)
        {
            return await _datasetConfigRepo.LoadAllAsync(strategyId, ct);
        }

        private static readonly JsonSerializerOptions StudentHashOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true
        };

        /// <inheritdoc />
        public async Task SaveStrategyDatasetConfigAsync(StrategyDatasetConfig config, CancellationToken ct = default)
        {
            string? studentHash = null;

            if (!string.IsNullOrEmpty(config.DatasetId))
            {
                var students = await _datasetRepo.LoadAsync(config.DatasetId, ct);
                if (students is { Count: > 0 })
                {
                    var sorted = students.OrderBy(s => s.Id).ToList();
                    var json = JsonSerializer.Serialize(sorted, StudentHashOptions);
                    studentHash = Infrastructure.Utils.ContentHashHelper.ComputeSha256(json);
                }
            }

            string? venueHash = null;
            if (!string.IsNullOrEmpty(config.VenueId))
                venueHash = await _venueRepo.GetContentHashAsync(config.VenueId, ct);

            // 配置路由
            await _datasetConfigRepo.SaveAsync(config, studentHash, venueHash, ct);
        }

        /// <inheritdoc />
        public async Task DeleteStrategyDatasetConfigAsync(string strategyId, string datasetId, string? venueId, CancellationToken ct = default)
        {
            await _datasetConfigRepo.DeleteAsync(strategyId, datasetId, venueId, ct);
        }

        /// <inheritdoc />
        public async Task<(bool studentOk, bool venueOk)> CheckDatasetIntegrityAsync(StrategyDatasetConfig config, CancellationToken ct = default)
        {
            bool studentOk = true;
            bool venueOk = true;

            if (!string.IsNullOrEmpty(config.DatasetId) && !string.IsNullOrEmpty(config.StudentsHash))
            {
                var students = await _datasetRepo.LoadAsync(config.DatasetId, ct);
                string? currentHash = null;
                if (students is { Count: > 0 })
                {
                    var sorted = students.OrderBy(s => s.Id).ToList();
                    var json = JsonSerializer.Serialize(sorted, StudentHashOptions);
                    currentHash = Infrastructure.Utils.ContentHashHelper.ComputeSha256(json);
                }
                studentOk = currentHash == config.StudentsHash;
            }

            if (!string.IsNullOrEmpty(config.VenueId) && !string.IsNullOrEmpty(config.ContentHash))
            {
                var currentHash = await _venueRepo.GetContentHashAsync(config.VenueId, ct);
                venueOk = currentHash == config.ContentHash;
            }

            return (studentOk, venueOk);
        }

        #region Strategy Helpers

        /// <summary>
        /// 加载代码块配置（FixedSeat/DeskMate 等）并应用到策略实例。
        /// </summary>
        private async Task ApplyCodeBlockConfigsAsync(
            List<ISeatingStrategy> strategies,
            SeatingRequest request,
            ClassroomLayoutDefinition? venueLayout,
            CancellationToken ct)
        {
            string? datasetId = request.DatasetId;
            string? venueId = request.LayoutId;
            if (string.IsNullOrEmpty(datasetId) && string.IsNullOrEmpty(venueId)) return;

            var validStudents = _currentWorkspace?.Students
                .Select(s => s.Id).ToHashSet() ?? [];

            // 处理独立策略的代码块配置（FixedSeat）
            foreach (var strategy in strategies)
            {
                var config = await _datasetConfigRepo.LoadAsync(strategy.Id, datasetId ?? string.Empty, venueId, ct);
                if (config?.Rows is not { Count: > 0 }) continue;

                switch (strategy)
                {
                    case FixedSeatStrategy fs:
                        bool fsCleaned = CleanInvalidSeatRows(config, venueLayout);
                        fsCleaned |= CleanFixedSeatDeletedStudents(config, validStudents);
                        if (fsCleaned)
                            await SaveDatasetConfigAsync(config, ct);
                        ApplyFixedSeatConfig(fs, config, venueLayout);
                        break;
                }
            }

            // 处理依赖策略的代码块配置（DeskMate）
            var dependentStrategies = _serviceProvider.GetServices<IDependentSeatingStrategy>().ToList();
            foreach (var dep in dependentStrategies)
            {
                var config = await _datasetConfigRepo.LoadAsync(dep.Id, datasetId ?? string.Empty, venueId, ct);
                if (config?.Rows is not { Count: > 0 }) continue;

                if (dep is DeskMateStrategy ds)
                {
                    if (CleanDeskMateDeletedStudents(config, validStudents))
                        await _datasetConfigRepo.SaveAsync(config, config.StudentsHash, config.ContentHash, ct);
                    ApplyDeskMateConfig(ds, config);
                }
                else if (dep is GenderRestrictedSeatStrategy grs)
                {
                    if (CleanInvalidSeatRows(config, venueLayout))
                        await _datasetConfigRepo.SaveAsync(config, config.StudentsHash, config.ContentHash, ct);
                    ApplyGenderRestrictionConfig(grs, config, venueLayout);
                }
                else if (dep is NoDeskMateStrategy ndm)
                {
                    if (CleanNoDeskMateDeletedStudents(config, validStudents))
                        await _datasetConfigRepo.SaveAsync(config, config.StudentsHash, config.ContentHash, ct);
                    ApplyNoDeskMateConfig(ndm, config);
                }
            }
        }

        /// <summary>
        /// 将 StrategyDatasetConfig 的 Rows 转换为 FixedSeatConfiguration.FixedAssignments。
        /// ConfigRow 中的 SeatRow/SeatColumn/SeatRing/SeatAngle/SeatX/SeatY → 查找实际座位 ID。
        /// </summary>
        private static void ApplyFixedSeatConfig(
            FixedSeatStrategy strategy,
            StrategyDatasetConfig config,
            ClassroomLayoutDefinition? venueLayout)
        {
            var assignments = new Dictionary<string, string>();
            foreach (var row in config.Rows)
            {
                if (string.IsNullOrEmpty(row.StudentId)) continue;
                var seat = FindSeatByPosition(venueLayout, row);
                if (seat is not null)
                    assignments[seat.Id] = row.StudentId;
            }
            if (assignments.Count > 0)
                strategy.Config.FixedAssignments = assignments;
        }

        /// <summary>
        /// 将 StrategyDatasetConfig 的 Rows 转换为 DeskMateConfiguration.Groups。
        /// 每行一个 DeskMateGroup，StudentId + Values["student1"/"student2"/...] → 组内学生 ID 列表。
        /// </summary>
        private static void ApplyDeskMateConfig(DeskMateStrategy strategy, StrategyDatasetConfig config)
        {
            strategy.Config.Groups.Clear();
            foreach (var row in config.Rows)
            {
                var group = new DeskMateGroup();
                if (!string.IsNullOrEmpty(row.StudentId))
                    group.StudentIds.Add(row.StudentId);
                // 额外的同桌学生
                for (int i = 1; i <= 10; i++)
                {
                    var key = $"student{i}";
                    if (row.Values?.TryGetValue(key, out var sid) == true && sid?.ToString() is string s && !string.IsNullOrEmpty(s))
                        group.StudentIds.Add(s);
                }
                if (group.StudentIds.Count >= 2)
                    strategy.Config.Groups.Add(group);
            }
        }

        /// <summary>
        /// 将 StrategyDatasetConfig 的 Rows 转换为 GenderRestrictedSeatConfiguration.SeatGenderRestrictions。
        /// 每行通过座位位置查找实际 Seat.Id，Gender 字段值映射为 Gender 枚举，构建限制字典。
        /// </summary>
        private static void ApplyGenderRestrictionConfig(
            GenderRestrictedSeatStrategy strategy,
            StrategyDatasetConfig config,
            ClassroomLayoutDefinition? venueLayout)
        {
            var restrictions = new Dictionary<string, Gender>();
            foreach (var row in config.Rows)
            {
                var seat = FindSeatByPosition(venueLayout, row);
                if (seat is null) continue;

                if (row.Values?.TryGetValue("Gender", out var genderObj) != true || genderObj is null)
                    continue;

                var genderStr = genderObj.ToString();
                Gender? parsed = null;
                if (string.Equals(genderStr, "Male", StringComparison.OrdinalIgnoreCase))
                    parsed = Gender.Male;
                else if (string.Equals(genderStr, "Female", StringComparison.OrdinalIgnoreCase))
                    parsed = Gender.Female;

                if (parsed is null) continue;
                restrictions[seat.Id] = parsed.Value;
            }

            strategy.SetRestrictions(restrictions);
        }

        /// <summary>
        /// 将 StrategyDatasetConfig 的 Rows 转换为 NoDeskMateConfiguration.Groups。
        /// 每行一个搭配组：成员列表读取自 Values["members"]，组内去重，少于 2 人丢弃。
        /// </summary>
        private static void ApplyNoDeskMateConfig(NoDeskMateStrategy strategy, StrategyDatasetConfig config)
        {
            var groups = new List<List<string>>();
            foreach (var row in config.Rows)
            {
                if (row.Values?.TryGetValue("members", out var membersValue) != true)
                    continue;
                var members = Core.Utilities.StrategyConfigValueHelper.ParseStudentIds(membersValue);
                if (members.Count >= 2)
                    groups.Add(members);
            }
            strategy.SetGroups(groups);
        }

        /// <summary>
        /// 根据 ConfigRow 中的座位位置信息在会场布局中查找对应的 Seat 对象。
        /// </summary>
        private static Seat? FindSeatByPosition(ClassroomLayoutDefinition? layout, StrategyConfigRow row)
        {
            if (layout is null) return null;

            if (layout.LayoutType == LayoutType.Grid)
            {
                if (row.SeatRow.HasValue && row.SeatColumn.HasValue)
                    return layout.Seats.OfType<GridSeat>()
                        .FirstOrDefault(s => s.Row == row.SeatRow.Value && s.Column == row.SeatColumn.Value);
            }
            else if (layout.LayoutType == LayoutType.Polar)
            {
                if (row.SeatRing.HasValue && row.SeatAngle.HasValue)
                    return layout.Seats.OfType<PolarSeat>()
                        .FirstOrDefault(s => s.Ring == row.SeatRing.Value
                            && Math.Abs(s.AngleDegrees - row.SeatAngle.Value) < 0.01);
            }
            else if (layout.LayoutType == LayoutType.Freeform)
            {
                if (row.SeatX.HasValue && row.SeatY.HasValue)
                    return layout.Seats.OfType<FreeformSeat>()
                        .FirstOrDefault(s => Math.Abs(s.X - row.SeatX.Value) < 0.01
                            && Math.Abs(s.Y - row.SeatY.Value) < 0.01);
            }

            return null;
        }

        /// <summary>
        /// 移除配置行中座位位置在当前会场布局中不存在的行（会场缩小导致旧位置越界）。
        /// </summary>
        /// <returns>是否有行被移除。</returns>
        internal static bool CleanInvalidSeatRows(
            StrategyDatasetConfig config,
            ClassroomLayoutDefinition? venueLayout)
        {
            if (config.Rows.Count == 0)
                return false;

            if (venueLayout == null)
            {
                // 会场已删除 → 所有依赖座位位置的行均失效
                int removed = config.Rows.RemoveAll(r =>
                    r.SeatRow.HasValue || r.SeatColumn.HasValue
                    || r.SeatRing.HasValue || r.SeatAngle.HasValue
                    || r.SeatX.HasValue || r.SeatY.HasValue);
                return removed > 0;
            }

            var validRows = config.Rows
                .Where(row => FindSeatByPosition(venueLayout, row) != null)
                .ToList();

            if (validRows.Count == config.Rows.Count)
                return false;

            config.Rows = validRows;
            return true;
        }

        /// <summary>
        /// 移除 FixedSeat 配置中引用已删除学生的行。
        /// </summary>
        /// <returns>是否有行被移除。</returns>
        internal static bool CleanFixedSeatDeletedStudents(
            StrategyDatasetConfig config,
            HashSet<string> validStudentIds)
        {
            if (config.Rows.Count == 0)
                return false;

            int before = config.Rows.Count;
            if (validStudentIds.Count == 0)
                config.Rows.RemoveAll(r => !string.IsNullOrEmpty(r.StudentId));
            else
                config.Rows.RemoveAll(r =>
                    !string.IsNullOrEmpty(r.StudentId) && !validStudentIds.Contains(r.StudentId));
            return config.Rows.Count < before;
        }

        /// <summary>
        /// 清理 DeskMate 配置中引用已删除学生的行。
        /// 过滤掉不在 <paramref name="validStudentIds"/> 中的学生，
        /// 剩余小于 2 人则删除整行，否则重建该行仅保留有效学生。
        /// </summary>
        /// <returns>是否有行被移除或修改。</returns>
        internal static bool CleanDeskMateDeletedStudents(
            StrategyDatasetConfig config,
            HashSet<string> validStudentIds)
        {
            if (config.Rows.Count == 0)
                return false;

            int before = config.Rows.Count;
            bool anyModified = false;
            var cleanedRows = new List<StrategyConfigRow>();
            foreach (var row in config.Rows)
            {
                // 收集本行中所有存在于当前工作区的学生 ID
                var validIds = new List<string>();

                if (!string.IsNullOrEmpty(row.StudentId)
                    && validStudentIds.Contains(row.StudentId))
                    validIds.Add(row.StudentId);

                // 计算原始学生总数（StudentId + 所有 studentN 值）
                int originalStudentCount = string.IsNullOrEmpty(row.StudentId) ? 0 : 1;
                for (int i = 1; i <= 10; i++)
                {
                    var key = $"student{i}";
                    if (row.Values?.TryGetValue(key, out var sid) == true
                        && sid?.ToString() is string s
                        && !string.IsNullOrEmpty(s))
                    {
                        originalStudentCount++;
                        if (validStudentIds.Contains(s))
                            validIds.Add(s);
                    }
                }

                // 同桌组至少需要 2 人
                if (validIds.Count < 2)
                    continue;

                // 有效学生数减少 → 内容已修改
                if (validIds.Count != originalStudentCount)
                    anyModified = true;

                // 重建行，仅保留有效学生（重新编号 student1/student2/...）
                var newRow = new StrategyConfigRow
                {
                    Index = row.Index,
                    StudentId = validIds[0],
                    SeatRow = row.SeatRow,
                    SeatColumn = row.SeatColumn,
                    SeatRing = row.SeatRing,
                    SeatAngle = row.SeatAngle,
                    SeatX = row.SeatX,
                    SeatY = row.SeatY,
                    Values = new Dictionary<string, object?>()
                };
                for (int i = 1; i < validIds.Count; i++)
                    newRow.Values[$"student{i}"] = validIds[i];

                cleanedRows.Add(newRow);
            }

            if (cleanedRows.Count == before && !anyModified)
                return false;

            config.Rows = cleanedRows;
            return true;
        }

        /// <summary>
        /// 清理 NoDeskMate 配置中引用已删除学生的行。
        /// 过滤掉不在 <paramref name="validStudentIds"/> 中的成员，
        /// 剩余小于 2 人则删除整行，否则回写仅保留有效成员（组内自动去重）。
        /// </summary>
        /// <returns>是否有行被移除或修改。</returns>
        internal static bool CleanNoDeskMateDeletedStudents(
            StrategyDatasetConfig config,
            HashSet<string> validStudentIds)
        {
            if (config.Rows.Count == 0)
                return false;

            bool anyModified = false;
            var cleanedRows = new List<StrategyConfigRow>();
            foreach (var row in config.Rows)
            {
                if (row.Values?.TryGetValue("members", out var membersValue) != true)
                {
                    anyModified = true;
                    continue;
                }

                var members = Core.Utilities.StrategyConfigValueHelper.ParseStudentIds(membersValue);
                var validIds = members.Where(validStudentIds.Contains).ToList();
                if (validIds.Count < 2)
                {
                    anyModified = true;
                    continue;
                }

                if (validIds.Count != members.Count)
                {
                    anyModified = true;
                    row.Values["members"] = validIds;
                }
                cleanedRows.Add(row);
            }

            if (!anyModified && cleanedRows.Count == config.Rows.Count)
                return false;

            config.Rows = cleanedRows;
            return true;
        }

        /// <summary>
        /// 保存清理后的数据集配置。保留现有的哈希值（数据本身未变，只是移除了失效行）。
        /// </summary>
        private async Task SaveDatasetConfigAsync(
            StrategyDatasetConfig config,
            CancellationToken ct)
        {
            await _datasetConfigRepo.SaveAsync(
                config, config.StudentsHash, config.ContentHash, ct);
        }

        private static StrategyDisplayInfo BuildDisplayInfo(
            StrategyManifest manifest,
            string source,
            Dictionary<string, StrategyConfig> persisted,
            ISeatingStrategy? runtimeStrategy,
            IDependentSeatingStrategy? depStrategy = null)
        {
            var info = new StrategyDisplayInfo
            {
                Id = manifest.Id,
                DisplayName = manifest.DisplayName,
                Description = manifest.Description,
                Author = manifest.Author,
                Category = manifest.Category,
                Source = source,
                DefaultPriority = manifest.DefaultPriority,
                DefaultEnabled = manifest.DefaultEnabled,
                Priority = manifest.DefaultPriority,
                IsEnabled = manifest.DefaultEnabled,
                ParameterDefinitions = manifest.Parameters,
                CodeBlocks = manifest.CodeBlocks,
                Messages = manifest.Messages,
                Visible = manifest.Visible,
                IsIndependent = manifest.IsIndependent,
                ExclusiveWith = manifest.ExclusiveWith ?? []
            };

            // 用持久化的配置覆盖默认值
            if (persisted.TryGetValue(manifest.Id, out var savedConfig))
            {
                info.Priority = savedConfig.Priority;
                info.IsEnabled = savedConfig.IsEnabled;
                info.Parameters = savedConfig.Parameters;
            }
            // 否则从运行时策略实例读取当前参数
            else if (runtimeStrategy is not null)
            {
                info.Parameters = ExtractParameters(runtimeStrategy);
            }
            else if (depStrategy is not null)
            {
                info.Parameters = ExtractDependentParameters(depStrategy);
            }

            return info;
        }

        private static Dictionary<string, object?> ExtractParameters(ISeatingStrategy strategy)
        {
            return strategy switch
            {
                FrontRowRotationStrategy fr => new Dictionary<string, object?>
                {
                    ["HistoryWeight"] = fr.Config.HistoryWeight,
                    ["NeedsFrontRowBonus"] = fr.Config.NeedsFrontRowBonus,
                    ["FrontRowCount"] = fr.Config.FrontRowCount,
                    ["HistoryWindowSize"] = fr.Config.HistoryWindowSize
                },
                HeightPriorityStrategy hp => new Dictionary<string, object?>
                {
                    ["FrontRowCount"] = hp.Config.FrontRowCount
                },
                SnakeOrderStrategy so => new Dictionary<string, object?>
                {
                    ["SortBy"] = so.Config.SortBy.ToString(),
                    ["SortDescending"] = so.Config.SortDescending,
                    ["Serpentine"] = so.Config.Serpentine,
                    ["Direction"] = so.Config.StartDirection.ToString()
                },
                RowShiftStrategy rs => new Dictionary<string, object?>
                {
                    ["Direction"] = rs.Config.Direction.ToString(),
                    ["RowCount"] = rs.Config.RowCount,
                    ["DiagonalColumnCount"] = rs.Config.DiagonalColumnCount
                },
                DefragStrategy => [],
                _ => []
            };
        }

        private static Dictionary<string, object?> ExtractDependentParameters(IDependentSeatingStrategy strategy)
        {
            return strategy switch
            {
                NoRepeatDeskMateStrategy nd => new Dictionary<string, object?>
                {
                    ["HistoryWindowSize"] = nd.Config.HistoryWindowSize
                },
                GenderDeskMateStrategy gd => new Dictionary<string, object?>
                {
                    ["PreferMixed"] = gd.Config.PreferMixed
                },
                NoDeskMateStrategy => [],
                GenderRestrictedSeatStrategy => [],
                _ => []
            };
        }

        private static void ApplyConfiguration(ISeatingStrategy strategy, Dictionary<string, object?> parameters)
        {
            if (parameters.Count == 0) return;

            switch (strategy)
            {
                case FrontRowRotationStrategy fr:
                    fr.Config.HistoryWeight = GetParamInt(parameters, "HistoryWeight");
                    fr.Config.NeedsFrontRowBonus = GetParamInt(parameters, "NeedsFrontRowBonus");
                    fr.Config.FrontRowCount = GetParamInt(parameters, "FrontRowCount");
                    if (parameters.ContainsKey("HistoryWindowSize"))
                        fr.Config.HistoryWindowSize = Math.Clamp(
                            GetParamInt(parameters, "HistoryWindowSize"), 1, 30);
                    break;
                case HeightPriorityStrategy hp:
                    hp.Config.FrontRowCount = Math.Max(1, GetParamInt(parameters, "FrontRowCount"));
                    break;
                case SnakeOrderStrategy so:
                    if (parameters.ContainsKey("SortBy"))
                        so.Config.SortBy = ParseEnum(GetParamString(parameters, "SortBy"), SnakeSortBy.Input);
                    if (parameters.ContainsKey("SortDescending"))
                        so.Config.SortDescending = GetParamBool(parameters, "SortDescending");
                    if (parameters.ContainsKey("Serpentine"))
                        so.Config.Serpentine = GetParamBool(parameters, "Serpentine");
                    if (parameters.ContainsKey("Direction"))
                        so.Config.StartDirection = ParseEnum(GetParamString(parameters, "Direction"), SnakeDirection.Forward);
                    break;
                case RowShiftStrategy rs:
                    if (parameters.ContainsKey("Direction"))
                        rs.Config.Direction = ParseEnum(GetParamString(parameters, "Direction"), RowShiftDirection.Forward);
                    if (parameters.ContainsKey("RowCount"))
                        rs.Config.RowCount = Math.Max(1, GetParamInt(parameters, "RowCount"));
                    if (parameters.ContainsKey("DiagonalColumnCount"))
                        rs.Config.DiagonalColumnCount = Math.Max(1, GetParamInt(parameters, "DiagonalColumnCount"));
                    break;
                case DefragStrategy:
                    break; // 零参数策略
            }
        }

        private static void ApplyDependentConfiguration(IDependentSeatingStrategy strategy, Dictionary<string, object?> parameters)
        {
            if (parameters.Count == 0) return;

            switch (strategy)
            {
                case NoRepeatDeskMateStrategy nd:
                    nd.Config.HistoryWindowSize = GetParamInt(parameters, "HistoryWindowSize");
                    break;
                case GenderDeskMateStrategy gd:
                    if (parameters.ContainsKey("PreferMixed"))
                        gd.Config.PreferMixed = GetParamBool(parameters, "PreferMixed");
                    break;
                case NoDeskMateStrategy:
                    // 无策略级参数（搭配组来自配置块）
                    break;
                case GenderRestrictedSeatStrategy:
                    // 无策略级参数
                    break;
            }
        }

        private static int GetParamInt(Dictionary<string, object?> p, string key)
        {
            if (!p.TryGetValue(key, out var v) || v is null) return 0;
            if (v is int i) return i;
            // 参数编辑器把 NumberInput 存成 double；保存后立即应用配置时也要能读回正确值。
            if (v is double d) return (int)Math.Round(d);
            if (v is float f) return (int)Math.Round(f);
            if (v is decimal m) return (int)Math.Round(m);
            if (v is JsonElement je && je.ValueKind == JsonValueKind.Number)
                return je.TryGetInt32(out var jsonInt) ? jsonInt : (int)Math.Round(je.GetDouble());
            return 0;
        }

        private static bool GetParamBool(Dictionary<string, object?> p, string key)
        {
            if (!p.TryGetValue(key, out var v) || v is null) return false;
            if (v is bool b) return b;
            if (v is JsonElement je)
                return je.ValueKind == JsonValueKind.True;
            return false;
        }

        private static string? GetParamString(Dictionary<string, object?> p, string key)
        {
            if (!p.TryGetValue(key, out var v) || v is null) return null;
            if (v is string s) return s;
            if (v is JsonElement je && je.ValueKind == JsonValueKind.String) return je.GetString();
            return v.ToString();
        }

        private static T ParseEnum<T>(string? value, T fallback) where T : struct, Enum
            => Enum.TryParse<T>(value, ignoreCase: true, out var parsed) ? parsed : fallback;

        /// <summary>
        /// 将持久化的 StrategyConfig（Priority、IsEnabled、Parameters）应用到策略实例。
        /// 供 <see cref="SaveStrategyConfigAsync"/> 和 <see cref="RestorePersistedStrategyConfigsAsync"/> 共用。
        /// </summary>
        private static void ApplyPersistedConfigToInstance(
            StrategyConfig config,
            ISeatingStrategy? strategy,
            IDependentSeatingStrategy? depStrategy)
        {
            if (strategy is not null)
            {
                strategy.Priority = config.Priority;
                strategy.IsEnabled = config.IsEnabled;
                ApplyConfiguration(strategy, config.Parameters);
            }
            else if (depStrategy is not null)
            {
                depStrategy.Priority = config.Priority;
                depStrategy.IsEnabled = config.IsEnabled;
                ApplyDependentConfiguration(depStrategy, config.Parameters);
            }
        }

        /// <summary>
        /// 从持久化存储恢复策略配置（Priority、IsEnabled、Parameters），
        /// 覆盖 DI 单例的默认值。解决重启后策略参数丢失问题。
        /// </summary>
        private async Task RestorePersistedStrategyConfigsAsync(
            List<ISeatingStrategy> strategies,
            List<IDependentSeatingStrategy> dependentStrategies,
            CancellationToken ct)
        {
            var persisted = await _strategyConfigRepo.LoadAllAsync(ct);
            if (persisted.Count == 0)
                return;

            foreach (var strategy in strategies)
            {
                if (persisted.TryGetValue(strategy.Id, out var config))
                    ApplyPersistedConfigToInstance(config, strategy, null);
            }

            foreach (var dep in dependentStrategies)
            {
                if (persisted.TryGetValue(dep.Id, out var config))
                    ApplyPersistedConfigToInstance(config, null, dep);
            }

            logger.LogDebug("已从持久化恢复 {Count} 个策略配置", persisted.Count);
        }

        /// <summary>
        /// 遍历所有策略的数据集配置，删除引用了已删除数据集或会场的孤立配置文件。
        /// 在每次 GenerateSeatingAsync 时执行，防止磁盘残留无效配置。
        /// </summary>
        private async Task CleanupOrphanedDatasetConfigsAsync(CancellationToken ct)
        {
            // 1. 收集有效数据集 ID 和会场 ID
            var validDatasetIds = (await _datasetRepo.ListAsync(ct))
                .Select(d => d.Id).ToHashSet();
            var validVenueIds = (await _venueRepo.ListVenueIdsAsync(ct))
                .ToHashSet();

            // 2. 收集所有策略 ID（内置）
            var strategyIds = new HashSet<string>();
            foreach (var s in _serviceProvider.GetServices<ISeatingStrategy>())
                strategyIds.Add(s.Id);
            foreach (var d in _serviceProvider.GetServices<IDependentSeatingStrategy>())
                strategyIds.Add(d.Id);

            // 3. 检查每个策略的所有数据集配置
            foreach (var sid in strategyIds)
            {
                var configs = await _datasetConfigRepo.LoadAllAsync(sid, ct);

                foreach (var config in configs)
                {
                    bool datasetGone = !string.IsNullOrEmpty(config.DatasetId)
                        && !validDatasetIds.Contains(config.DatasetId);
                    bool venueGone = !string.IsNullOrEmpty(config.VenueId)
                        && !validVenueIds.Contains(config.VenueId);

                    if (!datasetGone && !venueGone)
                        continue;

                    logger.LogWarning(
                        "清理孤立策略配置：{StrategyId} / Dataset={DatasetId} / Venue={VenueId}（数据集存在={DsOk}，会场存在={VOk}）",
                        sid, config.DatasetId, config.VenueId, !datasetGone, !venueGone);

                    await _datasetConfigRepo.DeleteAsync(
                        sid, config.DatasetId ?? string.Empty, config.VenueId, ct);
                }
            }
        }

        #endregion

        #region Private Helpers

        /// <summary>
        /// 根据 <see cref="SeatingRequest"/> 中的布局类型和参数构建座位列表。
        /// </summary>
        /// <param name="request">座位生成请求。</param>
        /// <returns>生成的座位列表。</returns>
        private static List<Seat> BuildSeatsFromRequest(SeatingRequest request)
        {
            ClassroomLayoutDefinition layout = request.LayoutType switch
            {
                LayoutType.Grid => BuildGridLayout(request.LayoutParameters),
                LayoutType.Polar => BuildPolarLayout(request.LayoutParameters),
                LayoutType.Freeform => BuildFreeformLayout(request.LayoutParameters),
                _ => BuildGridLayout(new Dictionary<string, object> { ["Rows"] = 3, ["Columns"] = 3 })
            };

            ObstacleProcessor.ApplyObstacles(layout);
            return layout.Seats;
        }

        /// <summary>
        /// 从参数字典构建网格布局。
        /// </summary>
        /// <param name="parameters">布局参数字典，支持 "Rows" 和 "Columns" 键。</param>
        /// <returns>网格布局定义。</returns>
        private static ClassroomLayoutDefinition BuildGridLayout(Dictionary<string, object> parameters)
        {
            int rows = GetParameter(parameters, "Rows", 3);
            int columns = GetParameter(parameters, "Columns", 3);
            var meta = new GridLayoutMetadata
            {
                Rows = rows,
                Columns = columns,
                SeatsPerDesk = GetParameter(parameters, "SeatsPerDesk", 1),
                HorizontalSpacing = GetParameter(parameters, "HorizontalSpacing", 1.0),
                VerticalSpacing = GetParameter(parameters, "VerticalSpacing", 1.0),
                IntraDeskSpacing = GetParameter(parameters, "IntraDeskSpacing", 0.0),
                InterDeskSpacing = GetParameter(parameters, "InterDeskSpacing", 10.0),
                OriginX = GetParameter(parameters, "OriginX", 0.0),
                OriginY = GetParameter(parameters, "OriginY", 0.0),
                ColumnRowCounts = GetParameter<List<int>>(parameters, "ColumnRowCounts", []),
                AisleAfterColumns = GetParameter<List<int>>(parameters, "AisleAfterColumns", []),
                AisleAfterRows = GetParameter<List<int>>(parameters, "AisleAfterRows", []),
                AisleWidth = GetParameter(parameters, "AisleWidth", 0.0),
                FrontRowCount = GetParameter(parameters, "FrontRowCount", 1),
                HasPodium = GetParameter(parameters, "HasPodium", false),
                PodiumWidth = GetParameter(parameters, "PodiumWidth", 0.0),
                PodiumHeight = GetParameter(parameters, "PodiumHeight", 0.0),
                EmptyPositions = GetParameter<List<GridPosition>>(parameters, "EmptyPositions", [])
            };
            return GridLayoutBuilder.BuildGrid(meta);
        }

        /// <summary>
        /// 从参数字典构建极坐标（环形）布局。
        /// </summary>
        /// <param name="parameters">布局参数字典，支持 "RadiusStep"、"Rings" 和 "SeatsPerRing" 键。</param>
        /// <returns>极坐标布局定义。</returns>
        private static ClassroomLayoutDefinition BuildPolarLayout(Dictionary<string, object> parameters)
        {
            var meta = new PolarLayoutMetadata
            {
                RadiusStep = GetParameter(parameters, "RadiusStep", 1.0),
                Rings = GetParameter(parameters, "Rings", 2),
                SeatsPerRing = GetParameter(parameters, "SeatsPerRing", 8),
                RingSeatCounts = GetParameter<List<int>>(parameters, "RingSeatCounts", []),
                StartAngleDegrees = GetParameter(parameters, "StartAngleDegrees", 0.0),
                EndAngleDegrees = GetParameter(parameters, "EndAngleDegrees", 180.0),
                EmptyPositions = GetParameter<List<PolarRingAngle>>(parameters, "EmptyPositions", [])
            };
            return PolarLayoutBuilder.BuildPolar(meta);
        }

        /// <summary>
        /// 从参数字典构建自由形式布局。
        /// </summary>
        /// <param name="parameters">布局参数字典，支持 "Points" 键（坐标点列表）。</param>
        /// <returns>自由形式布局定义。</returns>
        private static ClassroomLayoutDefinition BuildFreeformLayout(Dictionary<string, object> parameters)
        {
            var points = new List<(double X, double Y, int? Row, int? Column, int? GroupId)>();
            if (parameters.TryGetValue("Points", out var rawPoints) && rawPoints is System.Collections.IList list)
            {
                foreach (var item in list)
                {
                    if (item is Dictionary<string, object> dict)
                    {
                        double x = GetParameter(dict, "X", 0.0);
                        double y = GetParameter(dict, "Y", 0.0);
                        int? row = dict.ContainsKey("Row") ? global::SeatFlow.Application.Services.ApplicationFacade.GetParameter<int>(dict, "Row", 0) : null;
                        int? col = dict.ContainsKey("Column") ? global::SeatFlow.Application.Services.ApplicationFacade.GetParameter<int>(dict, "Column", 0) : null;
                        int? groupId = dict.ContainsKey("GroupId") ? global::SeatFlow.Application.Services.ApplicationFacade.GetParameter<int>(dict, "GroupId", 0) : null;
                        points.Add((x, y, row, col, groupId));
                    }
                }
            }
            return FreeformLayoutBuilder.BuildFreeform(points);
        }

        /// <summary>
        /// 从字典中安全地获取指定键的值，若不存在或类型转换失败则返回默认值。
        /// </summary>
        /// <typeparam name="T">期望的值类型。</typeparam>
        /// <param name="parameters">参数字典。</param>
        /// <param name="key">键名。</param>
        /// <param name="defaultValue">默认值。</param>
        /// <returns>转换后的值或默认值。</returns>
        private static T GetParameter<T>(Dictionary<string, object> parameters, string key, T defaultValue)
        {
            if (parameters.TryGetValue(key, out var value))
            {
                try
                {
                    if (value is T typedValue) return typedValue;
                    return (T)Convert.ChangeType(value, typeof(T));
                }
                catch { return defaultValue; }
            }
            return defaultValue;
        }

        #endregion

        #region 数据统计与删除（设置页「存储」板块）

        /// <inheritdoc />
        public async Task<DataStatistics> GetDataStatisticsAsync(CancellationToken ct = default)
        {
            var rosters = await _datasetRepo.ListAsync(ct);
            var venues = await _venueRepo.ListVenueSummariesAsync(ct);
            var snapshotCount = await _snapshotRepository.CountAsync(ct);

            return new DataStatistics(rosters.Count, venues.Count, snapshotCount);
        }

        /// <inheritdoc />
        /// <remarks>
        /// 删除顺序固定为「快照 → 名单 → 会场 → 应用配置」：先删引用会场/名单的记录，中途失败也只会留下
        /// 仍在界面上可见的会场/名单，而不是指向已不存在数据的孤儿快照；应用配置最后删，
        /// 商业数据删干净之前不会先把主题/语言等配置弄没。
        /// 走各仓储的删除 API（而不是直接删文件），保证仓储内部索引与删除动作一致。
        /// </remarks>
        public async Task<DataDeletionResult> DeleteDataAsync(DataDeletionSelection selection, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(selection);

            var snapshots = 0;
            var rosters = 0;
            var venues = 0;

            if (selection.Snapshots)
            {
                // 只要 id：反序列化整份快照（内嵌布局）在这里没有意义
                foreach (var snapshotId in await _snapshotRepository.ListIdsAsync(ct))
                {
                    ct.ThrowIfCancellationRequested();
                    await _snapshotRepository.DeleteAsync(snapshotId, ct);
                    snapshots++;
                }
            }

            if (selection.Rosters)
            {
                foreach (var dataset in await _datasetRepo.ListAsync(ct))
                {
                    ct.ThrowIfCancellationRequested();
                    await _datasetRepo.DeleteAsync(dataset.Id, ct);
                    rosters++;
                }
            }

            if (selection.Venues)
            {
                foreach (var venueId in await _venueRepo.ListVenueIdsAsync(ct))
                {
                    ct.ThrowIfCancellationRequested();
                    await _venueRepo.DeleteAsync(venueId, ct);
                    venues++;
                }
            }

            if (selection.AppSettings)
                await _appSettingsRepo.DeleteAsync(ct);

            // 被删数据的当前工作区已无意义，回到空态避免继续基于失效会场/名单操作
            ClearWorkspace();

            logger.LogInformation(
                "删除数据完成：名单 {Rosters} 个、会场 {Venues} 个、快照 {Snapshots} 条、应用配置 {AppSettings}",
                rosters, venues, snapshots, selection.AppSettings ? "已删除" : "保留");

            return new DataDeletionResult(rosters, venues, snapshots, selection.AppSettings);
        }

        #endregion

        #region SeatSets 数据包

        /// <inheritdoc />
        public Task<int> ExportSeatSetsAsync(string outputPath, SeatSetsExportSelection selection, CancellationToken ct = default)
            => _seatSetsService.ExportAsync(outputPath, selection, ct);

        /// <inheritdoc />
        public Task<SeatSetsImportResult> ImportSeatSetsAsync(string filePath, SeatSetsExportSelection selection,
            IProgress<double>? progress = null, CancellationToken ct = default)
            => _seatSetsService.ImportAsync(filePath, selection, progress, ct);

        /// <inheritdoc />
        public Task<SeatSetsValidationResult> ValidateSeatSetsAsync(string filePath, CancellationToken ct = default)
            => _seatSetsService.ValidateAsync(filePath, ct);

        /// <inheritdoc />
        public Task<string?> DiscoverSeatSetsFileAsync(CancellationToken ct = default)
            => _seatSetsService.DiscoverAsync(ct);

        /// <inheritdoc />
        public Task<SeatSetsExportSelection> ProbeSeatSetsCategoriesAsync(string filePath, CancellationToken ct = default)
            => _seatSetsService.ProbeCategoriesAsync(filePath, ct);

        #endregion

        /// <summary>
        /// 生成失败时恢复当前工作区/会场/名单指针，避免异常路径留下与 UI 画布不一致的半成品状态。
        /// 生成成功时调用 <see cref="Commit"/> 后不再回滚。
        /// </summary>
        private sealed class GenerationStateGuard(ApplicationFacade owner) : IDisposable
        {
            private readonly SeatingWorkspace? _workspace = owner._currentWorkspace;
            private readonly ClassroomLayoutDefinition? _layout = owner._currentLayout;
            private readonly string? _datasetId = owner._currentDatasetId;
            private bool _committed;

            public void Commit() => _committed = true;

            public void Dispose()
            {
                if (_committed) return;
                owner._currentWorkspace = _workspace;
                owner._currentLayout = _layout;
                owner._currentDatasetId = _datasetId;
            }
        }
    }
}
