using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SeatFlow.Core.Models;
using SeatFlow.Presentation.Avalonia.Lang;
using SeatFlow.Presentation.Avalonia.Services;

namespace SeatFlow.Presentation.Avalonia.ViewModels;

/// <summary>
/// .seatsets 数据包导出/导入选择对话框的 ViewModel（也用于设置页「删除数据」的范围选择）。
/// 包含五个数据类别的复选框和一个全选/取消全选命令。
/// 区分导出（IsExport=true）/ 导入（IsExport=false）/ 删除（IsDelete=true）三种模式：
/// 删除模式隐藏「策略配置」，保留「应用设置」但默认不勾选（删配置会重置主题/语言，
/// 下次启动重新走首次设置引导），并换成删除标题、警示语与「删除所选」确认按钮。
/// </summary>
public partial class SeatSetsSelectionViewModel : ViewModelBase
{
    /// <summary>选择对话框：不使用对话框服务，默认注入空对象。</summary>
    public SeatSetsSelectionViewModel(IDialogService? dialog = null) : base(dialog ?? NullDialogService.Instance) { }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAllSelected))]
    [NotifyPropertyChangedFor(nameof(IsAnySelected))]
    public partial bool IncludeAppSettings { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAllSelected))]
    [NotifyPropertyChangedFor(nameof(IsAnySelected))]
    public partial bool IncludeVenues { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAllSelected))]
    [NotifyPropertyChangedFor(nameof(IsAnySelected))]
    public partial bool IncludeRosters { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAllSelected))]
    [NotifyPropertyChangedFor(nameof(IsAnySelected))]
    public partial bool IncludeSnapshots { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAllSelected))]
    [NotifyPropertyChangedFor(nameof(IsAnySelected))]
    public partial bool IncludeStrategyConfig { get; set; } = true;

    /// <summary>是否为导出模式（false 表示导入模式）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title))]
    public partial bool IsExport { get; set; } = true;

    /// <summary>是否为删除模式（设置页「删除数据」）：只保留名单 / 会场 / 快照三类。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title))]
    [NotifyPropertyChangedFor(nameof(ConfirmText))]
    [NotifyPropertyChangedFor(nameof(ShowStrategyConfigCategory))]
    [NotifyPropertyChangedFor(nameof(ShowDeleteWarning))]
    [NotifyPropertyChangedFor(nameof(IsAllSelected))]
    [NotifyPropertyChangedFor(nameof(IsAnySelected))]
    public partial bool IsDelete { get; set; }

    /// <summary>对话框标题。删除优先：IsDelete 与 IsExport 同时为 true 时按删除处理。</summary>
    public string Title => IsDelete
        ? Resources.Settings_DeleteDataTitle
        : IsExport
            ? Resources.SeatSets_ExportTitle
            : Resources.SeatSets_ImportTitle;

    /// <summary>确认按钮文案：删除模式明确写「删除所选」，其余为「确定」。</summary>
    public string ConfirmText => IsDelete ? Resources.Settings_DeleteDataConfirm : Resources.Common_OK;

    /// <summary>是否显示「策略配置」类别（删除模式不显示：删它会让运行期策略实例与磁盘配置不一致）。</summary>
    public bool ShowStrategyConfigCategory => !IsDelete;

    /// <summary>是否显示「删除后无法恢复」警示（仅删除模式）。</summary>
    public bool ShowDeleteWarning => IsDelete;

    /// <summary>全选/取消全选按钮文本。</summary>
    [ObservableProperty]
    public partial string ToggleAllText { get; set; } = Resources.SeatSets_DeselectAll;

    /// <summary>是否所有（当前模式可见的）类别都已选中。</summary>
    public bool IsAllSelected => IsDelete
        ? IncludeAppSettings && IncludeRosters && IncludeVenues && IncludeSnapshots
        : IncludeAppSettings && IncludeVenues && IncludeRosters
          && IncludeSnapshots && IncludeStrategyConfig;

    /// <summary>是否有任何（当前模式可见的）类别被选中。</summary>
    public bool IsAnySelected => IsDelete
        ? IncludeAppSettings || IncludeRosters || IncludeVenues || IncludeSnapshots
        : IncludeAppSettings || IncludeVenues || IncludeRosters
          || IncludeSnapshots || IncludeStrategyConfig;

    /// <summary>
    /// 根据可用类别更新复选框状态。用于导入模式下预填。
    /// </summary>
    public void SetAvailableCategories(
        bool appSettings, bool venues, bool rosters,
        bool snapshots, bool strategyConfig)
    {
        IncludeAppSettings = appSettings;
        IncludeVenues = venues;
        IncludeRosters = rosters;
        IncludeSnapshots = snapshots;
        IncludeStrategyConfig = strategyConfig;
        UpdateToggleAllText();
    }

    /// <summary>构建删除范围（仅删除模式下使用）。</summary>
    public DataDeletionSelection ToDeletionSelection()
        => new(IncludeRosters, IncludeVenues, IncludeSnapshots, IncludeAppSettings);

    /// <summary>
    /// 构建用户选择的数据类别对象。
    /// </summary>
    public Core.Models.SeatSets.SeatSetsExportSelection ToSelection() => new()
    {
        IncludeAppSettings = IncludeAppSettings,
        IncludeVenues = IncludeVenues,
        IncludeRosters = IncludeRosters,
        IncludeSnapshots = IncludeSnapshots,
        IncludeStrategyConfig = IncludeStrategyConfig
    };

    [RelayCommand]
    private void ToggleAll()
    {
        bool all = IsAllSelected;
        if (IsDelete)
        {
            IncludeAppSettings = !all;
            IncludeVenues = !all;
            IncludeRosters = !all;
            IncludeSnapshots = !all;
        }
        else
        {
            IncludeAppSettings = !all;
            IncludeVenues = !all;
            IncludeRosters = !all;
            IncludeSnapshots = !all;
            IncludeStrategyConfig = !all;
        }

        UpdateToggleAllText();
    }

    partial void OnIncludeAppSettingsChanged(bool value) => UpdateToggleAllText();
    partial void OnIncludeVenuesChanged(bool value) => UpdateToggleAllText();
    partial void OnIncludeRostersChanged(bool value) => UpdateToggleAllText();
    partial void OnIncludeSnapshotsChanged(bool value) => UpdateToggleAllText();
    partial void OnIncludeStrategyConfigChanged(bool value) => UpdateToggleAllText();

    /// <summary>
    /// 进入删除模式时的默认勾选：三类业务数据全选，应用设置与策略配置清空
    /// （沿用导出模式的默认值会让人误以为设置也会被删掉；应用设置需用户显式勾选）。
    /// </summary>
    partial void OnIsDeleteChanged(bool value)
    {
        if (!value) return;

        IncludeRosters = true;
        IncludeVenues = true;
        IncludeSnapshots = true;
        IncludeAppSettings = false;
        IncludeStrategyConfig = false;
        UpdateToggleAllText();
    }

    private void UpdateToggleAllText()
    {
        ToggleAllText = IsAllSelected
            ? Resources.SeatSets_DeselectAll
            : Resources.SeatSets_SelectAll;
    }
}
