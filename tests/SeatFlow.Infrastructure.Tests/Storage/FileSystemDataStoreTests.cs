using SeatFlow.Core.Storage;
using SeatFlow.Infrastructure.Storage;

namespace SeatFlow.Infrastructure.Tests.Storage;

/// <summary>
/// 桌面端文件存储：写入必须原子（先写临时文件再覆盖），避免磁盘满/中断留下半截 JSON。
/// </summary>
public class FileSystemDataStoreTests
{
    private static string CreateRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), $"seatflow-store-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        return root;
    }

    [Fact]
    public async Task WriteTextAsync_ReplacesContentAtomicallyAndLeavesNoResidue()
    {
        var root = CreateRoot();
        try
        {
            ILocalDataStore store = new FileSystemDataStore(root);
            await store.WriteTextAsync("Venues/v1.venue.json", "{}", TestContext.Current.CancellationToken);
            await store.WriteTextAsync("Venues/v1.venue.json", "{\"a\":1}", TestContext.Current.CancellationToken);

            (await store.ReadTextAsync("Venues/v1.venue.json", TestContext.Current.CancellationToken))
                .Should().Be("{\"a\":1}");
            Directory.GetFiles(Path.Combine(root, "Venues"), "*.tmp-*").Should().BeEmpty();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task WriteTextAsync_FailureKeepsPreviousContent()
    {
        var root = CreateRoot();
        try
        {
            ILocalDataStore store = new FileSystemDataStore(root);
            await store.WriteTextAsync("Rosters/d1.roster.json", "{\"ok\":true}", TestContext.Current.CancellationToken);

            // 目标路径换成目录 → 覆盖移动必然失败，原文件必须保持不变
            var target = Path.Combine(root, "Rosters", "d1.roster.json");
            var backup = target + ".bak";
            File.Move(target, backup);
            Directory.CreateDirectory(target);

            var act = async () => await store.WriteTextAsync("Rosters/d1.roster.json", "{\"ok\":false}");
            await act.Should().ThrowAsync<Exception>();

            File.Exists(backup).Should().BeTrue();
            (await File.ReadAllTextAsync(backup, TestContext.Current.CancellationToken)).Should().Be("{\"ok\":true}");
            Directory.GetFiles(Path.Combine(root, "Rosters"), "*.tmp-*").Should().BeEmpty();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
