using AutoFixture;
using BuildCharts.Tool.Chart;
using BuildCharts.Tool.Configuration.Models;
using BuildCharts.Tool.Oras;
using Microsoft.Extensions.Options;
using Moq;

namespace BuildCharts.Tests.Chart;

[TestClass]
public class ChartRangeManagerTests : TestBase
{
    private ChartConfig _config;
    private ChartLock _lock;
    private string _directory;
    private const string Digest = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private Mock<IOrasClient> OrasClientMock => Fixture.Freeze<Mock<IOrasClient>>();
    private ChartManager Sut => Fixture.Freeze<ChartManager>();

    [TestInitialize]
    public void TestInitialize()
    {
        _directory = Path.Combine(Path.GetTempPath(), "buildcharts-range-tests", Guid.NewGuid().ToString("N"));
        Fixture.Inject(Options.Create(new ChartOptions { CachePath = Path.Combine(_directory, "cache") }));
        _config = new ChartConfig { Dependencies = [new ChartDependency { Name = "example", Repository = "oci://registry.example.com/charts", Version = "8.0.*" }] };
        _lock = new ChartLock();
        OrasClientMock.Setup(x => x.ListTagsAsync(It.IsAny<ChartReference>(), It.IsAny<CancellationToken>())).ReturnsAsync(["8.0.9", "8.0.10", "9.0.0"]);
        OrasClientMock.Setup(x => x.GetManifestDigestAsync(It.IsAny<ChartReference>(), It.IsAny<CancellationToken>())).ReturnsAsync(Digest);
        OrasClientMock.Setup(x => x.Pull(It.IsAny<string>(), true, It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(Digest);
    }

    [TestCleanup]
    public void TestCleanup()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, true);
        }
    }

    [TestMethod]
    public void CalculateChartLockMismatches_ShouldAcceptResolvedRangeVersion()
    {
        SetLock("8.0.9");

        var result = ChartValidator.CalculateChartLockMismatches(_config, _lock);

        Assert.IsEmpty(result);
    }

    [TestMethod]
    public void CalculateChartLockMismatches_ShouldRejectChangedExactMetadata()
    {
        _config.Dependencies[0].Version = "8.0.9+two";
        SetLock("8.0.9+one");

        var result = ChartValidator.CalculateChartLockMismatches(_config, _lock);

        Assert.HasCount(1, result);
        StringAssert.Contains(result[0], "Version mismatch");
    }

    [TestMethod]
    public void CalculateChartLockMismatches_ShouldRejectOutsideRangeVersion()
    {
        SetLock("8.1.0");

        var result = ChartValidator.CalculateChartLockMismatches(_config, _lock);

        Assert.HasCount(1, result);
        StringAssert.Contains(result[0], "Version mismatch");
    }

    [TestMethod]
    public async Task UpdateAsync_ShouldKeepLockedVersion()
    {
        SetLock("8.0.9");

        await Sut.UpdateAsync(_config, _lock, _directory, updateChartLockFile: false);

        OrasClientMock.Verify(x => x.ListTagsAsync(It.IsAny<ChartReference>(), It.IsAny<CancellationToken>()), Times.Never);
        OrasClientMock.Verify(x => x.GetManifestDigestAsync(It.Is<ChartReference>(r => r.Tag == "8.0.9"), It.IsAny<CancellationToken>()), Times.Once);
        OrasClientMock.Verify(x => x.Pull($"registry.example.com/charts/example@{Digest}", true, _directory, It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
        Assert.AreEqual("8.0.9", _lock.Dependencies.Single().Version);
    }

    [TestMethod]
    public async Task UpdateAsync_ShouldLockHighestMatchingVersion()
    {
        await Sut.UpdateAsync(_config, _lock, _directory);

        var result = _lock.Dependencies.Single();
        Assert.AreEqual("8.0.10", result.Version);
        Assert.AreEqual(Digest, result.Digest);
        Assert.AreEqual("8.0.*", _config.Dependencies.Single().Version);
        OrasClientMock.Verify(x => x.GetManifestDigestAsync(It.Is<ChartReference>(r => r.Tag == result.Version), It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task UpdateAsync_ShouldRefreshRangeOnExplicitUpdate()
    {
        SetLock("8.0.9");

        await Sut.UpdateAsync(_config, _lock, _directory, useLockFile: false, updateChartLockFile: true);

        Assert.AreEqual("8.0.10", _lock.Dependencies.Single().Version);
        OrasClientMock.Verify(x => x.ListTagsAsync(It.IsAny<ChartReference>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task UpdateAsync_ShouldReportInvalidConstraintBeforeRegistryAccess()
    {
        _config.Dependencies[0].Version = "~broken";

        var result = await Assert.ThrowsAsync<ArgumentException>(() => Sut.UpdateAsync(_config, _lock, _directory));

        StringAssert.Contains(result.Message, "~broken");
        OrasClientMock.VerifyNoOtherCalls();
    }

    [TestMethod]
    public async Task UpdateAsync_ShouldReportNoMatchingVersion()
    {
        _config.Dependencies[0].Version = "10.*";

        var result = await Assert.ThrowsAsync<InvalidOperationException>(() => Sut.UpdateAsync(_config, _lock, _directory));

        StringAssert.Contains(result.Message, "10.*");
        OrasClientMock.Verify(x => x.GetManifestDigestAsync(It.IsAny<ChartReference>(), It.IsAny<CancellationToken>()), Times.Never);
        OrasClientMock.Verify(x => x.Pull(It.IsAny<string>(), true, It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task UpdateAsync_ShouldRetainExactMetadataVersion()
    {
        _config.Dependencies[0].Version = "8.0.9+build.2";
        SetLock("8.0.9+build.1");

        await Sut.UpdateAsync(_config, _lock, _directory);

        Assert.AreEqual("8.0.9+build.2", _lock.Dependencies.Single().Version);
        OrasClientMock.Verify(x => x.ListTagsAsync(It.IsAny<ChartReference>(), It.IsAny<CancellationToken>()), Times.Never);
        OrasClientMock.Verify(x => x.GetManifestDigestAsync(It.Is<ChartReference>(r => r.Tag == "8.0.9+build.2"), It.IsAny<CancellationToken>()), Times.Once);
    }

    private void SetLock(string version)
    {
        _lock.Dependencies = [new ChartLockDependency { Name = "example", Repository = "oci://registry.example.com/charts/example", Version = version, Digest = Digest }];
    }
}
