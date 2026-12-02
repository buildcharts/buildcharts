using AutoFixture;
using BuildCharts.Tool.Configuration;
using BuildCharts.Tool.Configuration.Models;
using BuildCharts.Tool.Generate;

namespace BuildCharts.Tests.Generate;

[TestClass]
public sealed class TargetDependencyGeneratorTests : TestBase
{
    private BuildConfig _config;
    private ChartConfig _charts;
    private DockerHclGenerator Sut => Fixture.Freeze<DockerHclGenerator>();

    [TestInitialize]
    public void TestInitialize()
    {
        _config = ConfigurationManager.Deserializer.Deserialize<BuildConfig>("""
            targets:
              backend/App.sln: build
              frontend/package.json: build
              backend/tests:
                type: test
                depends_on: { build: backend/App.sln }
              frontend/tests:
                type: test
                depends_on: { build: frontend/package.json }
                with:
                  contexts: { assets: ./assets }
              app:
                type: docker
                depends_on: { build: backend/tests, assets: frontend/tests }
            """);
        _charts = new ChartConfig { Dependencies = [] };
    }

    [TestMethod]
    public async Task GenerateAsync_ShouldEmitDistinctItemContexts()
    {
        var result = await Sut.GenerateAsync(_config, _charts, false);

        var hcl = result.ToString();
        StringAssert.Contains(hcl, "build = \"target:build__backend-app-sln\"");
        StringAssert.Contains(hcl, "build = \"target:build__frontend-package-json\"");
        StringAssert.Contains(hcl, "build = \"target:test__backend-tests\"");
        StringAssert.Contains(hcl, "assets = \"target:test__frontend-tests\"");
        StringAssert.Contains(hcl, "contexts = item.contexts");
        Assert.IsFalse(hcl.Contains("assets = \"\"", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task GenerateAsync_ShouldKeepNamesAcrossRepeatedCalls()
    {
        var first = await Sut.GenerateAsync(_config, _charts, false);

        var result = await Sut.GenerateAsync(_config, _charts, false);

        Assert.AreEqual(first.ToString(), result.ToString());
    }

    [TestMethod]
    public async Task GenerateAsync_ShouldOverrideTypeContext()
    {
        _config.Types["test"] = new TypeMatrixDefinition { Contexts = new() { ["assets"] = "./default-assets" } };

        var result = await Sut.GenerateAsync(_config, _charts, false);

        StringAssert.Contains(result.ToString(), "assets = \"./default-assets\"");
        StringAssert.Contains(result.ToString(), "assets = \"./assets\"");
    }

    [TestMethod]
    public async Task GenerateAsync_ShouldSupportReusedDefinitions()
    {
        var definition = new TargetDefinition { Type = "lint" };
        _config.Targets = new() { ["backend"] = [definition], ["frontend"] = [definition] };

        var result = await Sut.GenerateAsync(_config, _charts, false);

        StringAssert.Contains(result.ToString(), "name = \"lint__backend\"");
        StringAssert.Contains(result.ToString(), "name = \"lint__frontend\"");
    }

    [TestMethod]
    public async Task GenerateAsync_ShouldUseLocalContextWithoutBuildTargets()
    {
        _config = ConfigurationManager.Deserializer.Deserialize<BuildConfig>("targets: { package.json: lint }");

        var result = await Sut.GenerateAsync(_config, _charts, false);

        StringAssert.Contains(result.ToString(), "context = \".\"");
        Assert.IsFalse(result.ToString().Contains("target:build", StringComparison.Ordinal));
    }
}
