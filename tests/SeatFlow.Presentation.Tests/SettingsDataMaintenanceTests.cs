using Avalonia.Headless.XUnit;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using SeatFlow.Application.Interfaces;
using SeatFlow.Core.Models;
using SeatFlow.Core.Telemetry;
using SeatFlow.Presentation.Avalonia.Behaviors;
using SeatFlow.Presentation.Avalonia.Lang;
using SeatFlow.Presentation.Avalonia.Services;
using SeatFlow.Presentation.Avalonia.ViewModels;
using SeatFlow.Presentation.Avalonia.Views;
using AvaloniaApp = SeatFlow.Presentation.Avalonia.App;

namespace SeatFlow.Presentation.Tests;

/// <summary>
/// 设置页「存储」板块：数据统计（名单 / 会场 / 历史快照条数）与「删除数据」流程。
/// 删除范围由对话框让用户勾选，取消不产生任何删除。
/// </summary>
public class SettingsDataMaintenanceTests
{
    private static (SettingsViewModel Vm, IApplicationFacade Facade, IDialogService Dialog) CreateVm(
        DataStatistics stats,
        DataStatistics? statsAfterDelete = null,
        DataDeletionSelection? selection = null,
        DataDeletionResult? deleteResult = null)
    {
        var facade = Substitute.For<IApplicationFacade>();
        facade.LoadAppSettingsAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new AppSettings()));

        // 删除会改变统计：用当前值模拟「删除前 / 删除后」两次读取
        var currentStats = stats;
        facade.GetDataStatisticsAsync(Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(currentStats));

        var dialog = Substitute.For<IDialogService>();
        dialog.ShowDeleteDataSelectionAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(selection));

        if (selection is not null)
        {
            facade.DeleteDataAsync(Arg.Any<DataDeletionSelection>(), Arg.Any<CancellationToken>())
                .Returns(_ =>
                {
                    if (statsAfterDelete is { } after) currentStats = after;
                    return Task.FromResult(deleteResult ?? new DataDeletionResult(0, 0, 0));
                });
        }

        // 删除后走 App.RefreshAfterImportAsync 失效各页缓存：这里给出它需要的最小服务
        var provider = Substitute.For<IServiceProvider>();
        provider.GetService(typeof(IApplicationFacade)).Returns(facade);
        provider.GetService(typeof(INavigationService)).Returns(Substitute.For<INavigationService>());
        provider.GetService(typeof(ILogger<AvaloniaApp>)).Returns(Substitute.For<ILogger<AvaloniaApp>>());

        var vm = new SettingsViewModel(
            facade,
            dialog,
            Substitute.For<IOobeService>(),
            Substitute.For<IFileService>(),
            Substitute.For<ITelemetryService>(),
            Substitute.For<IUpdateService>(),
            Substitute.For<IUrlOpener>(),
            provider,
            new KeyboardShortcutHandler(),
            new DialogGate(),
            new ShellLayoutService());

        return (vm, facade, dialog);
    }

    [AvaloniaFact]
    public async Task 进入设置页_显示名单与会场与快照条数()
    {
        var (vm, _, _) = CreateVm(new DataStatistics(3, 2, 41));

        await vm.OnEnterAsync(CancellationToken.None);

        vm.StatisticsLoaded.Should().BeTrue("统计应已取到");
        vm.StatisticsText.Should().Be(string.Format(Resources.Settings_DataStatsFmt, 3, 2, 41));
    }

    [AvaloniaFact]
    public async Task 删除数据按钮_无数据时禁用()
    {
        var (empty, _, _) = CreateVm(new DataStatistics(0, 0, 0));
        await empty.OnEnterAsync(CancellationToken.None);
        empty.CanDeleteData.Should().BeFalse("三类都没有时删除按钮禁用，避免弹空对话框");

        var (hasData, _, _) = CreateVm(new DataStatistics(1, 0, 0));
        await hasData.OnEnterAsync(CancellationToken.None);
        hasData.CanDeleteData.Should().BeTrue("只要还有可删数据就可用");
    }

    [AvaloniaFact]
    public async Task 删除数据_按选择调用删除并刷新统计()
    {
        var selection = new DataDeletionSelection(Rosters: true, Venues: true, Snapshots: false);
        var (vm, facade, dialog) = CreateVm(
            new DataStatistics(3, 2, 41),
            statsAfterDelete: new DataStatistics(0, 0, 41),
            selection: selection,
            deleteResult: new DataDeletionResult(3, 2, 0));

        await vm.DeleteDataCommand.ExecuteAsync(null);

        await facade.Received(1).DeleteDataAsync(selection, Arg.Any<CancellationToken>());
        vm.StatisticsText.Should().Be(string.Format(Resources.Settings_DataStatsFmt, 0, 0, 41),
            "删除后应重新统计");
        vm.StatusMessage.Should().Be(string.Format(Resources.Settings_DeleteDataDoneFmt, 3, 2, 0));

        await dialog.Received(1).ShowInfoAsync(
            Resources.Settings_DeleteData,
            string.Format(Resources.Settings_DeleteDataDoneFmt, 3, 2, 0));
    }

    [AvaloniaFact]
    public async Task 删除数据_取消选择时不做任何删除()
    {
        var (vm, facade, dialog) = CreateVm(new DataStatistics(1, 1, 1), selection: null);

        await vm.DeleteDataCommand.ExecuteAsync(null);

        await facade.DidNotReceive().DeleteDataAsync(
            Arg.Any<DataDeletionSelection>(), Arg.Any<CancellationToken>());
        await dialog.DidNotReceive().ShowInfoAsync(Arg.Any<string>(), Arg.Any<string>());
    }

    /// <summary>删除模式的对话框：只暴露三类业务数据，不与导出/导入的默认勾选混淆。</summary>
    [AvaloniaFact]
    public void 删除选择对话框_默认只勾选三类业务数据()
    {
        var vm = new SeatSetsSelectionViewModel { IsDelete = true };

        vm.Title.Should().Be(Resources.Settings_DeleteDataTitle);
        vm.ConfirmText.Should().Be(Resources.Settings_DeleteDataConfirm);
        vm.ShowDeleteWarning.Should().BeTrue();
        vm.ShowExtraCategories.Should().BeFalse("应用设置与策略配置不在删除范围内");
        vm.ToDeletionSelection().Should().Be(new DataDeletionSelection(true, true, true));
        vm.IsAllSelected.Should().BeTrue("默认三类全选");

        // 全选/取消全选只作用于可见的三类，不碰隐藏项
        vm.ToggleAllCommand.Execute(null);
        vm.ToDeletionSelection().Should().Be(new DataDeletionSelection(false, false, false));
        vm.IncludeAppSettings.Should().BeFalse();
        vm.IncludeStrategyConfig.Should().BeFalse();

        vm.ToggleAllCommand.Execute(null);
        vm.ToDeletionSelection().Should().Be(new DataDeletionSelection(true, true, true));
    }

    /// <summary>导出/导入模式不受删除模式改造影响：仍显示五个类别、确认按钮为「确定」。</summary>
    [AvaloniaFact]
    public void 导出导入选择对话框_行为保持原样()
    {
        var export = new SeatSetsSelectionViewModel { IsExport = true };
        export.ShowExtraCategories.Should().BeTrue();
        export.ShowDeleteWarning.Should().BeFalse();
        export.ConfirmText.Should().Be(Resources.Common_OK);
        export.Title.Should().Be(Resources.SeatSets_ExportTitle);

        var import = new SeatSetsSelectionViewModel { IsExport = false };
        import.Title.Should().Be(Resources.SeatSets_ImportTitle);
    }
}
