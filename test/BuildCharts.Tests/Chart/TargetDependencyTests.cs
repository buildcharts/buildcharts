using BuildCharts.Tool.Chart;
using BuildCharts.Tool.Configuration;
using BuildCharts.Tool.Configuration.Models;
using YamlDotNet.Core;

namespace BuildCharts.Tests.Chart;

[TestClass]
public sealed class TargetDependencyTests : TestBase
{
    private BuildConfig _config;

    [TestInitialize]
    public void TestInitialize()
    {
        _config = ConfigurationManager.Deserializer.Deserialize<BuildConfig>("""
            targets:
              backend/App.sln: build
              frontend/package.json: build
              backend/Api.csproj:
                type: docker
                depends_on:
                  build: backend/App.sln
                  assets: frontend/package.json
            """);
    }

    [TestMethod]
    [DataRow("object")]
    [DataRow("sequence")]
    [DataRow("type-array")]
    public void Deserialize_ShouldPreserveDependencies(string kind)
    {
        var entry = kind switch
        {
            "sequence" => "  app:\n    - type: docker\n      depends_on: { build: library }",
            "type-array" => "  app:\n    type: [docker, test]\n    depends_on: { build: library }",
            _ => "  app:\n    type: docker\n    depends_on: { build: library }",
        };

        var result = ConfigurationManager.Deserializer.Deserialize<BuildConfig>($"targets:\n{entry}");

        Assert.IsTrue(result.Targets["app"].All(target => target.DependsOn["build"] == "library"));
    }

    [TestMethod]
    [DataRow("{ build: { target: library } }")]
    [DataRow("{ build: [library] }")]
    [DataRow("{ ? [build, assets] : library }")]
    public void Deserialize_ShouldRejectStructuredDependencies(string dependencies)
    {
        var yaml = $"targets:\n  app:\n    type: docker\n    depends_on: {dependencies}";

        var result = Assert.Throws<YamlException>(() => ConfigurationManager.Deserializer.Deserialize<BuildConfig>(yaml));

        StringAssert.Contains(result.ToString(), "'depends_on' must map string context names to string target references.");
    }

    [TestMethod]
    [DataRow("object")]
    [DataRow("string-object")]
    [DataRow("string-string")]
    public void Resolve_ShouldReadContextMappingKinds(string kind)
    {
        _config.Targets["backend/Api.csproj"][0].DependsOn.Clear();
        _config.Targets["backend/Api.csproj"][0].With["contexts"] = kind switch
        {
            "object" => new Dictionary<object, object> { ["build"] = "target:backend/App.sln" },
            "string-object" => new Dictionary<string, object> { ["build"] = "target:backend/App.sln" },
            _ => new Dictionary<string, string> { ["build"] = "target:backend/App.sln" },
        };

        var result = TargetDependencies.Resolve(_config);

        Assert.AreEqual("target:build__backend-app-sln", result.Single(target => target.Definition.Type == "docker").Contexts["build"]);
    }

    [TestMethod]
    public void Resolve_ShouldResolveConcreteMatrixTarget()
    {
        _config.Types["build"] = new TypeMatrixDefinition { Matrix = new() { ["runtime"] = ["linux", "windows"] } };
        var dependencies = _config.Targets["backend/Api.csproj"][0].DependsOn;
        dependencies["build"] = "build__backend-app-sln_linux";
        dependencies["assets"] = "build__frontend-package-json_windows";

        var result = TargetDependencies.Resolve(_config);

        Assert.AreEqual("target:build__backend-app-sln_linux", result.Single(target => target.Definition.Type == "docker").Contexts["build"]);
    }

    [TestMethod]
    [DataRow("missing", "unknown")]
    [DataRow("ambiguous-build", "ambiguous")]
    [DataRow("ambiguous-source", "ambiguous")]
    [DataRow("ambiguous-matrix", "ambiguous")]
    [DataRow("cycle", "cycle")]
    [DataRow("self", "cycle")]
    [DataRow("conflict", "both depends_on and contexts")]
    [DataRow("invalid-name", "valid HCL identifier")]
    [DataRow("reserved-name", "reserved")]
    public void ValidateConfigAsync_ShouldRejectInvalidDependencies(string scenario, string message)
    {
        var app = _config.Targets["backend/Api.csproj"][0];
        switch (scenario)
        {
            case "missing": app.DependsOn["build"] = "missing.sln"; break;
            case "ambiguous-build": app.DependsOn.Clear(); break;
            case "ambiguous-source":
                _config.Targets["backend/App.sln"].Add(new TargetDefinition { Type = "lint", With = new() { ["contexts"] = new Dictionary<string, string> { ["build"] = "." } } });
                break;
            case "ambiguous-matrix": _config.Types["build"] = new() { Matrix = new() { ["runtime"] = ["linux", "windows"] } }; break;
            case "cycle": _config.Targets["backend/App.sln"][0].DependsOn["artifact"] = "backend/Api.csproj"; break;
            case "self": app.DependsOn["build"] = "backend/Api.csproj"; break;
            case "conflict": app.With["contexts"] = new Dictionary<string, string> { ["build"] = "." }; break;
            case "invalid-name": app.DependsOn["bad-name"] = "backend/App.sln"; break;
            case "reserved-name": app.DependsOn["chartfiles"] = "backend/App.sln"; break;
        }

        var result = Assert.Throws<InvalidOperationException>(() => ChartValidator.ValidateConfigAsync(_config, null));

        StringAssert.Contains(result.Message, message);
    }

    [TestMethod]
    [DataRow("no-build")]
    [DataRow("multiple-builds")]
    [DataRow("chain")]
    [DataRow("build-chain")]
    [DataRow("explicit-context")]
    public async Task ValidateConfigAsync_ShouldSupportTargetLayouts(string scenario)
    {
        if (scenario == "no-build")
        {
            _config = ConfigurationManager.Deserializer.Deserialize<BuildConfig>("targets: { package.json: lint }");
        }
        else if (scenario == "chain")
        {
            _config = ConfigurationManager.Deserializer.Deserialize<BuildConfig>("""
                targets:
                  A: codegen
                  B:
                    type: compile
                    depends_on: { source: A }
                  C:
                    type: package
                    depends_on: { binary: B }
                """);
        }
        else if (scenario == "build-chain")
        {
            _config = ConfigurationManager.Deserializer.Deserialize<BuildConfig>("""
                targets:
                  A: codegen
                  B:
                    type: build
                    depends_on: { source: A }
                  C:
                    type: test
                    depends_on: { build: B }
                  D:
                    type: docker
                    depends_on: { build: C }
                """);
        }
        else if (scenario == "explicit-context")
        {
            var app = _config.Targets["backend/Api.csproj"][0];
            app.DependsOn.Clear();
            app.With["contexts"] = new Dictionary<string, string> { ["build"] = "target:backend/App.sln" };
        }

        var result = ChartValidator.ValidateConfigAsync(_config, null);

        await result;
    }
}
