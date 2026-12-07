using BuildCharts.Tool.Chart;
using BuildCharts.Tool.Configuration;
using BuildCharts.Tool.Configuration.Models;
using BuildCharts.Tool.Generate;
using BuildCharts.Tool.Plugins;
using McMaster.Extensions.CommandLineUtils;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace BuildCharts.Tool.Commands;

[Command(
    Name = "generate",
    Description = "Generate build using declarative metadata",
    ExtendedHelpText = @"
Environment variables:
  DOCKER_CONFIG                  Override path to Docker config."
)]
public class GenerateCommand
{
    [Option("--use-inline-dockerfiles", Description = "Use inlined dockerfiles instead of referencing external Dockerfiles.")]
    public bool UseInlineDockerFile { get; set; } = false;

    [Option("--ignore-lock", Description = "Ignore the chart lock file when validating chart digests.")]
    public bool IgnoreLockFile { get; set; } = false;

    [Option("--verbose", Description = "Enable verbose logging for generators and plugins.")]
    public bool Verbose { get; set; } = false;

    private readonly DockerHclGenerator _dockerHclGenerator = new();
    private readonly ChartManager _chartManager;

    public GenerateCommand(ChartManager chartManager)
    {
        _chartManager = chartManager;
    }

    public async Task<int> OnExecuteAsync(CommandLineApplication app, CancellationToken ct)
    {
        try
        {
            if (Directory.Exists(".buildcharts"))
            {
                Directory.Delete(".buildcharts", true);
            }

            if (Verbose)
            {
                Environment.SetEnvironmentVariable("BUILDSCHARTS_VERBOSE", "1");
            }

            if (!File.Exists(ConfigurationManager.CHART_CONFIG_PATH))
            {
                Console.Error.WriteLine($"Error: Could not find {ConfigurationManager.CHART_CONFIG_PATH}. Run this command from the repository root.");
                return 1;
            }
          
            var useLockFile = File.Exists(ConfigurationManager.CHART_LOCK_PATH) && !IgnoreLockFile;

            var (_, buildConfig) = await ConfigurationManager.ReadBuildConfigAsync(ct);
            var (_, chartConfig) = await ConfigurationManager.ReadChartConfigAsync(ct);
            var (_, chartLock) = useLockFile ? await ConfigurationManager.ReadChartLockAsync(ct) : (null, new ChartLock());

            await ChartValidator.ValidateConfigAsync(buildConfig, chartConfig);
            await ChartValidator.ValidateLockFileAsync(chartConfig, chartLock, useLockFile, ct);

            Console.WriteLine("Pulling charts...");
            await _chartManager.UpdateAsync(chartConfig, chartLock, useLockFile: useLockFile, updateChartLockFile: false, ct: ct);

            if (UseInlineDockerFile)
            {
                await ChartValidator.ValidateConfigAsync(buildConfig, chartConfig, useInlineDockerFile: true);
            }

            var plugins = PluginManager.LoadPlugins(buildConfig.Plugins);
            foreach (var plugin in plugins)
            {
                Console.WriteLine("");
                Console.WriteLine($"\u001b[2mRunning plugin: {plugin.Name}\u001b[22m");
                await plugin.OnBeforeGenerateAsync(buildConfig, ct);
                Console.WriteLine($"\u001b[2mPlugin complete: {plugin.Name}\u001b[22m");
            }

            var hclStringBuilder = await _dockerHclGenerator.GenerateAsync(buildConfig, chartConfig, UseInlineDockerFile);

            foreach (var plugin in plugins)
            {
                await plugin.OnAfterGenerateAsync(buildConfig, chartConfig, hclStringBuilder, ct);
            }

            await File.WriteAllTextAsync(Path.Join(".buildcharts", "docker-bake.hcl"), hclStringBuilder.ToString(), ct);

            Console.WriteLine("");
            Console.WriteLine("✅ Generated files:");
            Console.WriteLine("   • \u001b[2m.buildcharts/docker-bake.hcl\u001b[22m");
            Console.WriteLine("");

            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 1;
        }
    }
}
