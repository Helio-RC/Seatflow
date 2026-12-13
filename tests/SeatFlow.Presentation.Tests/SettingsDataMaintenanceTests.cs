using Avalonia.Controls;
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

    /// <summary>用现成的 facade / dialog 替身装配 VM（provider 只喂缓存失效路径需要的最小服务）。</summary>
    private static (SettingsViewModel Vm, IApplicationFacade Facade, IDialogService Dialog) CreateVmWithFacade(
        IApplicationFacade facade, IDialogService? dialog = null)
    {
        var provider = Substitute.For<IServiceProvider>();
        provider.GetService(typeof(IApplicationFacade)).Returns(facade);
        provider.GetService(typeof(INavigationService)).Returns(Substitute.For<INavigationService>());
        provider.GetService(typeof(ILogger<AvaloniaApp>)).Returns(Substitute.For<ILogger<AvaloniaApp>>());

        var dialogService = dialog ?? Substitute.For<IDialogService>();
        var vm = new SettingsViewModel(
            facade,
            dialogService,
            Substitute.For<IOobeService>(),
            Substitute.For<IFileService>(),
            Substitute.For<ITelemetryService>(),
            Substitute.For<IUpdateService>(),
            Substitute.For<IUrlOpener>(),
            provider,
            new KeyboardShortcutHandler(),
            new DialogGate(),
            new ShellLayoutService());

        return (vm, facade, dialogService);
    }

    [AvaloniaFact]
    public async Task 进入设置页_显示名单与会场与快照条数()
    {
        var (vm, _, _) = CreateVm(new DataStatistics(3, 2, 41));

        await vm.OnEnterAsync(CancellationToken.None);

        vm.StatisticsState.Should().Be(DataStatisticsState.Loaded, "统计应已取到");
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
    public async Task 删除应用配置_额外提示重置且表单同步回默认值()
    {
        var facade = Substitute.For<IApplicationFacade>();
        // 首次进入读到的设置是深色主题，删除后（文件已删）读到默认设置
        var firstLoad = true;
        facade.LoadAppSettingsAsync(Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                var settings = firstLoad
                    ? new AppSettings { Theme = ThemeMode.Dark, MaxSnapshotsPerVenue = 77 }
                    : new AppSettings();
                firstLoad = false;
                return Task.FromResult(settings);
            });
        facade.GetDataStatisticsAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new DataStatistics(1, 1, 1)), Task.FromResult(new DataStatistics(0, 0, 1)));
        facade.DeleteDataAsync(Arg.Any<DataDeletionSelection>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new DataDeletionResult(1, 1, 0, AppSettings: true)));

        var dialog = Substitute.For<IDialogService>();
        dialog.ShowDeleteDataSelectionAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<DataDeletionSelection?>(DataDeletionSelection.All));

        var (vm, _, _) = CreateVmWithFacade(facade, dialog);
        await vm.OnEnterAsync(CancellationToken.None);
        vm.Theme.Should().Be(ThemeMode.Dark, "前置：进入时读到的是深色主题");
        vm.MaxSnapshotsPerVenue.Should().Be(77);

        await vm.DeleteDataCommand.ExecuteAsync(null);

        await facade.Received(1).DeleteDataAsync(
            Arg.Any<DataDeletionSelection>(), Arg.Any<CancellationToken>());
        await dialog.Received(1).ShowInfoAsync(
            Resources.Settings_DeleteData,
            Arg.Is<string>(m => m.Contains(Resources.Settings_DeleteDataAppSettingsReset)));

        vm.Theme.Should().Be(new AppSettings().Theme, "应用设置删除后表单要同步回默认值");
        vm.MaxSnapshotsPerVenue.Should().Be(new AppSettings().MaxSnapshotsPerVenue);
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

    [AvaloniaFact]
    public async Task 统计读取失败_显示不可用而不是一直加载中()
    {
        var facade = Substitute.For<IApplicationFacade>();
        facade.LoadAppSettingsAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(new AppSettings()));
        facade.GetDataStatisticsAsync(Arg.Any<CancellationToken>())
            .Returns<Task<DataStatistics>>(_ => throw new InvalidOperationException("boom"));

        var (vm, _, _) = CreateVmWithFacade(facade);
        await vm.OnEnterAsync(CancellationToken.None);

        vm.StatisticsState.Should().Be(DataStatisticsState.Failed);
        vm.StatisticsText.Should().Be(Resources.Settings_DataStatsUnavailable);
        vm.CanDeleteData.Should().BeTrue("读不到统计不等于没有数据，删除入口保持可用");
    }

    [AvaloniaFact]
    public async Task 删除中途失败_仍刷新统计并提示可能已部分删除()
    {
        var facade = Substitute.For<IApplicationFacade>();
        facade.LoadAppSettingsAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(new AppSettings()));

        var currentStats = new DataStatistics(3, 2, 41);
        facade.GetDataStatisticsAsync(Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(currentStats));
        facade.DeleteDataAsync(Arg.Any<DataDeletionSelection>(), Arg.Any<CancellationToken>())
            .Returns<Task<DataDeletionResult>>(_ =>
            {
                // 快照已经删掉一半后失败
                currentStats = new DataStatistics(3, 2, 20);
                throw new IOException("disk");
            });

        var dialog = Substitute.For<IDialogService>();
        dialog.ShowDeleteDataSelectionAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<DataDeletionSelection?>(DataDeletionSelection.All));

        var (vm, _, _) = CreateVmWithFacade(facade, dialog);
        await vm.DeleteDataCommand.ExecuteAsync(null);

        vm.StatisticsText.Should().Be(string.Format(Resources.Settings_DataStatsFmt, 3, 2, 20),
            "失败路径也要把统计刷到真实剩余量");
        vm.StatusMessage.Should().Be(Resources.Settings_DeleteDataFailed);
        await dialog.Received(1).ShowErrorAsync(
            Resources.Settings_DeleteData, Resources.Settings_DeleteDataPartialFailed);
    }

    /// <summary>
    /// 删除数据后复用「数据变更刷新」但不跳回工作台（导入才跳），避免把用户从设置页踢走。
    /// </summary>
    [AvaloniaFact]
    public async Task 数据变更刷新_删除场景不导航_导入场景导航()
    {
        IApplicationFacade BuildFacade()
        {
            var facade = Substitute.For<IApplicationFacade>();
            facade.LoadAppSettingsAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(new AppSettings()));
            return facade;
        }

        var keepPageFacade = BuildFacade();
        var keepPageNav = Substitute.For<INavigationService>();
        var keepPageProvider = Substitute.For<IServiceProvider>();
        keepPageProvider.GetService(typeof(IApplicationFacade)).Returns(keepPageFacade);
        keepPageProvider.GetService(typeof(INavigationService)).Returns(keepPageNav);

        await AvaloniaApp.RefreshAfterImportAsync(keepPageProvider, navigateToWorkbench: false);
        keepPageNav.DidNotReceive().NavigateTo(Arg.Any<PageKey>());

        var navigateFacade = BuildFacade();
        var navigateNav = Substitute.For<INavigationService>();
        var navigateProvider = Substitute.For<IServiceProvider>();
        navigateProvider.GetService(typeof(IApplicationFacade)).Returns(navigateFacade);
        navigateProvider.GetService(typeof(INavigationService)).Returns(navigateNav);

        await AvaloniaApp.RefreshAfterImportAsync(navigateProvider);
        navigateNav.Received(1).NavigateTo(PageKey.SeatingArrangement);
    }

    /// <summary>
    /// 删除模式的确认按钮：不能是默认按钮（否则对话框一打开按 Enter 就不可恢复地删掉全部数据），
    /// 且没有任何勾选时禁用。
    /// </summary>
    [AvaloniaFact]
    public void 删除对话框_确认按钮不是默认按钮_且未勾选时禁用()
    {
        var deleteVm = new SeatSetsSelectionViewModel { IsDelete = true };
        var deleteContent = new SeatSetsSelectionContent { DataContext = deleteVm };
        var deleteWindow = new Window { Width = 440, Height = 400, Content = deleteContent };
        deleteWindow.Show();
        deleteWindow.UpdateLayout();

        var confirm = deleteContent.FindControl<Button>("ConfirmButton")!;
        confirm.IsDefault.Should().BeFalse("删除模式不能有默认按钮，避免 Enter 误删");
        confirm.IsEnabled.Should().BeTrue("默认三类全选");

        // 默认是「三类业务数据勾选、应用设置不勾选」，点一次全选会补上应用设置，
        // 再点一次才清空——这里循环到「一个都没选」的状态
        while (deleteVm.IsAnySelected)
            deleteVm.ToggleAllCommand.Execute(null);
        deleteWindow.UpdateLayout();
        confirm.IsEnabled.Should().BeFalse("没有勾选任何类别时不能确认");

        deleteWindow.Close();

        // 导出模式保持原样（默认按钮 + 恒可用）
        var exportVm = new SeatSetsSelectionViewModel { IsExport = true };
        var exportContent = new SeatSetsSelectionContent { DataContext = exportVm };
        var exportWindow = new Window { Width = 440, Height = 400, Content = exportContent };
        exportWindow.Show();
        exportWindow.UpdateLayout();

        var exportConfirm = exportContent.FindControl<Button>("ConfirmButton")!;
        exportConfirm.IsDefault.Should().BeTrue("导出对话框仍以「确定」为默认按钮");
        exportConfirm.IsEnabled.Should().BeTrue();

        exportWindow.Close();
    }

    /// <summary>删除模式的对话框：只暴露三类业务数据，不与导出/导入的默认勾选混淆。</summary>
    [AvaloniaFact]
    public void 删除选择对话框_默认只勾选三类业务数据()
    {
        var vm = new SeatSetsSelectionViewModel { IsDelete = true };

        vm.Title.Should().Be(Resources.Settings_DeleteDataTitle);
        vm.ConfirmText.Should().Be(Resources.Settings_DeleteDataConfirm);
        vm.ShowDeleteWarning.Should().BeTrue();
        vm.ShowStrategyConfigCategory.Should().BeFalse("策略配置不参与删除");
        vm.IncludeAppSettings.Should().BeFalse("应用设置默认不勾选（删它会重置主题/语言并重新走首次引导）");
        vm.ToDeletionSelection().Should().Be(DataDeletionSelection.BusinessDataOnly);
        vm.IsAllSelected.Should().BeFalse("应用设置没勾选，不算全选");

        // 全选包含应用设置；取消全选清空全部四个可见类别
        vm.ToggleAllCommand.Execute(null);
        vm.ToDeletionSelection().Should().Be(DataDeletionSelection.All);
        vm.IncludeStrategyConfig.Should().BeFalse("策略配置在删除模式下始终不参与");

        vm.ToggleAllCommand.Execute(null);
        vm.ToDeletionSelection().Should().Be(new DataDeletionSelection(false, false, false, false));
    }

    /// <summary>导出/导入模式不受删除模式改造影响：仍显示五个类别、确认按钮为「确定」。</summary>
    [AvaloniaFact]
    public void 导出导入选择对话框_行为保持原样()
    {
        var export = new SeatSetsSelectionViewModel { IsExport = true };
        export.ShowStrategyConfigCategory.Should().BeTrue();
        export.ShowDeleteWarning.Should().BeFalse();
        export.ConfirmText.Should().Be(Resources.Common_OK);
        export.Title.Should().Be(Resources.SeatSets_ExportTitle);

        var import = new SeatSetsSelectionViewModel { IsExport = false };
        import.Title.Should().Be(Resources.SeatSets_ImportTitle);
    }
}
