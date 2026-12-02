using AutoFixture;
using BuildCharts.Tool.Configuration;
using BuildCharts.Tool.Configuration.Models;
using BuildCharts.Tool.Generate;

namespace BuildCharts.Tests.Generate;

[TestClass]
public sealed class DockerHclGeneratorTests : TestBase
{
    private BuildConfig _buildConfig;
    private ChartConfig _chartConfig;
    private DockerHclGenerator Sut => Fixture.Freeze<DockerHclGenerator>();

    [TestInitialize]
    public void TestInitialize()
    {
        _buildConfig = new BuildConfig
        {
            Variables = new Dictionary<string, VariableDefinition>(),
            Targets = new Dictionary<string, List<TargetDefinition>>
            {
                ["src/dotnet-krp/dotnet-krp.csproj"] =
                [
                    new TargetDefinition
                    {
                        Type = "publish",
                        With = new Dictionary<string, object>(),
                    },
                ],
            },
            Types = new Dictionary<string, TypeMatrixDefinition>(),
        };

        _chartConfig = new ChartConfig
        {
            Dependencies =
            [
                new ChartDependency
                {
                    Alias = "publish",
                    Name = "dotnet-publish",
                },
            ],
        };
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    public async Task GenerateAsync_ShouldBindBundledChartFiles(bool inline, bool customDockerfile)
    {
        var publishChart = $"publish-{Guid.NewGuid():N}";
        var buildChart = $"build-{Guid.NewGuid():N}";
        var publishDirectory = $"./.buildcharts/{publishChart}";
        var buildDirectory = $"./.buildcharts/{buildChart}";
        _chartConfig.Dependencies[0].Name = publishChart;
        _chartConfig.Dependencies.Add(new ChartDependency { Name = buildChart, Alias = "build" });
        _buildConfig.Targets["app.sln"] = [new TargetDefinition { Type = "build" }];
        _buildConfig.Types["publish"] = new TypeMatrixDefinition { Contexts = { ["git"] = ".git" } };
        var with = _buildConfig.Targets["src/dotnet-krp/dotnet-krp.csproj"][0].With;
        with["contexts"] = new Dictionary<object, object> { ["assets"] = "./assets" };
        if (customDockerfile)
        {
            with["dockerfile"] = "Dockerfile.custom";
        }

        Directory.CreateDirectory(Path.Combine(publishDirectory, "files", "tools"));
        Directory.CreateDirectory(buildDirectory);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(publishDirectory, "Dockerfile"), "FROM scratch AS publish");
            await File.WriteAllTextAsync(Path.Combine(publishDirectory, "files", "tools", "logger"), "logger");
            await File.WriteAllTextAsync(Path.Combine(buildDirectory, "Dockerfile"), "FROM scratch AS build");
            await File.WriteAllTextAsync(Path.Combine(buildDirectory, "compile.sh"), "echo build");

            var result = await Sut.GenerateAsync(_buildConfig, _chartConfig, inline);

            var targets = result.ToString().Split("target \"build\" {");
            Assert.HasCount(2, targets);
            StringAssert.Contains(targets[0], $"chartfiles = \"{publishDirectory}\"");
            StringAssert.Contains(targets[1], $"chartfiles = \"{buildDirectory}\"");
            StringAssert.Contains(targets[0], "git = \".git\"");
            StringAssert.Contains(targets[0], "assets = \"./assets\"");
        }
        finally
        {
            Directory.Delete(publishDirectory, recursive: true);
            Directory.Delete(buildDirectory, recursive: true);
        }
    }

    [TestMethod]
    public async Task GenerateAsync_ShouldEmitAllMatrixAxesInSortedOrder()
    {
        // Arrange
        _buildConfig.Types = new Dictionary<string, TypeMatrixDefinition>
        {
            ["publish"] = new()
            {
                Matrix = new Dictionary<string, List<string>>
                {
                    ["runtime"] = ["win-x64", "win-arm64"],
                    ["configuration"] = ["debug", "release"],
                },
            },
        };

        // Act
        var result = await Sut.GenerateAsync(_buildConfig, _chartConfig, useInlineDockerFile: false);

        // Assert
        var hcl = result.ToString();
        StringAssert.Contains(hcl, "configuration = [\"debug\", \"release\"]");
        StringAssert.Contains(hcl, "runtime = [\"win-x64\", \"win-arm64\"]");

        var configurationIndex = hcl.IndexOf("configuration = [\"debug\", \"release\"]", StringComparison.Ordinal);
        var runtimeIndex = hcl.IndexOf("runtime = [\"win-x64\", \"win-arm64\"]", StringComparison.Ordinal);
        Assert.IsTrue(configurationIndex >= 0 && runtimeIndex >= 0 && configurationIndex < runtimeIndex);
    }

    [TestMethod]
    public async Task GenerateAsync_ShouldEmitAllowInMatrix()
    {
        // Arrange
        _buildConfig.Targets = new Dictionary<string, List<TargetDefinition>>
        {
            ["src/dotnet-krp/dotnet-krp.csproj"] =
            [
                new TargetDefinition
                {
                    Type = "publish",
                    With = new Dictionary<string, object>
                    {
                        ["allow"] = new List<object> { "network.host", "security.insecure" },
                    },
                },
                new TargetDefinition
                {
                    Type = "publish",
                    With = new Dictionary<string, object>(),
                },
            ],
        };

        // Act
        var result = await Sut.GenerateAsync(_buildConfig, _chartConfig, useInlineDockerFile: false);

        // Assert
        var hcl = result.ToString();
        StringAssert.Contains(hcl, "allow = [\"network.host\",\"security.insecure\"]");
        StringAssert.Contains(hcl, "allow = []");
    }

    [TestMethod]
    public async Task GenerateAsync_ShouldEmitAllowInTarget()
    {
        // Arrange
        _buildConfig.Targets["src/dotnet-krp/dotnet-krp.csproj"][0].With = new Dictionary<string, object>
        {
            ["allow"] = new List<object> { "network.host" },
        };

        // Act
        var result = await Sut.GenerateAsync(_buildConfig, _chartConfig, useInlineDockerFile: false);

        // Assert
        var hcl = result.ToString();
        StringAssert.Contains(hcl, "  allow = \"${item.allow}\"");
    }

    [TestMethod]
    public async Task GenerateAsync_ShouldEmitArgsInMatrix()
    {
        // Arrange
        _buildConfig.Targets["src/dotnet-krp/dotnet-krp.csproj"][0].With = new Dictionary<string, object>
        {
            ["args"] = new Dictionary<object, object>
            {
                ["image"] = "mcr.microsoft.com/dotnet/sdk:10.0",
                ["features"] = new List<object> { "aot", "trimmed" },
            },
        };

        // Act
        var result = await Sut.GenerateAsync(_buildConfig, _chartConfig, useInlineDockerFile: false);

        // Assert
        var hcl = result.ToString();
        StringAssert.Contains(hcl, "image = \"mcr.microsoft.com/dotnet/sdk:10.0\"");
        StringAssert.Contains(hcl, "features = \"aot,trimmed\"");
    }

    [TestMethod]
    public async Task GenerateAsync_ShouldEmitArgsInTarget()
    {
        // Arrange
        _buildConfig.Targets["src/dotnet-krp/dotnet-krp.csproj"][0].With = new Dictionary<string, object>
        {
            ["args"] = new Dictionary<object, object>
            {
                ["image"] = "mcr.microsoft.com/dotnet/sdk:10.0",
            },
        };
        _buildConfig.Types = new Dictionary<string, TypeMatrixDefinition>
        {
            ["publish"] = new()
            {
                Matrix = new Dictionary<string, List<string>>
                {
                    ["runtime"] = ["win-x64", "win-arm64"],
                },
            },
        };

        // Act
        var result = await Sut.GenerateAsync(_buildConfig, _chartConfig, useInlineDockerFile: false);

        // Assert
        var hcl = result.ToString();
        StringAssert.Contains(hcl, "  args = {");
        StringAssert.Contains(hcl, "    BUILDCHARTS_SRC = item.src");
        StringAssert.Contains(hcl, "    BUILDCHARTS_TYPE = \"publish\"");
        StringAssert.Contains(hcl, "    IMAGE = \"${item.image}\"");
        StringAssert.Contains(hcl, "    RUNTIME = \"${runtime}\"");
    }

    [TestMethod]
    public async Task GenerateAsync_ShouldEmitBuildContextInTarget()
    {
        _buildConfig.Targets["app.sln"] = [new TargetDefinition { Type = "build" }];
        var result = await Sut.GenerateAsync(_buildConfig, _chartConfig, useInlineDockerFile: false);
        var hcl = result.ToString();
        StringAssert.Contains(hcl, "  contexts = item.contexts");
        StringAssert.Contains(hcl, "build = \"target:build\"");
    }

    [TestMethod]
    public async Task GenerateAsync_ShouldEmitDefaultDockerfilePathInTarget()
    {
        // Arrange
        _buildConfig.Targets["src/dotnet-krp/dotnet-krp.csproj"][0].With = new Dictionary<string, object>
        {};

        // Act
        var result = await Sut.GenerateAsync(_buildConfig, _chartConfig, useInlineDockerFile: false);

        // Assert
        var hcl = result.ToString();
        StringAssert.Contains(hcl, "  dockerfile = \"./.buildcharts/dotnet-publish/Dockerfile\"");
    }

    [TestMethod]
    public async Task GenerateAsync_ShouldEmitDefaultGroupTargetsInDefaultGroup()
    {
        // Arrange
        _buildConfig.Targets = new Dictionary<string, List<TargetDefinition>>
        {
            ["src/a/a.csproj"] =
            [
                new TargetDefinition
                {
                    Type = "publish",
                    With = new Dictionary<string, object>(),
                },
            ],
            ["src/b/b.csproj"] =
            [
                new TargetDefinition
                {
                    Type = "docker",
                    With = new Dictionary<string, object>(),
                },
            ],
            ["src/c/c.csproj"] =
            [
                new TargetDefinition
                {
                    Type = "publish",
                    With = new Dictionary<string, object>(),
                },
            ],
        };
        _chartConfig.Dependencies =
        [
            new ChartDependency { Alias = "publish", Name = "dotnet-publish", },
            new ChartDependency { Alias = "docker", Name = "dotnet-docker", },
        ];

        // Act
        var result = await Sut.GenerateAsync(_buildConfig, _chartConfig, useInlineDockerFile: false);

        // Assert
        var hcl = result.ToString();
        StringAssert.Contains(hcl, "group \"default\" {");
        StringAssert.Contains(hcl, "  targets = [\"publish\", \"docker\"]");
    }

    [TestMethod]
    public async Task GenerateAsync_ShouldEmitDockerfileInlineInTarget()
    {
        // Arrange
        var chartName = $"publish-inline-{Guid.NewGuid():N}";
        _chartConfig.Dependencies[0].Alias = "publish";
        _chartConfig.Dependencies[0].Name = chartName;
        _buildConfig.Targets["src/dotnet-krp/dotnet-krp.csproj"][0].With = new Dictionary<string, object>();

        var dockerfileDir = Path.Combine(".buildcharts", chartName);
        var dockerfilePath = Path.Combine(dockerfileDir, "Dockerfile");
        Directory.CreateDirectory(dockerfileDir);
        await File.WriteAllTextAsync(dockerfilePath, "FROM alpine:3.20\nRUN echo hello\n");

        try
        {
            // Act
            var result = await Sut.GenerateAsync(_buildConfig, _chartConfig, useInlineDockerFile: true);

            // Assert
            var hcl = result.ToString();
            StringAssert.Contains(hcl, "  dockerfile-inline = <<EOF");
            StringAssert.Contains(hcl, "FROM alpine:3.20");
            StringAssert.Contains(hcl, "RUN echo hello");
            StringAssert.Contains(hcl, "EOF");
        }
        finally
        {
            if (Directory.Exists(dockerfileDir))
            {
                Directory.Delete(dockerfileDir, recursive: true);
            }
        }
    }

    [TestMethod]
    public async Task GenerateAsync_ShouldEmitDockerfileInMatrix()
    {
        // Arrange
        _buildConfig.Targets = new Dictionary<string, List<TargetDefinition>>
        {
            ["src/dotnet-krp/dotnet-krp.csproj"] =
            [
                new TargetDefinition
                {
                    Type = "publish",
                    With = new Dictionary<string, object>
                    {
                        ["dockerfile"] = "./custom/Dockerfile",
                    },
                },
                new TargetDefinition
                {
                    Type = "publish",
                    With = new Dictionary<string, object>(),
                },
            ],
        };

        // Act
        var result = await Sut.GenerateAsync(_buildConfig, _chartConfig, useInlineDockerFile: false);
        var hcl = result.ToString();

        // Assert
        StringAssert.Contains(hcl, "dockerfile = \"./custom/Dockerfile\"");
        StringAssert.Contains(hcl, "dockerfile = \"./.buildcharts/dotnet-publish/Dockerfile\"");
    }

    [TestMethod]
    public async Task GenerateAsync_ShouldEmitDockerfileReferenceInTarget()
    {
        // Arrange
        _buildConfig.Targets["src/dotnet-krp/dotnet-krp.csproj"][0].With = new Dictionary<string, object>
        {
            ["dockerfile"] = "./custom/Dockerfile",
        };

        // Act
        var result = await Sut.GenerateAsync(_buildConfig, _chartConfig, useInlineDockerFile: false);

        // Assert
        var hcl = result.ToString();
        StringAssert.Contains(hcl, "  dockerfile = \"${item.dockerfile}\"");
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("type=cacheonly")]
    [DataRow(42)]
    public async Task GenerateAsync_ShouldEmitEmptyOutputForInvalidValue(object output)
    {
        // Arrange
        _buildConfig.Targets["src/dotnet-krp/dotnet-krp.csproj"][0].With["output"] = output;

        // Act
        var result = await Sut.GenerateAsync(_buildConfig, _chartConfig, useInlineDockerFile: false);

        // Assert
        var hcl = result.ToString();
        StringAssert.Contains(hcl, "  output = item.output");
        StringAssert.Contains(hcl, "        output = []");
    }

    [TestMethod]
    public async Task GenerateAsync_ShouldEmitEmptyOutputOverride()
    {
        // Arrange
        _buildConfig.Targets["src/dotnet-krp/dotnet-krp.csproj"][0].With["output"] = new List<object>();

        // Act
        var result = await Sut.GenerateAsync(_buildConfig, _chartConfig, useInlineDockerFile: false);

        // Assert
        var hcl = result.ToString();
        StringAssert.Contains(hcl, "  output = item.output");
        StringAssert.Contains(hcl, "        output = []");
        Assert.IsFalse(hcl.Contains("type=local", StringComparison.Ordinal));
    }

    [TestMethod]
    [DataRow("build")]
    [DataRow("docker")]
    [DataRow("publish")]
    public async Task GenerateAsync_ShouldEmitExplicitOutputInMatrix(string type)
    {
        // Arrange
        _buildConfig.Targets["src/dotnet-krp/dotnet-krp.csproj"][0].Type = type;
        _buildConfig.Targets["src/dotnet-krp/dotnet-krp.csproj"][0].With["output"] = new List<object>
        {
            "type=cacheonly",
            "type=local,dest=.buildcharts/custom/${VERSION}",
        };
        _chartConfig.Dependencies[0].Alias = type;

        // Act
        var result = await Sut.GenerateAsync(_buildConfig, _chartConfig, useInlineDockerFile: false);

        // Assert
        var hcl = result.ToString();
        StringAssert.Contains(hcl, "  output = item.output");
        StringAssert.Contains(hcl, "        output = [\"type=cacheonly\",\"type=local,dest=.buildcharts/custom/${VERSION}\"]");
    }

    [TestMethod]
    [DataRow("build", "\"type=cacheonly,mode=max\"")]
    [DataRow("docker", "\"type=docker\"")]
    [DataRow("publish", "\"type=cacheonly,mode=max\",\"type=local,dest=.buildcharts/output/publish\"")]
    public async Task GenerateAsync_ShouldEmitMixedOutputsWithTypeDefaults(string type, string expectedDefault)
    {
        // Arrange
        _buildConfig = ConfigurationManager.Deserializer.Deserialize<BuildConfig>($"""
            version: v1beta
            targets:
              intermediate:
                type: {type}
                with:
                  output: ["type=cacheonly"]
              application:
                type: {type}
              archive:
                type: {type}
                with:
                  output: ["type=oci,dest=archive.tar"]
            """);
        _chartConfig.Dependencies[0].Alias = type;

        // Act
        var result = await Sut.GenerateAsync(_buildConfig, _chartConfig, useInlineDockerFile: false);

        // Assert
        var hcl = result.ToString();
        StringAssert.Contains(hcl, "  output = item.output");
        StringAssert.Contains(hcl, "        output = [\"type=cacheonly\"]");
        StringAssert.Contains(hcl, $"        output = [{expectedDefault}]");
        StringAssert.Contains(hcl, "        output = [\"type=oci,dest=archive.tar\"]");
    }

    [TestMethod]
    [DataRow("build", "output = [\"type=cacheonly,mode=max\"]", "", "")]
    [DataRow("docker", "output = [\"type=docker\"]", "", "")]
    [DataRow("publish", "output = [", "\"type=cacheonly,mode=max\",", "\"type=local,dest=.buildcharts/output/publish\"")]
    public async Task GenerateAsync_ShouldEmitOutputInTarget(string type, string expectedLine1, string expectedLine2, string expectedLine3)
    {
        // Arrange
        _buildConfig.Targets["src/dotnet-krp/dotnet-krp.csproj"][0].Type = type;
        _chartConfig.Dependencies[0].Alias = type;

        // Act
        var result = await Sut.GenerateAsync(_buildConfig, _chartConfig, useInlineDockerFile: false);

        // Assert
        var hcl = result.ToString();
        StringAssert.Contains(hcl, $"target \"{type}\" {{");
        StringAssert.Contains(hcl, expectedLine1);
        StringAssert.Contains(hcl, expectedLine2);
        StringAssert.Contains(hcl, expectedLine3);
    }

    [TestMethod]
    public async Task GenerateAsync_ShouldEmitPublishRuntimeInMatrix()
    {
        // Arrange
        _buildConfig.Types = new Dictionary<string, TypeMatrixDefinition>
        {
            ["publish"] = new()
            {
                Matrix = new Dictionary<string, List<string>>
                {
                    ["runtime"] = ["win-x64", "win-arm64"]
                },
            },
        };

        // Act
        var result = await Sut.GenerateAsync(_buildConfig, _chartConfig, useInlineDockerFile: false);

        // Assert
        var hcl = result.ToString();
        StringAssert.Contains(hcl, "name = \"${item.name}_${runtime}\"");
        StringAssert.Contains(hcl, "runtime = [\"win-x64\", \"win-arm64\"]");
        StringAssert.Contains(hcl, "RUNTIME = \"${runtime}\"");
    }

    [TestMethod]
    public async Task GenerateAsync_ShouldEmitTagsInMatrix()
    {
        // Arrange
        _buildConfig.Targets = new Dictionary<string, List<TargetDefinition>>
        {
            ["src/dotnet-krp/dotnet-krp.csproj"] =
            [
                new TargetDefinition
                {
                    Type = "publish",
                    With = new Dictionary<string, object>
                    {
                        ["tags"] = new List<object> { "repo/app:1.0.0", "repo/app:latest" },
                    },
                },
                new TargetDefinition
                {
                    Type = "publish",
                    With = new Dictionary<string, object>(),
                },
            ],
        };

        // Act
        var result = await Sut.GenerateAsync(_buildConfig, _chartConfig, useInlineDockerFile: false);

        // Assert
        var hcl = result.ToString();
        StringAssert.Contains(hcl, "tags = [\"repo/app:1.0.0\",\"repo/app:latest\"]");
        StringAssert.Contains(hcl, "tags = []");
    }

    [TestMethod]
    public async Task GenerateAsync_ShouldEmitTagsInTarget()
    {
        // Arrange
        _buildConfig.Targets["src/dotnet-krp/dotnet-krp.csproj"][0].With = new Dictionary<string, object>
        {
            ["tags"] = new List<object> { "repo/app:1.0.0" },
        };

        // Act
        var result = await Sut.GenerateAsync(_buildConfig, _chartConfig, useInlineDockerFile: false);

        // Assert
        var hcl = result.ToString();
        StringAssert.Contains(hcl, "  tags = \"${item.tags}\"");
    }

    [TestMethod]
    [DataRow("docker-image://mcr.microsoft.com/dotnet/aspnet:10.0")]
    [DataRow("docker-image://mcr.microsoft.com/dotnet/runtime:9.0")]
    [DataRow("docker-image://registry.example.com/custom-runtime:1.2")]
    public async Task GenerateAsync_ShouldEmitTargetContextThroughMatrixItem(string image)
    {
        // Arrange
        _buildConfig.Targets["src/dotnet-krp/dotnet-krp.csproj"][0].Type = "docker";
        _buildConfig.Targets["src/dotnet-krp/dotnet-krp.csproj"][0].With = new Dictionary<string, object>
        {
            ["contexts"] = new Dictionary<object, object>
            {
                ["base"] = image,
            },
        };
        _chartConfig.Dependencies[0].Alias = "docker";
        _chartConfig.Dependencies[0].Name = "dotnet-docker";

        // Act
        var result = await Sut.GenerateAsync(_buildConfig, _chartConfig, useInlineDockerFile: false);

        // Assert
        var hcl = result.ToString();
        StringAssert.Contains(hcl, "        contexts = {");
        StringAssert.Contains(hcl, $"          base = \"{image}\"");
        StringAssert.Contains(hcl, "  contexts = item.contexts");
    }

    [TestMethod]
    public async Task GenerateAsync_ShouldEmitTypeContextDirectlyInTarget()
    {
        // Arrange
        _buildConfig.Types = new Dictionary<string, TypeMatrixDefinition>
        {
            ["publish"] = new()
            {
                Contexts = new Dictionary<string, string>
                {
                    ["git"] = ".git",
                },
            },
        };

        // Act
        var result = await Sut.GenerateAsync(_buildConfig, _chartConfig, useInlineDockerFile: false);

        // Assert
        var hcl = result.ToString();
        StringAssert.Contains(hcl, "    git = \".git\"");
        StringAssert.Contains(hcl, "        contexts = {");
        Assert.IsFalse(hcl.Contains("item.contexts.git", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task GenerateAsync_ShouldEscapeOutputPaths()
    {
        // Arrange
        _buildConfig.Targets["src/dotnet-krp/dotnet-krp.csproj"][0].With["output"] = new[] { @"type=local,dest=C:\build\output" };

        // Act
        var result = await Sut.GenerateAsync(_buildConfig, _chartConfig, useInlineDockerFile: false);

        // Assert
        StringAssert.Contains(result.ToString(), "        output = [\"type=local,dest=C:\\\\build\\\\output\"]");
    }

    [TestMethod]
    public async Task GenerateAsync_ShouldNotEmitBuildContextInTarget()
    {
        // Arrange
        _buildConfig.Targets["src/dotnet-krp/dotnet-krp.csproj"][0].Type = "build";
        _chartConfig.Dependencies[0].Alias = "build";

        // Act
        var result = await Sut.GenerateAsync(_buildConfig, _chartConfig, useInlineDockerFile: false);

        // Assert
        var hcl = result.ToString();
        StringAssert.Contains(hcl, "  contexts = item.contexts");
        Assert.IsFalse(hcl.Contains("    build = \"target:build\"", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task GenerateAsync_ShouldOmitChartContextWithoutBundledFiles()
    {
        var chartName = $"publish-{Guid.NewGuid():N}";
        var directory = $"./.buildcharts/{chartName}";
        _chartConfig.Dependencies[0].Name = chartName;
        Directory.CreateDirectory(Path.Combine(directory, "files"));
        Directory.CreateDirectory(Path.Combine(directory, "templates"));
        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory, "Dockerfile"), "FROM scratch AS publish");
            await File.WriteAllTextAsync(Path.Combine(directory, "Chart.yaml"), $"name: {chartName}");
            await File.WriteAllTextAsync(Path.Combine(directory, "templates", "pod.yaml"), "kind: Pod");

            var result = await Sut.GenerateAsync(_buildConfig, _chartConfig, useInlineDockerFile: false);

            Assert.DoesNotContain("chartfiles", result.ToString());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public async Task GenerateAsync_ShouldThrowFileNotFoundExceptionForInlineDockerfileInTarget()
    {
        // Arrange
        var chartName = $"publish-inline-missing-{Guid.NewGuid():N}";
        _chartConfig.Dependencies[0].Alias = "publish";
        _chartConfig.Dependencies[0].Name = chartName;
        _buildConfig.Targets["src/dotnet-krp/dotnet-krp.csproj"][0].With = new Dictionary<string, object>();

        // Act + Assert
        try
        {
            await Sut.GenerateAsync(_buildConfig, _chartConfig, useInlineDockerFile: true);
            Assert.Fail("Expected FileNotFoundException was not thrown.");
        }
        catch (FileNotFoundException ex)
        {
            StringAssert.Contains(ex.Message, $".buildcharts/{chartName}/Dockerfile");
        }
    }
}
