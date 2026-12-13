using System;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SeatFlow.Application.Interfaces;
using SeatFlow.Core.Models;
using SeatFlow.Core.Providers;
using SeatFlow.Core.Telemetry;
using SeatFlow.Presentation.Avalonia.Services;
using SeatFlow.Presentation.Avalonia.Telemetry;
using SeatFlow.Presentation.Avalonia.ViewModels;
using SeatFlow.Presentation.Avalonia.Views;
using Avalonia;
using Avalonia.Controls;
using Serilog;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using AvaloniaApplication = Avalonia.Application;

namespace SeatFlow.Presentation.Avalonia
{
    // AVLN3001: DI requires parameterized constructor, no public parameterless ctor
#pragma warning disable AVLN3001
    public partial class App(
        IServiceProvider serviceProvider,
        bool isFirstInstance = true,
        string? pendingSeatSetsFilePath = null,
        string? autoImportSeatSetsPath = null) : AvaloniaApplication
    {
        private readonly IServiceProvider _serviceProvider = serviceProvider;
        private readonly bool _isFirstInstance = isFirstInstance;
        private bool _isFirstLaunch;
        private bool _isFirstLaunchPending;
        /// <summary>启动检查前记录的 AppSettings 是否存在（“不再提醒”写盘会创建文件，不能据此判定首启）。</summary>
        private bool? _settingsExistedAtStartup;
        private bool _appStartRecorded;
        private bool _oobeCompleted;
        private readonly TaskCompletionSource _startupCompletion =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>命令行传入的 .seatsets 文件路径（双击打开或命令行导入）；管道转发时会更新。</summary>
        private string? _pendingSeatSetsFilePath = pendingSeatSetsFilePath;

        /// <summary>在 AppData 创建前自动扫描到的 .seatsets 文件路径（首次启动数据恢复）。</summary>
        private readonly string? _autoImportSeatSetsPath = autoImportSeatSetsPath;

        /// <summary>单实例命名管道名（第二个进程通过它转发 .seatsets 文件路径）。</summary>
        internal const string SeatSetsPipeName = "SeatFlow_SeatSetsPipe";

        internal IServiceProvider ServiceProvider => _serviceProvider;

        public override void Initialize()
        {
            ApplyLanguageFromSettings();
            AvaloniaXamlLoader.Load(this);
        }

        private async Task RestoreSettingsAsync()
        {
            try
            {
                var facade = _serviceProvider.GetRequiredService<IApplicationFacade>();
                var settings = await facade.LoadAppSettingsAsync();
                ApplyTheme(settings.Theme);
                ApplyLanguage(settings.Language);
                AccentColorApplier.Apply(settings.AccentColor);

                if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
                    && desktop.MainWindow is { } window)
                {
                    var ws = settings.WindowState;
                    // 先设置最大化状态，避免先设尺寸再最大化导致的闪烁
                    if (ws.IsMaximized)
                        window.WindowState = WindowState.Maximized;

                    // 非最大化时才恢复尺寸（最大化状态下尺寸由系统管理）
                    if (!ws.IsMaximized && ws.Width > 0 && ws.Height > 0)
                    {
                        window.Width = ws.Width;
                        window.Height = ws.Height;
                    }

                    // 始终恢复窗口位置，包括 (0,0)（它是合法的屏幕坐标）
                    window.Position = new PixelPoint((int)ws.Left, (int)ws.Top);
                }

                // 仅在配置文件不存在时创建默认文件，防止覆盖已有设置。
                // 走存储抽象而非 File.Exists（WASM 端 File.Exists 对相对路径恒为 false）。
                var repo = _serviceProvider.GetRequiredService<Core.Providers.IAppSettingsRepository>();
                if (!await repo.ExistsAsync())
                {
                    // 首启检测落盘失败时，至少保证默认设置里保留首启标记，崩溃后仍能重新进入 OOBE。
                    if (_isFirstLaunchPending)
                        settings.IsFirstLaunch = true;
                    await facade.SaveAppSettingsAsync(settings);
                }

                var logger = _serviceProvider.GetRequiredService<ILogger<App>>();
                logger.LogInformation("窗口设置已恢复");
            }
            catch (Exception ex)
            {
                var logger = _serviceProvider.GetRequiredService<ILogger<App>>();
                logger.LogWarning(ex, "恢复窗口设置失败");
                try
                {
                    _serviceProvider.GetRequiredService<ITelemetryService>()
                        .RecordError("startup", $"RestoreSettings: {ex.Message}");
                }
                catch { /* 遥测可能未启用 */ }
            }
        }

        private void ApplyLanguageFromSettings()
        {
            // 浏览器端禁止阻塞等待（Cannot wait on monitors on this runtime），
            // 语言已在 SeatFlow.Browser/Program.Main 中于 Avalonia 启动前异步预加载。
            if (OperatingSystem.IsBrowser())
                return;

            try
            {
                var facade = _serviceProvider.GetRequiredService<IApplicationFacade>();
                // Task.Run 跳到线程池（无 SynchronizationContext），避免在 UI 调度器未就绪时死锁
                var settings = Task.Run(() => facade.LoadAppSettingsAsync(CancellationToken.None)).GetAwaiter().GetResult();
                ApplyLanguage(settings.Language);
            }
            catch (Exception ex)
            {
                var logger = _serviceProvider.GetRequiredService<ILogger<App>>();
                logger.LogWarning(ex, "应用语言设置失败");
            }
        }

        /// <summary>应用界面语言（供桌面 App.Initialize 与浏览器启动前预加载复用）。</summary>
        internal static void ApplyLanguage(string language)
        {
            try
            {
                var culture = string.IsNullOrEmpty(language)
                    ? CultureInfo.InstalledUICulture
                    : new CultureInfo(language);

                CultureInfo.CurrentCulture = culture;
                CultureInfo.CurrentUICulture = culture;
                CultureInfo.DefaultThreadCurrentCulture = culture;
                CultureInfo.DefaultThreadCurrentUICulture = culture;
                Lang.Resources.Culture = culture;
            }
            catch (CultureNotFoundException)
            {
                // 无效的语言代码，保持系统默认
            }
        }

        private void ApplyTheme(ThemeMode mode)
        {
            RequestedThemeVariant = mode switch
            {
                ThemeMode.Light => ThemeVariant.Light,
                ThemeMode.Dark => ThemeVariant.Dark,
                _ => ThemeVariant.Default
            };
        }

        public override void OnFrameworkInitializationCompleted()
        {
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                var mainShell = _serviceProvider.GetRequiredService<MainShellViewModel>();
                var mainWindow = _serviceProvider.GetRequiredService<MainWindow>();
                mainWindow.DataContext = mainShell;
                desktop.MainWindow = mainWindow;

                _serviceProvider.GetRequiredService<IFileService>().SetTopLevel(mainWindow);
                _serviceProvider.GetRequiredService<IDialogService>().SetTopLevel(mainWindow);

                // 启动看门狗，防止 UI 卡死无法退出
                // 启动看门狗，防止 UI 卡死无法退出（对话框服务由 DI 注入）
                var watchdog = _serviceProvider.GetRequiredService<WatchdogService>();
                watchdog.Start();
                var pingTimer = new global::Avalonia.Threading.DispatcherTimer(
                    TimeSpan.FromSeconds(3),
                    global::Avalonia.Threading.DispatcherPriority.Background,
                    (_, _) => watchdog.Ping());
                pingTimer.Start();

                // 全角字符输入转换（全角数字/符号 → 半角）
                Behaviors.ChineseInputNormalizer.Attach(mainWindow);

                // 全局键盘快捷键（Ctrl+Z/Y 撤销/重做、Ctrl+S 保存、Delete 删除、Esc 取消）
                _serviceProvider.GetRequiredService<Behaviors.KeyboardShortcutHandler>().Attach(mainWindow);

                // 全局文件拖放导入（覆盖层与命名控件位于 MainView 的 NameScope）
                _serviceProvider.GetRequiredService<Behaviors.FileDropHandler>().Attach(mainWindow.ShellView);

                // 退出看门狗：关闭信号发出后 20s 内未退出则强制终止
                desktop.ShutdownRequested += (_, _) =>
                {
                    // 记录应用退出遥测（fire-and-forget，不阻塞退出）
                    try
                    {
                        var telemetry = _serviceProvider.GetRequiredService<ITelemetryService>();
                        telemetry.RecordEvent(TelemetryEventTypes.AppExit);
                        // 后台刷新，不等待结果，避免阻塞退出
                        _ = Task.Run(() => telemetry.FlushAsync(TimeSpan.FromSeconds(2)));
                    }
                    catch { /* 遥测退出失败静默处理 */ }

                    // 手动关闭 Serilog（因为 DI 注册使用了 dispose: false 避免竞态）
                    Log.CloseAndFlush();

                    var exitLogger = _serviceProvider.GetRequiredService<ILogger<App>>();
                    Task.Run(async () =>
                    {
                        await Task.Delay(TimeSpan.FromSeconds(20));
                        exitLogger.LogCritical("程序退出超时（20s），强制终止进程");
                        Environment.Exit(0);
                    });
                };

                // 启动命名管道服务器：接收第二个进程转发的 .seatsets 文件路径
                StartSeatSetsPipeServer();

                // 按序执行：环境检查 → 自动导入 → 首启检测 → 恢复设置
                _ = SafeInitializeAsync(desktop);

                // 处理双击 .seatsets 文件（延迟到 UI 就绪后执行）
                HandlePendingSeatSetsFile();
            }
            else if (ApplicationLifetime is ISingleViewApplicationLifetime singleView)
            {
                // WebAssembly/单视图宿主：整个应用渲染在单个浏览页面中。
                // 注意：浏览器端 BrowserSingleViewLifetime 实现的是 ISingleViewApplicationLifetime，
                // 而非 Android 的 IActivityApplicationLifetime（后者在 WASM 下永远匹配不到 → 白屏）。
                // 浏览器端不能构造 Window（Browser doesn't support windowing platform），
                // 必须提供 UserControl 作为 MainView。
                var mainShell = _serviceProvider.GetRequiredService<MainShellViewModel>();
                var mainView = _serviceProvider.GetRequiredService<MainView>();
                mainView.DataContext = mainShell;
                singleView.MainView = mainView;

                // 浏览器端 SetTopLevel 需要 TopLevel（EmbeddableControlRoot）。
                // 注意：ISingleTopLevelApplicationLifetime.TopLevel 被标记为 PrivateApi 不可访问，
                // 因此通过 TopLevel.GetTopLevel 从已附加的 MainView 向上解析。
                if (TopLevel.GetTopLevel(mainView) is { } topLevel)
                {
                    _serviceProvider.GetRequiredService<IFileService>().SetTopLevel(topLevel);
                    _serviceProvider.GetRequiredService<IDialogService>().SetTopLevel(topLevel);
                }

                // 浏览器端：HTML5 文件拖放（先落 MEMFS 临时路径，复用按路径导入管线）
                _serviceProvider.GetRequiredService<Behaviors.FileDropHandler>().Attach(mainView);

#if BROWSER
                // 浏览器关闭/刷新前的未保存提示（调度器已就绪）
                _serviceProvider.GetRequiredService<Services.Web.WebUnsavedChangesGuard>().Start();
#endif

                // 浏览器无独立窗口：全角输入转换等附加行为在浏览器模式不需要
                _ = SafeInitializeAsync();
            }

            base.OnFrameworkInitializationCompleted();
        }

        /// <summary>
        /// 后台监听命名管道，接收第二个进程转发的 .seatsets 文件路径。
        /// 收到有效路径后通过 Dispatcher 排程到 UI 线程处理。
        /// </summary>
        private void StartSeatSetsPipeServer()
        {
            _ = Task.Run(async () =>
            {
                // 浏览器端（WASM）无命名管道 API，且单进程模型无需转发
                if (OperatingSystem.IsBrowser())
                    return;

                var logger = _serviceProvider.GetRequiredService<ILogger<App>>();
                while (true)
                {
                    try
                    {
                        using var server = new System.IO.Pipes.NamedPipeServerStream(
                            SeatSetsPipeName, PipeDirection.In, 1);
                        await server.WaitForConnectionAsync();
                        using var reader = new StreamReader(server);
                        var path = await reader.ReadLineAsync();

                        if (!string.IsNullOrEmpty(path) && File.Exists(path))
                        {
                            logger.LogInformation("[SeatSets] 管道收到文件路径: {Path}", path);
                            Dispatcher.UIThread.Post(() =>
                            {
                                _pendingSeatSetsFilePath = path;
                                HandlePendingSeatSetsFile();
                            }, DispatcherPriority.Background);
                        }
                    }
                    catch (Exception ex)
                    {
                        logger.LogWarning(ex, "[SeatSets] 管道服务器异常，1s 后重试");
                        await Task.Delay(1000);
                    }
                }
            });
        }

        /// <summary>
        /// 处理待导入的 .seatsets 文件（来自命令行参数、双击打开或管道转发）。
        /// 延迟到 Background 优先级执行，确保 UI 已完全初始化。
        /// </summary>
        private void HandlePendingSeatSetsFile()
        {
            var filePath = _pendingSeatSetsFilePath;
            if (string.IsNullOrEmpty(filePath))
                return;

            // 清理静态状态，防止重复处理
            _pendingSeatSetsFilePath = null;

            Dispatcher.UIThread.Post(async () =>
            {
                await HandleSeatSetsFileOpenAsync(filePath);
            }, DispatcherPriority.Background);
        }

        private async Task<bool> RunStartupChecksAsync(IClassicDesktopStyleApplicationLifetime desktop)
        {
            var dialog = _serviceProvider.GetRequiredService<IDialogService>();

            // 单实例检查
            if (!_isFirstInstance)
            {
                await DialogServiceShim.ShowWarningAsync(dialog,
                    Lang.Resources.App_AlreadyRunning,
                    Lang.Resources.App_AlreadyRunningMessage);
                desktop.Shutdown();
                return false;
            }

            // 运行环境检查
            var settingsRepo = _serviceProvider.GetRequiredService<IAppSettingsRepository>();
            AppSettings settings;
            try
            {
                settings = await settingsRepo.LoadAsync();
            }
            catch
            {
                settings = new AppSettings();
            }

            if (!settings.SuppressEnvironmentWarning)
            {
                var (hasWarning, envMessage) = StartupGuard.CheckEnvironment();
                if (hasWarning)
                {
                    var result = await DialogServiceShim.ShowEnvironmentWarningAsync(dialog, envMessage);
                    if (result is 1) // "不再提醒" / "Don't remind again" 按钮
                    {
                        try
                        {
                            await SuppressEnvironmentWarningAsync(settingsRepo);
                        }
                        catch
                        {
                            // 保存失败忽略
                        }
                    }
                }
            }

            return true;
        }

        /// <summary>
        /// 只更新 <see cref="AppSettings.SuppressEnvironmentWarning"/>：
        /// 重新读取最新设置再保存，避免覆盖首启标记 / .seatsets 导入的其他字段。
        /// </summary>
        internal static Task SuppressEnvironmentWarningAsync(IAppSettingsRepository settingsRepo)
            => UpdateSingleSettingAsync(settingsRepo,
                static s => s.SuppressEnvironmentWarning,
                static s => s.SuppressEnvironmentWarning = true);

        /// <summary>
        /// 只更新 <see cref="AppSettings.SuppressUpdateFailedNotice"/>（“更新检查失败”弹窗的“不再提示”）。
        /// 与 <see cref="SuppressEnvironmentWarningAsync"/> 一致：重读最新设置再写单字段。
        /// </summary>
        internal static Task SuppressUpdateFailedNoticeAsync(IAppSettingsRepository settingsRepo)
            => UpdateSingleSettingAsync(settingsRepo,
                static s => s.SuppressUpdateFailedNotice,
                static s => s.SuppressUpdateFailedNotice = true);

        /// <summary>重读最新设置 → 若未置位则只改这一个字段并写盘（保留其他并发写入的字段）。</summary>
        private static async Task UpdateSingleSettingAsync(
            IAppSettingsRepository settingsRepo,
            Func<AppSettings, bool> alreadySet,
            Action<AppSettings> apply)
        {
            var latest = await settingsRepo.LoadAsync();
            if (alreadySet(latest)) return;

            apply(latest);
            await settingsRepo.SaveAsync(latest);
        }

        /// <summary>
        /// 检测是否进入 OOBE。真实首启/重跑标记/本次 .seatsets 自动导入任一成立即首启；
        /// 判定为首启时把 <see cref="AppSettings.IsFirstLaunch"/> 落盘为 true（不写 false）。
        /// </summary>
        private async Task<bool> DetectFirstLaunchAsync()
        {
            try
            {
                var repo = _serviceProvider.GetRequiredService<IAppSettingsRepository>();
                // 优先使用启动检查前的采样：环境警告“不再提醒”可能在检测前创建 AppSettings.json。
                // 走存储抽象（WASM 端 File.Exists 对相对路径恒为 false，会导致每次启动都当作首次启动）。
                var isTrueFirstLaunch = _settingsExistedAtStartup is { } existed
                    ? !existed
                    : !await repo.ExistsAsync();

                var facade = _serviceProvider.GetRequiredService<IApplicationFacade>();
                var settings = await facade.LoadAppSettingsAsync();
                var restoreState = _serviceProvider.GetRequiredService<StartupRestoreState>();

                var shouldEnter = FirstLaunchPolicy.ShouldEnterOobe(
                    isTrueFirstLaunch,
                    settings.IsFirstLaunch,
                    restoreState.SeatSetsImported);

                if (shouldEnter && !settings.IsFirstLaunch)
                {
                    settings.IsFirstLaunch = true;
                    try
                    {
                        await facade.SaveAppSettingsAsync(settings);
                    }
                    catch (Exception saveEx)
                    {
                        // 本次仍显示 OOBE；RestoreSettingsAsync 创建默认设置时再补写 true。
                        _isFirstLaunchPending = true;
                        var logger = _serviceProvider.GetRequiredService<ILogger<App>>();
                        logger.LogWarning(saveEx, "[OOBE] 首启标记落盘失败，稍后重试");
                    }
                }

                return shouldEnter;
            }
            catch (Exception ex)
            {
                var logger = _serviceProvider.GetRequiredService<ILogger<App>>();
                logger.LogError(ex, "[OOBE] DetectFirstLaunchAsync 异常");
                return false;
            }
        }

        private void StartOobeDeferred()
        {
            try
            {
                var oobe = _serviceProvider.GetRequiredService<IOobeService>();
                oobe.Completed -= OnOobeCompleted;
                oobe.Completed += OnOobeCompleted;

                Dispatcher.UIThread.Post(async () =>
                {
                    try
                    {
                        await oobe.StartAsync();
                    }
                    catch (Exception ex)
                    {
                        var logger = _serviceProvider.GetRequiredService<ILogger<App>>();
                        logger.LogError(ex, "[OOBE] StartAsync 异常");
                    }
                }, DispatcherPriority.Background);
            }
            catch (Exception ex)
            {
                var logger = _serviceProvider.GetRequiredService<ILogger<App>>();
                logger.LogError(ex, "[OOBE] StartOobeDeferred 异常");
            }
        }

        private void OnOobeCompleted(object? sender, EventArgs e)
        {
            _oobeCompleted = true;
            RecordAppStartTelemetryOnce();
            ScheduleAutoUpdateCheck();
        }

        /// <summary>每次启动只记录一次启动遥测；未同意遥测时服务内部 no-op。</summary>
        private void RecordAppStartTelemetryOnce()
        {
            if (_appStartRecorded) return;
            _appStartRecorded = true;
            RecordAppStartTelemetry();
        }

        /// <summary>启动初始化（fire-and-forget）的异常兜底：避免未观察异常导致运行时被拆毁。</summary>
        private async Task SafeInitializeAsync(IClassicDesktopStyleApplicationLifetime? desktop = null)
        {
            try
            {
                await InitializeAsync(desktop);
            }
            catch (Exception ex)
            {
                try
                {
                    _serviceProvider.GetRequiredService<ILogger<App>>().LogError(ex, "应用启动初始化失败");
                }
                catch { /* 日志服务不可用时静默 */ }
            }
            finally
            {
                _startupCompletion.TrySetResult();
            }
        }

        private async Task InitializeAsync(IClassicDesktopStyleApplicationLifetime? desktop)
        {
            // 首启判定必须在环境检查之前采样：环境警告的“不再提醒”会创建 AppSettings.json，
            // 否则真实首启会被误判为非首启而跳过 OOBE。
            var settingsRepo = _serviceProvider.GetRequiredService<IAppSettingsRepository>();
            _settingsExistedAtStartup = await settingsRepo.ExistsAsync();

            // 环境检查与首启检测串行：环境警告的“不再提醒”写盘不会覆盖首启标记/导入设置。
            if (desktop is not null && !await RunStartupChecksAsync(desktop))
                return;

            // 在 AppData 创建前先检查自动导入 .seatsets（仅在 AppData 不存在时生效）
            await CheckSeatSetsAutoImportAsync();

            // 1. 检测首启并落盘（必须在 RestoreSettings 之前，因为后者会创建 AppSettings.json）
            _isFirstLaunch = await DetectFirstLaunchAsync();

            await RestoreSettingsAsync();

            // 2. 首启：进入 OOBE；遥测/更新都等 OOBE 完成后再启用。
            if (_isFirstLaunch)
            {
                StartOobeDeferred();
                return;
            }

            // 3. 非首启：正常记录启动遥测并调度更新检查。
            RecordAppStartTelemetryOnce();
            ScheduleAutoUpdateCheck();
        }

        /// <summary>
        /// 在 AppData 目录尚未包含用户数据时（首次启动），
        /// 自动导入 exe 目录中预先放置的 .seatsets 文件。
        /// 文件路径在 DI 初始化前由 Program.DiscoverAutoImportSeatSetsFile 完成扫描，
        /// 避免了 AddSeatFlowApplication 创建 AppData/Logs 导致的误判。
        /// </summary>
        private async Task CheckSeatSetsAutoImportAsync()
        {
            var seatsetsPath = _autoImportSeatSetsPath;
            if (string.IsNullOrEmpty(seatsetsPath))
                return;

            try
            {
                var facade = _serviceProvider.GetRequiredService<IApplicationFacade>();
                var logger = _serviceProvider.GetRequiredService<ILogger<App>>();
                logger.LogInformation("[SeatSets] 自动发现数据包: {Path}，准备导入...", seatsetsPath);

                // 校验文件
                var validation = await facade.ValidateSeatSetsAsync(seatsetsPath, CancellationToken.None);
                if (!validation.IsValid)
                {
                    logger.LogWarning("[SeatSets] 自动发现的数据包校验失败: {Errors}",
                        string.Join("; ", validation.ValidationErrors));
                    return;
                }

                // 全量导入
                var selection = new SeatFlow.Core.Models.SeatSets.SeatSetsExportSelection
                {
                    IncludeAppSettings = true,
                    IncludeVenues = true,
                    IncludeRosters = true,
                    IncludeSnapshots = true,
                    IncludeStrategyConfig = true
                };

                var result = await facade.ImportSeatSetsAsync(seatsetsPath, selection,
                    progress: null, CancellationToken.None);

                var restoreState = _serviceProvider.GetRequiredService<StartupRestoreState>();
                restoreState.SeatSetsImported = result.Restored > 0;
                restoreState.RestoredFiles = result.Restored;
                restoreState.FailedFiles = result.Failed;
                restoreState.Errors = result.Errors;

                if (result.Success)
                {
                    logger.LogInformation("[SeatSets] 自动导入成功: {Restored} 个文件", result.Restored);
                }
                else
                {
                    logger.LogWarning("[SeatSets] 自动导入部分完成: {Restored}/{Total} 成功, {Failed} 失败",
                        result.Restored, result.TotalFiles, result.Failed);
                    if (result.Errors.Count > 0)
                        logger.LogWarning("[SeatSets] 导入错误: {Errors}",
                            string.Join("; ", result.Errors.Take(5)));
                }
            }
            catch (Exception ex)
            {
                var logger = _serviceProvider.GetRequiredService<ILogger<App>>();
                logger.LogError(ex, "[SeatSets] 自动导入异常");
                try
                {
                    var restoreState = _serviceProvider.GetRequiredService<StartupRestoreState>();
                    restoreState.Errors = [ex.Message];
                }
                catch { /* 状态服务不可用时静默 */ }
            }
        }

        /// <summary>
        /// 将自动更新检查推迟到 UI 完全启动后（Background 优先级）。
        /// 此时 DI 完全就绪，可以正常创建对话框。
        /// </summary>
        private void ScheduleAutoUpdateCheck()
        {
            Dispatcher.UIThread.Post(async () =>
            {
                // 额外延迟，确保主窗口已完全渲染
                await Task.Delay(500);
                await CheckAutoUpdateAsync();
            }, DispatcherPriority.Background);
        }

        /// <summary>
        /// 根据 AutoUpdateMode 设置执行自动更新检查。
        /// Off → 跳过；CheckOnly → 检查并展示 release notes（仅查看）；
        /// AutoUpdate → 检查并展示 release notes（含下载选项），确认后应用并重启。
        /// </summary>
        private async Task CheckAutoUpdateAsync()
        {
            // OOBE 活跃（含交接）时跳过，避免弹窗冲突
            if (_serviceProvider.GetService<IOobeService>()?.IsActive == true)
                return;

            try
            {
                var facade = _serviceProvider.GetRequiredService<IApplicationFacade>();
                var settings = await facade.LoadAppSettingsAsync();

                if (settings.AutoUpdate == AutoUpdateMode.Off)
                    return;

                var updateService = _serviceProvider.GetRequiredService<IUpdateService>();
                var logger = _serviceProvider.GetRequiredService<ILogger<App>>();

                // 开发模式跳过（NotInstalled）
                if (updateService.Status == UpdateServiceStatus.NotInstalled)
                    return;

                logger.LogInformation("启动时自动检查更新 (Mode={Mode}, Version={Version})",
                    settings.AutoUpdate, VersionInfo.Version);

                var result = await updateService.CheckForUpdatesAsync();

                if (result.ServiceStatus == UpdateServiceStatus.Unavailable)
                {
                    logger.LogWarning("启动检查：更新服务不可达");
                    // 仅抑制提示：检查行为不变，用户选择“不再提示”后不再弹窗。
                    if (!settings.SuppressUpdateFailedNotice)
                        await ShowGitHubFallbackInStartupAsync(updateService);
                    return;
                }

                if (!result.HasUpdate)
                {
                    logger.LogDebug("启动检查：已是最新版本");
                    return;
                }

                logger.LogInformation("启动检查发现新版本: {Version}", result.NewVersion);

                if (AvaloniaApplication.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
                    return;
                if (desktop.MainWindow is not { } mainWindow)
                    return;

                var dialog = await Views.UpdateDialogWindow.CreateAsync(
                    _serviceProvider,
                    result.NewVersion!,
                    allowDownload: settings.AutoUpdate == AutoUpdateMode.AutoUpdate);

                await dialog.ShowDialog<bool>(mainWindow);

                if (dialog.Confirmed)
                {
                    updateService.ApplyUpdatesAndRestart();
                }
            }
            catch (Exception ex)
            {
                var logger = _serviceProvider.GetRequiredService<ILogger<App>>();
                logger.LogWarning(ex, "启动时自动更新检查失败");
            }
        }

        /// <summary>
        /// 更新源不可达时弹窗，询问是否前往 GitHub Releases 页面手动下载；
        /// “不再提示”只在启动检查的这条路径上出现，选择后写盘静默后续启动提示。
        /// </summary>
        private async Task ShowGitHubFallbackInStartupAsync(IUpdateService updateService)
        {
            try
            {
                var dialog = _serviceProvider.GetRequiredService<IDialogService>();
                var choice = await DialogServiceShim.ShowGitHubFallbackAsync(
                    dialog, Lang.Resources.Update_GoToGitHub);

                if (choice is 1) //“不再提示”
                {
                    try
                    {
                        await SuppressUpdateFailedNoticeAsync(
                            _serviceProvider.GetRequiredService<IAppSettingsRepository>());
                    }
                    catch
                    {
                        // 保存失败忽略（下次启动仍会提示）
                    }
                    return;
                }

                if (choice is not 0) return;

                var url = updateService.GetGitHubReleasesUrl(VersionInfo.Version);
                _serviceProvider.GetRequiredService<IUrlOpener>().OpenUrl(url);
            }
            catch (Exception ex)
            {
                var logger = _serviceProvider.GetRequiredService<ILogger<App>>();
                logger.LogWarning(ex, "GitHub 兜底对话框异常");
            }
        }

        /// <summary>
        /// 记录应用启动遥测事件（仅在遥测启用时）。
        /// </summary>
        private void RecordAppStartTelemetry()
        {
            try
            {
                var telemetry = _serviceProvider.GetRequiredService<ITelemetryService>();
                if (telemetry.IsEnabled)
                {
                    telemetry.RecordAppLaunch();
                }
            }
            catch { /* 遥测启动失败静默处理 */ }
        }

        /// <summary>
        /// 处理双击打开或命令行传入的 .seatsets 文件。
        /// 显示选择对话框让用户确认导入类别。
        /// </summary>
        private async Task HandleSeatSetsFileOpenAsync(string filePath)
        {
            var dialog = _serviceProvider.GetRequiredService<IDialogService>();
            var logger = _serviceProvider.GetRequiredService<ILogger<App>>();

            // 等待启动流程完成，避免与自动导入 / 首启检测并发。
            await _startupCompletion.Task;

            // OOBE 活跃（含交接）或首启尚未完成时，显式导入会打断首启状态，直接拒绝并提示。
            var oobe = _serviceProvider.GetService<IOobeService>();
            if (oobe?.IsActive == true || (_isFirstLaunch && !_oobeCompleted))
            {
                logger.LogInformation("[SeatSets] OOBE 活跃，忽略显式导入: {Path}", filePath);
                await DialogServiceShim.ShowWarningAsync(
                    dialog,
                    Lang.Resources.Oobe_SeatSetsBlockedTitle,
                    Lang.Resources.Oobe_SeatSetsBlockedMessage);
                return;
            }

            await Services.SeatSetsImportHelper.ImportAsync(
                filePath, _serviceProvider, dialog, logger, CancellationToken.None);
        }

        /// <summary>
        /// 数据被外部改动后刷新应用状态（.seatsets 导入、设置页删除数据共用）：
        /// 重新加载设置、应用主题和语言、失效各页列表缓存；<paramref name="navigateToWorkbench"/>
        /// 为 true 时再跳回排座工作台（导入用），false 时留在当前页（删除数据用）。
        /// </summary>
        /// <param name="navigateToWorkbench">
        /// 是否在失效缓存后跳回排座工作台：.seatsets 导入后跳（数据来自外部文件，回到默认入口）；
        /// 设置页「删除数据」传 false（留在当前页，用户还要看统计结果）。
        /// </param>
        internal static async Task RefreshAfterImportAsync(IServiceProvider serviceProvider, bool navigateToWorkbench = true)
        {
            try
            {
                var facade = serviceProvider.GetRequiredService<IApplicationFacade>();
                var navigation = serviceProvider.GetRequiredService<INavigationService>();
                var settings = await facade.LoadAppSettingsAsync();

                // 应用主题
                if (AvaloniaApplication.Current is { } app)
                {
                    app.RequestedThemeVariant = settings.Theme switch
                    {
                        ThemeMode.Light => ThemeVariant.Light,
                        ThemeMode.Dark => ThemeVariant.Dark,
                        _ => ThemeVariant.Default
                    };
                }

                // 应用主题色（默认/系统）
                AccentColorApplier.Apply(settings.AccentColor);

                // 应用语言
                try
                {
                    var culture = string.IsNullOrEmpty(settings.Language)
                        ? CultureInfo.InstalledUICulture
                        : new CultureInfo(settings.Language);
                    CultureInfo.CurrentCulture = culture;
                    CultureInfo.CurrentUICulture = culture;
                    CultureInfo.DefaultThreadCurrentCulture = culture;
                    CultureInfo.DefaultThreadCurrentUICulture = culture;
                    Lang.Resources.Culture = culture;
                }
                catch (CultureNotFoundException) { /* 无效语言代码，保持当前 */ }

                // M3/M4：失效各页列表缓存（覆盖设置页 / 系统文件关联等全部导入入口）
                if (serviceProvider.GetService<SeatingArrangementViewModel>() is { } seatVm)
                {
                    seatVm.InvalidateData();

                    // 当前已停留在工作台时 NavigateTo 会被跳过（不触发重新进入/加载），需显式刷新
                    if (navigation.CurrentPage == PageKey.SeatingArrangement)
                        await seatVm.RefreshDataAsync();
                }

                serviceProvider.GetService<VenueConfigurationViewModel>()?.InvalidateData();
                serviceProvider.GetService<MemberManagementViewModel>()?.InvalidateData();
                serviceProvider.GetService<StrategyConfigurationViewModel>()?.InvalidateData();
                serviceProvider.GetService<SnapshotHistoryViewModel>()?.InvalidateData();

                // 导航到默认入口（M3 起为排座工作台）；删除数据时留在当前页
                if (navigateToWorkbench)
                    navigation.NavigateTo(PageKey.SeatingArrangement);
            }
            catch (Exception ex)
            {
                var logger = serviceProvider.GetRequiredService<ILogger<App>>();
                logger.LogWarning(ex, "[SeatSets] 导入后刷新异常");
            }
        }
    }

    internal static class DialogServiceShim
    {
        public static async Task ShowWarningAsync(IDialogService dialog, string title, string message)
        {
            try
            {
                await dialog.ShowWarningAsync(title, message);
            }
            catch
            {
                // 对话框显示失败时静默处理
            }
        }

        /// <returns>0=确定, 1=不再提醒, null=关闭窗口</returns>
        public static async Task<int?> ShowEnvironmentWarningAsync(IDialogService dialog, string message)
        {
            try
            {
                return await dialog.ShowMultiOptionAsync(
                    Lang.Resources.App_EnvironmentWarning,
                    message,
                    Lang.Resources.Common_OK,
                    Lang.Resources.Common_DontRemind);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>更新检查失败兜底弹窗（启动自动检查专用）。</summary>
        /// <returns>0=前往 GitHub, 1=不再提示, 2/null=取消或关闭窗口</returns>
        public static async Task<int?> ShowGitHubFallbackAsync(IDialogService dialog, string message)
        {
            try
            {
                return await dialog.ShowMultiOptionAsync(
                    Lang.Resources.Update_CheckFailed,
                    message,
                    Lang.Resources.Common_OK,
                    Lang.Resources.Common_DontRemind,
                    Lang.Resources.Common_Cancel);
            }
            catch
            {
                return null;
            }
        }
    }
}
