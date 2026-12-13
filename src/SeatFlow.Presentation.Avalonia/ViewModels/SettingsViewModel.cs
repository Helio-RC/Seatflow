using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SeatFlow.Application.Interfaces;
using SeatFlow.Core.Models;
using SeatFlow.Core.Telemetry;
using SeatFlow.Core.Utilities;
using SeatFlow.Presentation.Avalonia.Lang;
using SeatFlow.Presentation.Avalonia.Services;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using AvaloniaApplication = Avalonia.Application;

namespace SeatFlow.Presentation.Avalonia.ViewModels;

public partial class SettingsViewModel : ViewModelBase, IFileDropHandler, IPageLifecycle
{
    private readonly IApplicationFacade _facade;
    private readonly IDialogService _dialog;
    private readonly IOobeService _oobe;
    private readonly IFileService _fileService;
    private readonly ITelemetryService _telemetry;
    private readonly IUpdateService _updateService;
    private readonly IUrlOpener _urlOpener;
    private readonly IServiceProvider _serviceProvider;
    private readonly Behaviors.KeyboardShortcutHandler _shortcutHandler;
    private readonly IDialogGate _dialogGate;
    private readonly IShellLayoutService _layout;
    private readonly ILogger<SettingsViewModel> _logger;

    [ObservableProperty]
    public partial ThemeMode Theme { get; set; }

    [ObservableProperty]
    public partial int ThemeIndex { get; set; }
    public List<string> ThemeOptions { get; } = [Resources.Theme_System, Resources.Theme_Light, Resources.Theme_Dark];

    /// <summary>主题色模式索引（0=默认 #83B6DE，1=跟随系统强调色）。</summary>
    [ObservableProperty]
    public partial int AccentColorIndex { get; set; }
    public List<string> AccentColorOptions { get; } = [Resources.Settings_AccentDefault, Resources.Settings_AccentSystem];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedLanguage))]
    public partial string Language { get; set; } = string.Empty;
    public List<LanguageOption> LanguageOptions { get; } =
    [
        new("", () => Resources.Lang_System) ,
        new("zh-CN", () => Resources.Lang_zhCN) ,
        new("en-US", () => Resources.Lang_enUS) ,
    ];

    private LanguageOption? _selectedLanguage;

    public LanguageOption? SelectedLanguage
    {
        get => _selectedLanguage ?? LanguageOptions.Find(static o => o.Code == "");
        set
        {
            if (SetProperty(ref _selectedLanguage, value))
                Language = value?.Code ?? "";
        }
    }

    [ObservableProperty]
    public partial string DataDirectory { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool ConfirmBeforeClear { get; set; } = true;

    [ObservableProperty]
    public partial int ZoomIndex { get; set; } = 1;
    public List<string> ZoomOptions { get; } = [Resources.Zoom_75, Resources.Zoom_100, Resources.Zoom_125, Resources.Zoom_150];

    private double _defaultZoomLevel = 1.0;
    private string _originalLanguage = string.Empty;

    // ── M5 生命周期（构造器不再 fire-and-forget） ──
    private bool _loaded;
    private CancellationTokenSource? _enterCts;
    /// <summary>本次进入页面加载完成的信号：OnEnter 完成置位；OnLeave 换新的未完成实例。</summary>
    private TaskCompletionSource _enterCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);

    [ObservableProperty]
    public partial string StatusMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial int MaxSnapshotsPerVenue { get; set; } = 30;

    // ── 存储：数据统计（名单 / 会场 / 历史快照条数） ──
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatisticsText))]
    [NotifyPropertyChangedFor(nameof(CanDeleteData))]
    public partial int RosterCount { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatisticsText))]
    [NotifyPropertyChangedFor(nameof(CanDeleteData))]
    public partial int VenueCount { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatisticsText))]
    [NotifyPropertyChangedFor(nameof(CanDeleteData))]
    public partial int SnapshotCount { get; set; }

    /// <summary>统计状态：未取到 / 已加载 / 加载失败（失败时不能一直显示「正在统计…」）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatisticsText))]
    [NotifyPropertyChangedFor(nameof(CanDeleteData))]
    public partial DataStatisticsState StatisticsState { get; set; }

    /// <summary>是否还有可删的数据（统计不可用时保持可用，避免把「读不到」误判成「没有数据」）。</summary>
    public bool CanDeleteData => StatisticsState != DataStatisticsState.Loaded
        || (RosterCount + VenueCount + SnapshotCount) > 0;

    /// <summary>「存储」板块的一行统计文案。</summary>
    public string StatisticsText => StatisticsState switch
    {
        DataStatisticsState.Loaded =>
            string.Format(Resources.Settings_DataStatsFmt, RosterCount, VenueCount, SnapshotCount),
        DataStatisticsState.Failed => Resources.Settings_DataStatsUnavailable,
        _ => Resources.Settings_DataStatsLoading
    };

    [ObservableProperty]
    public partial bool IsSaving { get; set; }

    [ObservableProperty]
    public partial bool TelemetryEnabled { get; set; }

    [ObservableProperty]
    public partial bool SuppressEnvironmentWarning { get; set; }

    /// <summary>启动更新检查失败时不再提示前往 GitHub 下载（只影响启动检查的提示）。</summary>
    [ObservableProperty]
    public partial bool SuppressUpdateFailedNotice { get; set; }

    // ── 键盘快捷键开关 ──
    [ObservableProperty]
    public partial bool UndoShortcutEnabled { get; set; } = true;

    [ObservableProperty]
    public partial bool RedoShortcutEnabled { get; set; } = true;

    [ObservableProperty]
    public partial bool SaveShortcutEnabled { get; set; } = true;

    [ObservableProperty]
    public partial bool ZoomShortcutEnabled { get; set; } = true;

    [ObservableProperty]
    public partial bool DeleteShortcutEnabled { get; set; } = true;

    [ObservableProperty]
    public partial bool EscapeShortcutEnabled { get; set; } = true;

    [ObservableProperty]
    public partial int LogLevelIndex { get; set; } = 1;
    public List<string> LogLevelOptions { get; } =
    [
        Resources.Settings_LogLevel_Debug,
        Resources.Settings_LogLevel_Info,
        Resources.Settings_LogLevel_Warning,
        Resources.Settings_LogLevel_Error
    ];

    // ---- 自动更新模式 ----

    [ObservableProperty]
    public partial AutoUpdateMode AutoUpdate { get; set; }

    [ObservableProperty]
    public partial int AutoUpdateIndex { get; set; }

    public List<string> AutoUpdateOptions { get; } =
    [
        Resources.Settings_AutoUpdate_Off,
        Resources.Settings_AutoUpdate_CheckOnly,
        Resources.Settings_AutoUpdate_Auto,
    ];

    // ---- 更新相关属性 ----

    [ObservableProperty]
    public partial string UpdateStatusMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsCheckingUpdate { get; set; }

    [ObservableProperty]
    public partial bool IsUpdateAvailable { get; set; }

    [ObservableProperty]
    public partial string? UpdateVersionText { get; set; }

    [ObservableProperty]
    public partial int UpdateDownloadProgress { get; set; }

    [ObservableProperty]
    public partial bool IsDownloading { get; set; }

    /// <summary>是否有已下载但未应用的更新（重启即可应用）。</summary>
    [ObservableProperty]
    public partial bool HasPendingUpdate { get; set; }

    public SettingsViewModel(IApplicationFacade facade, IDialogService dialog, IOobeService oobe, IFileService fileService, ITelemetryService telemetry, IUpdateService updateService, IUrlOpener urlOpener, IServiceProvider serviceProvider, Behaviors.KeyboardShortcutHandler shortcutHandler, IDialogGate dialogGate, IShellLayoutService layout, ILogger<SettingsViewModel>? logger = null) : base(dialog, logger)
    {
        _facade = facade;
        _dialog = dialog;
        _oobe = oobe;
        _fileService = fileService;
        _telemetry = telemetry;
        _updateService = updateService;
        _urlOpener = urlOpener;
        _serviceProvider = serviceProvider;
        _shortcutHandler = shortcutHandler;
        _dialogGate = dialogGate;
        _layout = layout;
        _logger = logger ?? NullLogger<SettingsViewModel>.Instance;
        _layout.PropertyChanged += OnLayoutPropertyChanged;
    }

    /// <summary>当前运行平台是否为浏览器（WASM）。更新/存储卡片在网页版隐藏。</summary>
    public bool IsWebPlatform => OperatingSystem.IsBrowser();

    /// <summary>外壳布局状态（布局档位）。</summary>
    public IShellLayoutService Layout => _layout;

    /// <summary>设置卡片网格列数（桌面两列、窄屏单列，来源：外壳布局档位）。</summary>
    public int CardColumns => _layout.IsNarrow ? 1 : 2;

    private void OnLayoutPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IShellLayoutService.Tier))
            OnPropertyChanged(nameof(CardColumns));
    }

    // ═══════════════ IPageLifecycle（M5：构造器不再 fire-and-forget） ═══════════════

    /// <summary>设置页为「保存才生效」的编辑页，改动可显式放弃，不参与导航拦截。</summary>
    public bool IsDirty => false;

    /// <summary>本次进入页面初始化（设置加载）的完成信号。</summary>
    public Task InitializationTask => _enterCompletion.Task;

    public async Task OnEnterAsync(CancellationToken ct)
    {
        _enterCts?.Cancel();
        _enterCts?.Dispose();
        _enterCts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        var completion = _enterCompletion;
        try
        {
            // 首次进入加载；失败/取消不置位，下次进入自动重试
            if (!_loaded)
                _loaded = await LoadAsync(_enterCts.Token);

            // 统计每次进入都刷新：数据可能在其他页面被增删
            await RefreshDataStatisticsAsync(_enterCts.Token);
        }
        catch (OperationCanceledException)
        {
            // 离开页面取消，保持未加载状态以便下次重试
        }
        finally
        {
            completion.TrySetResult();
        }
    }

    public Task OnLeaveAsync()
    {
        _enterCts?.Cancel();
        _enterCts?.Dispose();
        _enterCts = null;
        // 为下一次进入准备新的完成信号
        _enterCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        return Task.CompletedTask;
    }

    /// <returns>加载成功返回 true；取消向上抛出；其他失败返回 false 以便下次重试。</returns>
    private async Task<bool> LoadAsync(CancellationToken ct)
    {
        try
        {
            var settings = await _facade.LoadAppSettingsAsync(ct);

            Theme = settings.Theme;
            ThemeIndex = Theme switch { ThemeMode.Light => 1, ThemeMode.Dark => 2, _ => 0 };
            AccentColorIndex = settings.AccentColor == AccentColorMode.System ? 1 : 0;

            Language = settings.Language;
            _originalLanguage = settings.Language;
            _selectedLanguage = LanguageOptions.FirstOrDefault(o => o.Code == Language);
            OnPropertyChanged(nameof(SelectedLanguage));

            DataDirectory = settings.DataDirectory;

            ConfirmBeforeClear = settings.ConfirmBeforeClear;

            _defaultZoomLevel = settings.DefaultZoomLevel;
            ZoomIndex = _defaultZoomLevel switch { 0.75 => 0, 1.0 => 1, 1.25 => 2, 1.5 => 3, _ => 1 };

            MaxSnapshotsPerVenue = settings.MaxSnapshotsPerVenue;

            TelemetryEnabled = settings.Telemetry.Enabled;

            SuppressEnvironmentWarning = settings.SuppressEnvironmentWarning;
            SuppressUpdateFailedNotice = settings.SuppressUpdateFailedNotice;

            UndoShortcutEnabled = settings.KeyboardShortcuts.UndoEnabled;
            RedoShortcutEnabled = settings.KeyboardShortcuts.RedoEnabled;
            SaveShortcutEnabled = settings.KeyboardShortcuts.SaveEnabled;
            ZoomShortcutEnabled = settings.KeyboardShortcuts.ZoomWithCtrlEnabled;
            DeleteShortcutEnabled = settings.KeyboardShortcuts.DeleteEnabled;
            EscapeShortcutEnabled = settings.KeyboardShortcuts.EscapeEnabled;
            SyncShortcutConfig();

            var logLevel = settings.Logging.MinimumLevel;
            LogLevelIndex = logLevel switch { "Debug" => 0, "Warning" => 2, "Error" => 3, _ => 1 };

            AutoUpdate = settings.AutoUpdate;
            AutoUpdateIndex = AutoUpdate switch
            {
                AutoUpdateMode.Off => 0,
                AutoUpdateMode.CheckOnly => 1,
                AutoUpdateMode.AutoUpdate => 2,
                _ => 1,
            };

            // 检查是否有已下载但未应用的更新
            RefreshPendingUpdateState();

            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "加载设置失败");
            StatusMessage = Resources.Settings_LoadFailed;
            return false;
        }
    }

    partial void OnLanguageChanged(string value)
    {
        var option = LanguageOptions.FirstOrDefault(o => o.Code == value);
        if (option != null && !ReferenceEquals(option, _selectedLanguage))
        {
            _selectedLanguage = option;
            OnPropertyChanged(nameof(SelectedLanguage));
        }
    }

    partial void OnThemeIndexChanged(int value)
    {
        var mode = value switch { 1 => ThemeMode.Light, 2 => ThemeMode.Dark, _ => ThemeMode.System };
        if (Theme == mode) return;
        Theme = mode;

        if (AvaloniaApplication.Current is { } app)
        {
            app.RequestedThemeVariant = mode switch
            {
                ThemeMode.Light => ThemeVariant.Light,
                ThemeMode.Dark => ThemeVariant.Dark,
                _ => ThemeVariant.Default
            };
        }
    }

    /// <summary>主题色选择即时生效（与主题模式一致，保存时再持久化）。</summary>
    partial void OnAccentColorIndexChanged(int value)
    {
        AccentColorApplier.Apply(value == 1 ? AccentColorMode.System : AccentColorMode.Default);
    }

    partial void OnZoomIndexChanged(int value)
    {
        var zoom = value switch { 0 => 0.75, 1 => 1.0, 2 => 1.25, 3 => 1.5, _ => 1.0 };
        _defaultZoomLevel = zoom;
    }

    partial void OnLogLevelIndexChanged(int value) { }

    partial void OnAutoUpdateIndexChanged(int value)
    {
        AutoUpdate = value switch
        {
            0 => AutoUpdateMode.Off,
            1 => AutoUpdateMode.CheckOnly,
            2 => AutoUpdateMode.AutoUpdate,
            _ => AutoUpdateMode.CheckOnly,
        };
    }

    /// <summary>将 ViewModel 中的快捷键开关同步到 DI 单例的快捷键配置。</summary>
    private void SyncShortcutConfig()
    {
        _shortcutHandler.Config = new KeyboardShortcutConfig
        {
            UndoEnabled = UndoShortcutEnabled,
            RedoEnabled = RedoShortcutEnabled,
            SaveEnabled = SaveShortcutEnabled,
            ZoomWithCtrlEnabled = ZoomShortcutEnabled,
            DeleteEnabled = DeleteShortcutEnabled,
            EscapeEnabled = EscapeShortcutEnabled
        };
    }

    [RelayCommand]
    private async Task SaveSettingsAsync(CancellationToken ct)
    {
        try
        {
            IsSaving = true;
            StatusMessage = Resources.Settings_Saving;

            var settings = await _facade.LoadAppSettingsAsync(ct);

            // 直接在现有对象上修改，保留所有其他字段（Logging、Telemetry 等）
            settings.Theme = Theme;
            settings.AccentColor = AccentColorIndex == 1 ? AccentColorMode.System : AccentColorMode.Default;
            settings.Language = Language;
            settings.DataDirectory = DataDirectory;
            settings.ConfirmBeforeClear = ConfirmBeforeClear;
            settings.DefaultZoomLevel = _defaultZoomLevel;
            settings.MaxSnapshotsPerVenue = MaxSnapshotsPerVenue;
            settings.Telemetry.Enabled = TelemetryEnabled;
            // 遥测实际生效要求 Enabled && ConsentShown：设置页显式启用即视为已同意。
            if (TelemetryEnabled)
                settings.Telemetry.ConsentShown = true;
            settings.SuppressEnvironmentWarning = SuppressEnvironmentWarning;
            settings.SuppressUpdateFailedNotice = SuppressUpdateFailedNotice;

            settings.KeyboardShortcuts.UndoEnabled = UndoShortcutEnabled;
            settings.KeyboardShortcuts.RedoEnabled = RedoShortcutEnabled;
            settings.KeyboardShortcuts.SaveEnabled = SaveShortcutEnabled;
            settings.KeyboardShortcuts.ZoomWithCtrlEnabled = ZoomShortcutEnabled;
            settings.KeyboardShortcuts.DeleteEnabled = DeleteShortcutEnabled;
            settings.KeyboardShortcuts.EscapeEnabled = EscapeShortcutEnabled;
            SyncShortcutConfig();

            settings.Logging.MinimumLevel = LogLevelIndex switch { 0 => "Debug", 2 => "Warning", 3 => "Error", _ => "Information" };
            settings.AutoUpdate = AutoUpdate;

            await _facade.SaveAppSettingsAsync(settings, ct);

            // 同步内存中的遥测状态（SetEnabled 内部也会持久化，此时 settings 已完整）
            _telemetry.SetEnabled(TelemetryEnabled);

            var langChanged = !string.Equals(_originalLanguage, Language, StringComparison.Ordinal);
            _originalLanguage = Language;

            if (langChanged)
            {
                var clicked = await _dialog.ShowMultiOptionAsync(
                    Resources.Settings_LangChangedTitle,
                    Resources.Settings_LangChangedMessage,
                    Resources.Settings_LangChangedRestart,
                    Resources.Common_Later);
                if (clicked == 0)
                {
#if !BROWSER
                    Process.Start(Environment.ProcessPath!);
                    if (AvaloniaApplication.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                        desktop.Shutdown();
#endif
                    return;
                }
            }

            StatusMessage = Resources.Settings_Saved;
        }
        catch (Exception ex)
        {
            StatusMessage = Resources.Settings_SaveFailed;
            await _dialog.ShowErrorAsync(Resources.Settings_SaveFailed, ex.Message);
        }
        finally
        {
            IsSaving = false;
        }
    }

    [RelayCommand]
    private async Task ResetDefaultsAsync()
    {
        var confirmed = await _dialog.ShowConfirmAsync(Resources.Settings_ResetTitle, Resources.Settings_ResetConfirm);
        if (!confirmed) return;

        ThemeIndex = 0;
        AccentColorIndex = 0;
        Language = "";
        DataDirectory = string.Empty;
        ConfirmBeforeClear = true;
        ZoomIndex = 1;
        SuppressEnvironmentWarning = false;
        SuppressUpdateFailedNotice = false;
        UndoShortcutEnabled = true;
        RedoShortcutEnabled = true;
        SaveShortcutEnabled = true;
        ZoomShortcutEnabled = true;
        DeleteShortcutEnabled = true;
        EscapeShortcutEnabled = true;
        LogLevelIndex = 1;
        StatusMessage = Resources.Settings_ResetDone;
    }

    [RelayCommand]
    private async Task BrowseDataDirectoryAsync(CancellationToken ct)
    {
        // 统一对话框门（替代原 _dialogLock + Task.Delay(150)）：门被占用时直接返回
        await _dialogGate.RunAsync(async () =>
        {
            try
            {
                if (AvaloniaApplication.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
                    return;

                var storageProvider = desktop.MainWindow?.StorageProvider;
                if (storageProvider is null) return;

                var folders = await storageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
                {
                    Title = Resources.Settings_FolderTitle,
                    AllowMultiple = false
                });

                if (folders.Count > 0)
                    DataDirectory = folders[0].Path.LocalPath;
            }
            catch (Exception ex) when (ex is TaskCanceledException or OperationCanceledException) { _logger.LogDebug(ex, "目录选择取消"); }
            catch (Exception ex)
            {
                await _dialog.ShowErrorAsync(Resources.Settings_FolderFailed, ex.Message);
            }
        });
    }

    [RelayCommand]
    private async Task RestartGuideAsync()
    {
        try
        {
            var settings = await _facade.LoadAppSettingsAsync();
            settings.IsFirstLaunch = true;
            await _facade.SaveAppSettingsAsync(settings);

            await _oobe.StartAsync(isRestart: true);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "重新启动首次设置失败");
        }
    }

    [RelayCommand]
    private async Task ExportSeatSetsAsync(CancellationToken ct)
    {
        string? exportPath = null;
        try
        {
            // 1. 显示选择对话框（导出模式；桌面 = 窗口，浏览器 = overlay）
            var selection = await _dialog.ShowSeatSetsSelectionAsync(isExport: true, available: null, ct);
            if (selection is null) return;

            // 2. 文件保存（桌面 = 文件对话框；浏览器 = 临时文件 + 浏览器下载）
            var defaultFileName = string.Format(Resources.SeatSets_DefaultFileName)
                + $"_{DateTime.Now:yyyyMMdd_HHmm}";
            var seatSetsFilter = new FilePickerFileType("SeatFlow Data Package")
            {
                Patterns = ["*.seatsets"]
            };

            int count;
            if (OperatingSystem.IsBrowser())
            {
                exportPath = Path.Combine(Path.GetTempPath(), $"seatflow-export-{Guid.NewGuid():N}.seatsets");
                StatusMessage = Resources.SeatSets_Processing;
                count = await _facade.ExportSeatSetsAsync(exportPath, selection, ct);
                if (count > 0)
                {
                    var bytes = await File.ReadAllBytesAsync(exportPath, ct);
                    await _fileService.SaveFileBytesAsync(
                        $"{defaultFileName}.seatsets", bytes, [seatSetsFilter]);
                }
            }
            else
            {
                var file = await _fileService.SaveFileAsync(
                    Resources.SeatSets_ExportTitle,
                    [seatSetsFilter],
                    defaultFileName);

                if (file is null) return;

                StatusMessage = Resources.SeatSets_Processing;
                exportPath = file.Path.LocalPath;
                count = await _facade.ExportSeatSetsAsync(exportPath, selection, ct);
            }

            // 4. 显示结果
            if (count > 0)
            {
                StatusMessage = string.Format(Resources.SeatSets_ExportSuccess, count);
                await _dialog.ShowInfoAsync(Resources.SeatSets_ExportTitle,
                    string.Format(Resources.SeatSets_ExportSuccess, count));
            }
            else
            {
                StatusMessage = Resources.SeatSets_NoDataAvailable;
                await _dialog.ShowWarningAsync(Resources.SeatSets_ExportTitle,
                    Resources.SeatSets_NoDataAvailable);
            }
        }
        catch (Exception ex) when (ex is TaskCanceledException or OperationCanceledException)
        {
            _logger.LogDebug(ex, "导出操作取消");
        }
        catch (Exception ex)
        {
            StatusMessage = Resources.SeatSets_ExportFailed;
            _logger.LogError(ex, "导出数据包失败: {Path}", exportPath);
            await _dialog.ShowErrorAsync(Resources.SeatSets_ExportFailed, ex.Message);
        }
    }
    [RelayCommand]
    private async Task ImportSeatSetsAsync(CancellationToken ct)
    {
        var seatSetsFilter = new FilePickerFileType("SeatFlow Data Package")
        {
            Patterns = ["*.seatsets"]
        };

        var filePath = await _fileService.OpenFilePathAsync(
            Resources.SeatSets_ImportTitle,
            [seatSetsFilter]);

        if (filePath is null) return;

        StatusMessage = Resources.SeatSets_Processing;
        await SeatSetsImportHelper.ImportAsync(
            filePath, _serviceProvider, _dialog, _logger, ct);
        StatusMessage = "";
    }

    // ═══════════════════════════════════════════════
    //  IFileDropHandler
    // ═══════════════════════════════════════════════

    IReadOnlyList<string> IFileDropHandler.AcceptedFileExtensions { get; } =
        [".seatsets"];

    async Task<bool> IFileDropHandler.HandleFileDropAsync(IReadOnlyList<string> filePaths, CancellationToken ct)
    {
        StatusMessage = Resources.SeatSets_Processing;
        var result = await SeatSetsImportHelper.ImportAsync(
            filePaths[0], _serviceProvider, _dialog, _logger, ct);
        StatusMessage = "";
        return result;
    }

    [RelayCommand]
    private void OpenDataDirectory()
    {
        var path = string.IsNullOrWhiteSpace(DataDirectory)
            ? AppEnvironment.DefaultDataDirectory
            : DataDirectory;

        try
        {
#if !BROWSER
            if (Directory.Exists(path))
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            else
#endif
                _ = _dialog.ShowWarningAsync(Resources.Settings_DirNotFound,
                    string.Format(Resources.Settings_DirNotFoundFormat, path));
        }
        catch (Exception ex)
        {
            _ = _dialog.ShowErrorAsync(Resources.Settings_OpenDirFailed, ex.Message);
        }
    }

    // ---- 存储：数据统计与删除 ----

    /// <summary>拉取名单 / 会场 / 历史快照条数（失败只影响这一行文案，不阻断页面进入）。</summary>
    private async Task RefreshDataStatisticsAsync(CancellationToken ct)
    {
        try
        {
            var stats = await _facade.GetDataStatisticsAsync(ct);
            RosterCount = stats.RosterCount;
            VenueCount = stats.VenueCount;
            SnapshotCount = stats.SnapshotCount;
            StatisticsState = DataStatisticsState.Loaded;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            StatisticsState = DataStatisticsState.Failed;
            _logger?.LogWarning(ex, "读取数据统计失败");
        }
    }

    /// <summary>
    /// 删除数据：先用类别选择对话框让用户勾选要删的范围（名单 / 会场 / 历史快照），
    /// 再执行删除、刷新统计，并让各页列表缓存失效（同 .seatsets 导入后的刷新路径）。
    /// </summary>
    [RelayCommand]
    private async Task DeleteDataAsync(CancellationToken ct)
    {
        try
        {
            var selection = await _dialog.ShowDeleteDataSelectionAsync(ct);
            if (selection is null || !selection.HasSelection)
                return;

            StatusMessage = Resources.Settings_Deleting;
            var result = await _facade.DeleteDataAsync(selection, ct);
            await RefreshDataStatisticsAsync(ct);

            var message = string.Format(Resources.Settings_DeleteDataDoneFmt,
                result.Rosters, result.Venues, result.Snapshots);
            // 应用设置被删时单独说明：它会让主题/语言立即回默认，且下次启动重新走首次设置引导
            if (result.AppSettings)
                message += "\n" + Resources.Settings_DeleteDataAppSettingsReset;
            StatusMessage = message;
            _logger?.LogInformation("已删除数据：{Rosters} 个名单、{Venues} 个会场、{Snapshots} 条快照、应用设置 {AppSettings}",
                result.Rosters, result.Venues, result.Snapshots, result.AppSettings ? "已删除" : "保留");

            await _dialog.ShowInfoAsync(Resources.Settings_DeleteData, message);

            // 会场/名单/快照可能正被其他页面持有，统一失效各页列表缓存（与导入后的刷新一致），
            // 但留在设置页——用户还要看刷新后的统计
            await App.RefreshAfterImportAsync(_serviceProvider, navigateToWorkbench: false);

            // 应用设置文件已删：把本页字段同步回默认值（主题/语言已由上面的刷新应用过，
            // 不同步的话表单一栏会停留在旧值）
            if (result.AppSettings)
                _loaded = await LoadAsync(CancellationToken.None);
        }
        catch (Exception ex) when (ex is TaskCanceledException or OperationCanceledException)
        {
            // 取消也可能发生在已删掉一部分之后：统计要在 finally 里对齐真实剩余量
            _logger?.LogDebug(ex, "删除数据已取消");
        }
        catch (Exception ex)
        {
            StatusMessage = Resources.Settings_DeleteDataFailed;
            _logger?.LogError(ex, "删除数据失败");
            await _dialog.ShowErrorAsync(Resources.Settings_DeleteData, Resources.Settings_DeleteDataPartialFailed);
        }
        finally
        {
            // 成功 / 失败 / 取消都刷新：删除是逐条循环，中途停下时前面的已经删掉了
            await RefreshDataStatisticsAsync(CancellationToken.None);
        }
    }

    // ---- 更新命令 ----

    [RelayCommand]
    private async Task CheckForUpdateAsync()
    {
        if (IsCheckingUpdate)
            return;

        try
        {
            IsCheckingUpdate = true;
            IsUpdateAvailable = false;
            UpdateStatusMessage = Resources.Settings_UpdateChecking;

            var result = await _updateService.CheckForUpdatesAsync();

            if (result.ServiceStatus == UpdateServiceStatus.NotInstalled)
            {
                UpdateStatusMessage = Resources.Settings_UpdateNotInstalled;
                return;
            }

            if (result.ServiceStatus == UpdateServiceStatus.Unavailable)
            {
                UpdateStatusMessage = Resources.Settings_UpdateFailed;
                await ShowGitHubFallbackDialogAsync();
                return;
            }

            if (result.HasUpdate)
            {
                IsUpdateAvailable = true;
                UpdateVersionText = result.NewVersion;
                UpdateStatusMessage = string.Format(Resources.Settings_UpdateAvailable, result.NewVersion ?? "");

                // 弹出 release notes 对话框，让用户决定是否下载更新
                await ShowUpdateDialogAsync(result.NewVersion!);
            }
            else
            {
                UpdateStatusMessage = Resources.Settings_UpdateLatest;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "更新检查失败");
            UpdateStatusMessage = Resources.Settings_UpdateFailed;
        }
        finally
        {
            IsCheckingUpdate = false;
        }
    }

    /// <summary>
    /// 弹出发布说明对话框，让用户决定是否下载/安装更新。
    /// </summary>
    private async Task ShowUpdateDialogAsync(string newVersion)
    {
        try
        {
            if (AvaloniaApplication.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
                return;
            if (desktop.MainWindow is not { } mainWindow)
                return;

            var dialog = await Views.UpdateDialogWindow.CreateAsync(
                _serviceProvider, newVersion, allowDownload: true);

            DialogSizing.ClampToOwner(dialog, mainWindow);
            await dialog.ShowDialog<bool>(mainWindow);

            if (dialog.Confirmed)
            {
                _updateService.ApplyUpdatesAndRestart();
            }
            else if (dialog.Downloaded)
            {
                // 下载完成但用户选了"稍后再说"——刷新待重启状态
                RefreshPendingUpdateState();
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "发布说明对话框异常");
        }
    }

    /// <summary>
    /// 更新源不可达时弹窗，询问是否前往 GitHub Releases 页面手动下载。
    /// </summary>
    private async Task ShowGitHubFallbackDialogAsync()
    {
        try
        {
            var goToGitHub = await _dialog.ShowConfirmAsync(
                Resources.Update_CheckFailed,
                Resources.Update_GoToGitHub);
            if (!goToGitHub) return;

            var url = _updateService.GetGitHubReleasesUrl(VersionInfo.Version);
            _urlOpener.OpenUrl(url);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "GitHub 兜底对话框异常");
        }
    }

    /// <summary>
    /// 检查是否有已下载但尚未应用的更新。
    /// 在页面加载时调用，避免用户下载后关闭应用再打开时丢失待应用状态。
    /// </summary>
    private void RefreshPendingUpdateState()
    {
        HasPendingUpdate = _updateService.UpdatePendingRestart;
        if (HasPendingUpdate)
        {
            UpdateStatusMessage = Resources.Settings_UpdatePendingRestart;
            IsUpdateAvailable = true;
        }
    }

    [RelayCommand]
    private async Task DownloadAndApplyUpdateAsync()
    {
        if (IsDownloading)
            return;

        try
        {
            IsDownloading = true;
            UpdateDownloadProgress = 0;

            var progress = new Progress<int>(p =>
            {
                UpdateDownloadProgress = p;
                UpdateStatusMessage = string.Format(Resources.Settings_UpdateDownloading, p);
            });

            await _updateService.DownloadUpdatesAsync(progress);

            UpdateDownloadProgress = 100;
            UpdateStatusMessage = Resources.Settings_UpdateApply;

            // 下载完成后确认重启——避免丢失未保存的工作
            var restart = await _dialog.ShowConfirmAsync(
                Resources.Settings_UpdateApply,
                Resources.Settings_UpdateRestartConfirm);
            if (!restart) return;

            // 应用更新并重启
            _updateService.ApplyUpdatesAndRestart();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "更新下载失败");
            UpdateStatusMessage = Resources.Settings_UpdateFailed;
        }
        finally
        {
            IsDownloading = false;
        }
    }

    /// <summary>
    /// 应用已下载的更新并重启（无需重新下载）。
    /// </summary>
    [RelayCommand]
    private async Task ApplyPendingUpdateAndRestartAsync()
    {
        if (!_updateService.UpdatePendingRestart)
            return;

        var restart = await _dialog.ShowConfirmAsync(
            Resources.Settings_UpdateApply,
            Resources.Settings_UpdateRestartConfirm);
        if (!restart) return;

        _updateService.ApplyUpdatesAndRestart();
    }
}

public sealed record LanguageOption
{
    private readonly Func<string> _displayNameProvider;

    public string Code { get; }
    public string DisplayName => _displayNameProvider();

    public LanguageOption(string code, Func<string> displayNameProvider)
    {
        Code = code;
        _displayNameProvider = displayNameProvider;
    }

    public override string ToString() => DisplayName;

    public bool Equals(LanguageOption? other) => other is not null && Code == other.Code;
    public override int GetHashCode() => Code.GetHashCode();
}
