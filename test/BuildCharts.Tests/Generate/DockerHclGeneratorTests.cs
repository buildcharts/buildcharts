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
    public async Task GenerateAsync_ShouldEmitBuildContextInTarget()
    {
        // Arrange
        _buildConfig.Targets["buildcharts.sln"] = [new TargetDefinition { Type = "build" }];
        _chartConfig.Dependencies.Add(new ChartDependency { Alias = "build", Name = "dotnet-build" });

        // Act
        var result = await Sut.GenerateAsync(_buildConfig, _chartConfig, useInlineDockerFile: false);
        var hcl = result.ToString();

        // Assert
        StringAssert.Contains(hcl, "  contexts = {");
        StringAssert.Contains(hcl, "    build = \"target:build\"");
    }

    [TestMethod]
    public async Task GenerateAsync_ShouldEmitBuildContextOnce_WhenTargetOverridesIt()
    {
        // Arrange
        _buildConfig.Targets.Values.Single().Single().With = ConfigurationManager.Deserializer.Deserialize<Dictionary<string, object>>("contexts: { build: 'target:docker' }");

        // Act
        var result = await Sut.GenerateAsync(_buildConfig, _chartConfig, useInlineDockerFile: false);

        // Assert
        AssertBuildContexts(result.ToString(), "${item.contexts.build}", "target:docker");
    }

    [TestMethod]
    public async Task GenerateAsync_ShouldEmitBuildContextOnce_WhenTypeOverridesIt()
    {
        // Arrange
        _buildConfig.Types["publish"] = new TypeMatrixDefinition
        {
            Contexts = new Dictionary<string, string> { ["build"] = "target:docker" },
        };

        // Act
        var result = await Sut.GenerateAsync(_buildConfig, _chartConfig, useInlineDockerFile: false);

        // Assert
        AssertBuildContexts(result.ToString(), "target:docker");
    }

    [TestMethod]
    [DataRow(null, "target:build")]
    [DataRow("target:custom-base", "target:custom-base")]
    public async Task GenerateAsync_ShouldEmitBuildContextThroughMatrix_WhenOverridesAndDefaultsMix(string typeContext, string expectedDefault)
    {
        // Arrange
        _buildConfig.Targets.Values.Single().Single().With = ConfigurationManager.Deserializer.Deserialize<Dictionary<string, object>>("contexts: { build: 'target:docker' }");
        _buildConfig.Targets["src/other/other.csproj"] = [new TargetDefinition { Type = "publish" }];
        _buildConfig.Targets["buildcharts.sln"] = [new TargetDefinition { Type = "build" }];
        _chartConfig.Dependencies.Add(new ChartDependency { Alias = "build", Name = "dotnet-build" });
        if (typeContext != null)
        {
            _buildConfig.Types["publish"] = new TypeMatrixDefinition
            {
                Contexts = new Dictionary<string, string> { ["build"] = typeContext },
            };
        }

        // Act
        var result = await Sut.GenerateAsync(_buildConfig, _chartConfig, useInlineDockerFile: false);

        // Assert
        AssertBuildContexts(result.ToString(), "${item.contexts.build}", "target:docker", expectedDefault);
    }

    [TestMethod]
    public async Task GenerateAsync_ShouldPreserveContextNamesWithDifferentCasing()
    {
        // Arrange
        _buildConfig.Targets.Values.Single().Single().With = ConfigurationManager.Deserializer.Deserialize<Dictionary<string, object>>("contexts: { build: 'target:docker', Build: './other' }");
        _buildConfig.Targets["src/other/other.csproj"] = [new TargetDefinition { Type = "publish" }];
        _buildConfig.Targets["buildcharts.sln"] = [new TargetDefinition { Type = "build" }];
        _chartConfig.Dependencies.Add(new ChartDependency { Alias = "build", Name = "dotnet-build" });
        _buildConfig.Types["publish"] = new TypeMatrixDefinition
        {
            Contexts = new Dictionary<string, string> { ["BUILD"] = "./shared" },
        };

        // Act
        var result = await Sut.GenerateAsync(_buildConfig, _chartConfig, useInlineDockerFile: false);

        // Assert
        var hcl = result.ToString();
        AssertBuildContexts(hcl, "${item.contexts.build}", "target:docker", "target:build");
        StringAssert.Contains(hcl, "          Build = \"./other\"");
        StringAssert.Contains(hcl, "    Build = \"${item.contexts.Build}\"");
        StringAssert.Contains(hcl, "    BUILD = \"./shared\"");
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
    public async Task GenerateAsync_ShouldEmitDockerfileInlineInMatrix()
    {
        // Arrange
        _buildConfig.Targets.Values.Single().Single().With = ConfigurationManager.Deserializer.Deserialize<Dictionary<string, object>>("""
            dockerfile-inline: |
              FROM scratch
              ENV DEMO="${VALUE}"
              RUN <<EOF
              echo '%{ literal }'
              EOF
            output: [type=cacheonly]
            """);
        _buildConfig.Targets["custom"] = [new TargetDefinition { Type = "publish", With = new() { ["dockerfile"] = "./custom/Dockerfile" } }];
        _buildConfig.Targets["chart"] = [new TargetDefinition { Type = "publish" }];

        // Act
        var result = await Sut.GenerateAsync(_buildConfig, _chartConfig, useInlineDockerFile: false);

        // Assert
        var hcl = result.ToString();
        var items = hcl.Split(["src  = \"custom\"", "src  = \"chart\""], StringSplitOptions.None);
        StringAssert.Contains(items[0], "        dockerfile = \"./.buildcharts/dotnet-publish/Dockerfile\"");
        StringAssert.Contains(items[0], """
            "with.dockerfile-inline" = "FROM scratch\nENV DEMO=\"$${VALUE}\"\nRUN <<EOF\necho '%%{ literal }'\nEOF\n"
            """);
        StringAssert.Contains(items[1], "        dockerfile = \"./custom/Dockerfile\"");
        StringAssert.Contains(items[1], "        \"with.dockerfile-inline\" = null");
        StringAssert.Contains(items[2], "        dockerfile = \"./.buildcharts/dotnet-publish/Dockerfile\"");
        StringAssert.Contains(items[2], "        \"with.dockerfile-inline\" = null");
        StringAssert.Contains(hcl, "  dockerfile = \"${item.dockerfile}\"");
        StringAssert.Contains(hcl, "  dockerfile-inline = item[\"with.dockerfile-inline\"]");
    }

    [TestMethod]
    public async Task GenerateAsync_ShouldEmitDockerfileInlineInTarget()
    {
        // Arrange
        var chartName = $"publish-inline-{Guid.NewGuid():N}";
        _chartConfig.Dependencies[0].Alias = "publish";
        _chartConfig.Dependencies[0].Name = chartName;

        var dockerfileDir = Path.Combine(".buildcharts", chartName);
        var dockerfilePath = Path.Combine(dockerfileDir, "Dockerfile");
        var customDockerfilePath = Path.Combine(dockerfileDir, "Dockerfile.custom");
        Directory.CreateDirectory(dockerfileDir);

        try
        {
            await File.WriteAllTextAsync(dockerfilePath, "FROM alpine:3.20\nRUN echo chart\n");
            await File.WriteAllTextAsync(customDockerfilePath, "FROM alpine:3.21\nRUN echo custom\n");
            _buildConfig.Targets["inline"] = [new TargetDefinition { Type = "publish", With = new() { ["dockerfile-inline"] = "FROM scratch" } }];
            _buildConfig.Targets["custom"] = [new TargetDefinition { Type = "publish", With = new() { ["dockerfile"] = customDockerfilePath } }];

            // Act
            var result = await Sut.GenerateAsync(_buildConfig, _chartConfig, useInlineDockerFile: true);

            // Assert
            var hcl = result.ToString();
            StringAssert.Contains(hcl, "  dockerfile-inline = item[\"with.dockerfile-inline\"]");
            Assert.DoesNotContain("  dockerfile = ", hcl);
            StringAssert.Contains(hcl, "        \"with.dockerfile-inline\" = \"FROM alpine:3.20\\nRUN echo chart\\n\"");
            StringAssert.Contains(hcl, "        \"with.dockerfile-inline\" = \"FROM scratch\"");
            StringAssert.Contains(hcl, "        \"with.dockerfile-inline\" = \"FROM alpine:3.21\\nRUN echo custom\\n\"");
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
    public async Task GenerateAsync_ShouldEmitSecretsPerMatrixItem()
    {
        // Arrange
        _buildConfig = ConfigurationManager.Deserializer.Deserialize<BuildConfig>("""
            targets:
              integration:
                type: test
                with:
                  args: { secrets: public-argument }
                  secrets:
                    - type=env,id=docker_auth,env=DOCKER_AUTH_CONFIG
                    - { id: ignored, value: invalid-input }
                    - id=docker_auth,value=invalid-input
                    - 'type=file,id=license,"src=C:\files,local\${literal}"'
              unit: test
            """);

        // Act
        var result = await Sut.GenerateAsync(_buildConfig, _chartConfig, useInlineDockerFile: false);

        // Assert
        var hcl = result.ToString().ReplaceLineEndings("\n");
        var blocks = hcl.Split("target \"test\" {");
        Assert.DoesNotContain("docker_auth", blocks[0]);
        Assert.DoesNotContain("invalid-input", hcl);
        StringAssert.Contains(blocks[1], "inherits = [\"_common\"]");
        StringAssert.Contains(blocks[1], "secret = item[\"with.secrets\"]");
        StringAssert.Contains(blocks[1], """
            src  = "integration"
                    "with.secrets" = ["type=env,id=docker_auth,env=DOCKER_AUTH_CONFIG", "type=file,id=license,\"src=C:\\files,local\\$${literal}\""]
            """.ReplaceLineEndings("\n"));
        StringAssert.Contains(blocks[1], "src  = \"unit\"\n        \"with.secrets\" = []");
        StringAssert.Contains(blocks[1], "SECRETS = \"${item.secrets}\"");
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
        StringAssert.Contains(hcl, "    base = \"${item.contexts.base}\"");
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
        Assert.IsFalse(hcl.Contains("        contexts = {", StringComparison.Ordinal));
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
    public async Task GenerateAsync_ShouldOmitImplicitBuildContext_WhenBuildTargetIsMissing()
    {
        // Arrange
        _chartConfig.Dependencies.Add(new ChartDependency { Alias = "build", Name = "dotnet-build" });

        // Act
        var result = await Sut.GenerateAsync(_buildConfig, _chartConfig, useInlineDockerFile: false);

        // Assert
        Assert.DoesNotContain("target:build", result.ToString());
    }

    [TestMethod]
    public async Task GenerateAsync_ShouldOmitImplicitBuildContext_WhenTargetIsBuild()
    {
        // Arrange
        _buildConfig.Targets["src/dotnet-krp/dotnet-krp.csproj"][0].Type = "build";
        _chartConfig.Dependencies[0].Alias = "build";

        // Act
        var result = await Sut.GenerateAsync(_buildConfig, _chartConfig, useInlineDockerFile: false);

        // Assert
        var hcl = result.ToString();
        StringAssert.Contains(hcl, "  contexts = {");
        Assert.IsFalse(hcl.Contains("    build = \"target:build\"", StringComparison.Ordinal));
    }

    [TestMethod]
    [DataRow("{}")]
    [DataRow("secrets: null")]
    [DataRow("secrets: not-a-list")]
    [DataRow("secrets: [null]")]
    [DataRow("secrets: [{id: token, env: TOKEN}]")]
    [DataRow("secrets: ['']")]
    [DataRow("secrets: ['type=env,env=TOKEN']")]
    [DataRow("secrets: ['id=token,env=']")]
    [DataRow("secrets: ['id=token,src=']")]
    [DataRow("secrets: ['id=token,env=TOKEN,src=file']")]
    [DataRow("secrets: ['id=token,type=file,env=TOKEN']")]
    [DataRow("secrets: ['id=token,value=invalid-input']")]
    [DataRow("secrets: ['id=first,id=second,env=TOKEN']")]
    [DataRow("secrets: ['id=token,src=a\"b']")]
    public async Task GenerateAsync_ShouldOmitSecretAttribute(string withYaml)
    {
        // Arrange
        _buildConfig.Targets.Values.Single().Single().With = ConfigurationManager.Deserializer.Deserialize<Dictionary<string, object>>(withYaml);

        // Act
        var result = await Sut.GenerateAsync(_buildConfig, _chartConfig, useInlineDockerFile: false);

        // Assert
        Assert.DoesNotContain("secret", result.ToString());
    }

    [TestMethod]
    public async Task GenerateAsync_ShouldThrowDirectoryNotFoundExceptionForMissingInlineChart()
    {
        // Arrange
        var chartName = $"publish-inline-missing-{Guid.NewGuid():N}";
        _chartConfig.Dependencies[0].Name = chartName;

        // Act
        var result = await Assert.ThrowsAsync<DirectoryNotFoundException>(() => Sut.GenerateAsync(_buildConfig, _chartConfig, useInlineDockerFile: true));

        // Assert
        StringAssert.Contains(result.Message, Path.Combine(chartName, "Dockerfile"));
    }

    [TestMethod]
    public async Task GenerateAsync_ShouldUseConfiguredDockerfileStage_WhenTargetOverrideExists()
    {
        // Arrange
        var source = _buildConfig.Targets.Keys.Single();
        _buildConfig.Types["publish"] = new TypeMatrixDefinition { Target = "build" };
        _buildConfig.Targets["Tools.slnx"] =
        [
            new TargetDefinition
            {
                Type = "publish",
                Target = "package",
                With = ConfigurationManager.Deserializer.Deserialize<Dictionary<string, object>>("args: { target: artifact }"),
            },
        ];
        _buildConfig.Targets["buildcharts.sln"] = [new TargetDefinition { Type = "build" }];
        _chartConfig.Dependencies.Add(new ChartDependency { Alias = "build", Name = "dotnet-build" });

        // Act
        var result = await Sut.GenerateAsync(_buildConfig, _chartConfig, useInlineDockerFile: false);

        // Assert
        var hcl = result.ToString().ReplaceLineEndings("\n");
        StringAssert.Contains(hcl, "  target = item[\"target.stage\"]");
        StringAssert.Contains(hcl, $"        src  = \"{source}\"\n        \"target.stage\" = \"build\"");
        StringAssert.Contains(hcl, "        src  = \"Tools.slnx\"\n        \"target.stage\" = \"package\"");
        StringAssert.Contains(hcl, "        target = \"artifact\"");
        StringAssert.Contains(hcl, "    TARGET = \"${item.target}\"");
        AssertBuildContexts(hcl, "${item.contexts.build}", "", "target:build");
    }

    [TestMethod]
    [DataRow(null, "build", "build")]
    [DataRow("", "build", "build")]
    [DataRow(" ", "build", "build")]
    [DataRow(null, null, "publish")]
    [DataRow("", "", "publish")]
    [DataRow(" ", " ", "publish")]
    public async Task GenerateAsync_ShouldUseConfiguredDockerfileStage_WhenTargetOverrideIsBlank(string target, string typeTarget, string expectedStage)
    {
        // Arrange
        _buildConfig.Targets.Values.Single().Single().Target = target;
        _buildConfig.Types["publish"] = new TypeMatrixDefinition { Target = typeTarget };
        _buildConfig.Targets["buildcharts.sln"] = [new TargetDefinition { Type = "build" }];
        _chartConfig.Dependencies.Add(new ChartDependency { Alias = "build", Name = "dotnet-build" });

        // Act
        var result = await Sut.GenerateAsync(_buildConfig, _chartConfig, useInlineDockerFile: false);

        // Assert
        var hcl = result.ToString();
        StringAssert.Contains(hcl, $"        \"target.stage\" = \"{expectedStage}\"");
        Assert.AreEqual(expectedStage != "build", hcl.Contains("    build = \"target:build\"", StringComparison.Ordinal));
    }

    private static void AssertBuildContexts(string hcl, string targetBinding, params string[] matrixValues)
    {
        var expected = matrixValues.
            Select(value => $"          build = \"{value}\"")
            .Append($"    build = \"{targetBinding}\"");
        var actual = hcl.Split('\n')
            .Select(line => line.TrimEnd())
            .Where(line => line.TrimStart().StartsWith("build = ", StringComparison.Ordinal));
        CollectionAssert.AreEqual(expected.ToArray(), actual.ToArray());
    }
}
