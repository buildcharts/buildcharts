using BuildCharts.Tool.Configuration.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace BuildCharts.Tool.Generate;

public class DockerHclGenerator
{
    public async Task<StringBuilder> GenerateAsync(BuildConfig buildConfig, ChartConfig chartConfig, bool useInlineDockerFile)
    {
        var resolvedTargets = TargetDependencies.Resolve(buildConfig);
        var sb = new StringBuilder();

        // Emit variables block.
        foreach (var (key, definition) in buildConfig.Variables)
        {
            var name = key.ToUpperInvariant();
            if (!string.IsNullOrEmpty(definition.Default))
            {
                sb.AppendLine($"variable \"{name}\" {{");
                sb.AppendLine($"  default = \"{Escape(definition.Default)}\"");
                sb.AppendLine("}");
            }
            else
            {
                sb.AppendLine($"variable \"{name}\" {{}}");
            }
        }

        sb.AppendLine();

        // Emit common target.
        sb.AppendLine("target \"_common\" {");
        sb.AppendLine("  args = {");

        foreach (var param in buildConfig.Variables)
        {
            var name = param.Key.ToUpperInvariant();
            sb.AppendLine($"    {name} = \"${{{name}}}\"");
        }

        sb.AppendLine("  }");
        sb.AppendLine("}\n");

        // Emit targets as matrix per type.
        var groupedTargetsByType = resolvedTargets
            .GroupBy(target => target.Definition.Type)
            .ToList();

        foreach (var targetGroup in groupedTargetsByType)
        {
            var type = targetGroup.Key;
            var chartAlias = chartConfig.Dependencies.FirstOrDefault(d => string.Equals(d.Alias, type, StringComparison.OrdinalIgnoreCase))?.Name;
            var chartDirectory = $"./.buildcharts/{chartAlias}";
            var targets = targetGroup.Select(target => new TargetItem(target.Source, target.Definition, target.Name, ExtractArgs(target.Definition.With), target.Contexts)).ToList();
            if (chartAlias != null && HasBundledFiles(chartDirectory))
            {
                foreach (var item in targets)
                {
                    item.Contexts.Add("chartfiles", chartDirectory);
                }
            }
            var typeMatrix = CollectTypeMatrix(buildConfig, type);

            var argKeys = CollectArgKeys(targets);

            var hasArgs = argKeys.Count > 0;
            var hasTags = targets.Any(x => x.Definition.With.ContainsKey("tags"));
            var hasAllow = targets.Any(x => x.Definition.With.ContainsKey("allow"));
            var hasDockerfile = targets.Any(x => x.Definition.With.ContainsKey("dockerfile"));
            var hasOutput = targets.Any(x => x.Definition.With.ContainsKey("output"));
            var hasTypeMatrix = typeMatrix.Count > 0;
            var matrixSuffix = string.Join("_", typeMatrix.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).Select(k => $"${{{k}}}"));

            sb.AppendLine($"target \"{type}\" {{");
            sb.AppendLine($"  inherits = [\"_common\"]");
            sb.AppendLine($"  target = \"{type}\"");

            if (hasTypeMatrix)
            {
                sb.AppendLine($"  name = \"${{item.name}}_{matrixSuffix}\"");
            }
            else
            {
                sb.AppendLine($"  name = \"${{item.name}}\"");
            }

            sb.AppendLine("  context = \".\"");

            // Emit output.
            if (hasOutput)
            {
                sb.AppendLine("  output = item.output");
            }
            else if (type == "build")
            {
                sb.AppendLine("  output = [\"type=cacheonly,mode=max\"]");
            }
            else if (type == "docker")
            {
                sb.AppendLine("  output = [\"type=docker\"]");
            }
            else
            {
                sb.AppendLine("  output = [");
                sb.AppendLine("    \"type=cacheonly,mode=max\",");
                sb.AppendLine($"    \"type=local,dest=.buildcharts/output/{type}\"");
                sb.AppendLine("  ]");
            }

            // Emit targets in type matrix.
            sb.AppendLine("  matrix = {");
            sb.AppendLine("    item = [");

            foreach (var item in targets)
            {
                var targetName = item.Name;

                sb.AppendLine("      {");
                sb.AppendLine($"        name = \"{targetName}\",");
                sb.AppendLine($"        src  = \"{item.Key}\"");

                // Emit output in matrix.
                if (hasOutput)
                {
                    var outputs = ExtractOutput(item.Definition.With, type).Select(output => $"\"{Escape(output)}\"");
                    sb.AppendLine($"        output = [{string.Join(",", outputs)}]");
                }

                // Emit args in matrix.
                if (hasArgs)
                {
                    foreach (var argKey in argKeys)
                    {
                        sb.AppendLine($"        {argKey} = \"{FormatArgValue(item.Args, argKey)}\"");
                    }
                }

                // Emit tags in matrix.
                if (hasTags)
                {
                    if (item.Definition.With.TryGetValue("tags", out var rawTags) && rawTags is List<object> tagList)
                    {
                        var tags = tagList.Cast<string>().Select(t => $"\"{t}\"");
                        sb.AppendLine($"        tags = [{string.Join(",", tags)}]");
                    }
                    else
                    {
                        sb.AppendLine($"        tags = []");
                    }
                }

                // Emit allow in matrix.
                if (hasAllow)
                {
                    if (item.Definition.With.TryGetValue("allow", out var rawAllows) && rawAllows is List<object> allowList)
                    {
                        var allows = allowList.Cast<string>().Select(t => $"\"{t}\"");
                        sb.AppendLine($"        allow = [{string.Join(",", allows)}]");
                    }
                    else
                    {
                        sb.AppendLine($"        allow = []");
                    }
                }

                // Each item owns its complete context map, including type defaults.
                sb.AppendLine("        contexts = {");
                foreach (var (contextKey, contextValue) in item.Contexts.OrderBy(context => context.Key, StringComparer.Ordinal))
                {
                    sb.AppendLine($"          {contextKey} = \"{Escape(contextValue)}\"");
                }
                sb.AppendLine("        }");

                // Emit dockerfile in matrix.
                if (hasDockerfile)
                {
                    if (item.Definition.With.TryGetValue("dockerfile", out var dockerfileValue))
                    {
                        sb.AppendLine($"        dockerfile = \"{dockerfileValue}\"");
                    }
                    else
                    {
                        sb.AppendLine($"        dockerfile = \"./.buildcharts/{chartAlias}/Dockerfile\"");
                    }
                }

                sb.AppendLine("      },");
            }

            sb.AppendLine("    ]");

            // Emit new matrix.
            if (hasTypeMatrix)
            {
                foreach (var axis in typeMatrix.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase))
                {
                    var values = axis.Value.Select(v => $"\"{v}\"");
                    sb.AppendLine($"    {axis.Key} = [{string.Join(", ", values)}]");
                }
            }

            sb.AppendLine("  }");

            // Emit args.
            sb.AppendLine("  args = {");
            sb.AppendLine("    BUILDCHARTS_SRC = item.src");
            sb.AppendLine("    BUILDCHARTS_TYPE = \"" + type + "\"");
            if (hasArgs)
            {
                foreach (var argKey in argKeys)
                {
                    sb.AppendLine($"    {argKey.ToUpperSnakeCaseInvariant()} = \"${{item.{argKey}}}\"");
                }
            }

            if (hasTypeMatrix)
            {
                foreach (var axis in typeMatrix.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase))
                {
                    var axisKey = axis.Key.ToUpperSnakeCaseInvariant();
                    sb.AppendLine($"    {axisKey} = \"${{{axis.Key}}}\"");
                }
            }

            sb.AppendLine("  }");

            // Emit tags.
            if (hasTags)
            {
                sb.AppendLine("  tags = \"${item.tags}\"");
            }

            sb.AppendLine("  contexts = item.contexts");

            // Emit allow.
            if (hasAllow)
            {
                sb.AppendLine("  allow = \"${item.allow}\"");
            }

            if (useInlineDockerFile && !hasDockerfile)
            {
                var dockerfilePath = $".buildcharts/{chartAlias}/Dockerfile";
                if (!File.Exists(dockerfilePath))
                {
                    throw new FileNotFoundException($"Missing Dockerfile: {dockerfilePath}");
                }

                var dockerfileContent = await File.ReadAllTextAsync(dockerfilePath);
                sb.AppendLine("  dockerfile-inline = <<EOF");
                sb.AppendLine(dockerfileContent.TrimEnd());
                sb.AppendLine("EOF");
            }
            else
            {
                if (hasDockerfile)
                {
                    sb.AppendLine("  dockerfile = \"${item.dockerfile}\"");
                }
                else
                {
                    sb.AppendLine($"  dockerfile = \"./.buildcharts/{chartAlias}/Dockerfile\"");
                }
            }

            sb.AppendLine("}\n");
        }

        sb.AppendLine("group \"default\" {");
        sb.AppendLine($"  targets = [{string.Join(", ", groupedTargetsByType.GroupBy(x => x.Key).Select(x => $"\"{x.Key}\""))}]");
        sb.AppendLine("}");

        return sb;
    }

    private static bool HasBundledFiles(string directory)
    {
        return Directory.Exists(directory) && Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(directory, path).Replace('\\', '/'))
            .Any(path => path is not ("Dockerfile" or "Chart.yaml" or "Chart.lock" or "values.yaml" or "values.schema.json" or ".helmignore" or ".dockerignore")
                && !path.StartsWith("templates/", StringComparison.Ordinal) && !path.StartsWith("charts/", StringComparison.Ordinal));
    }

    private static List<string> CollectArgKeys(IEnumerable<TargetItem> targets)
    {
        return targets
            .SelectMany(t => t.Args.Keys)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static Dictionary<string, object> ExtractArgs(IReadOnlyDictionary<string, object> with)
    {
        if (with.TryGetValue("args", out var rawArgs) && rawArgs is Dictionary<object, object> args)
        {
            return args.ToDictionary(k => k.Key.ToString(), v => v.Value);
        }

        return [];
    }

    private static IEnumerable<string> ExtractOutput(IReadOnlyDictionary<string, object> with, string type)
    {
        if (!with.TryGetValue("output", out var rawOutput))
        {
            return type switch
            {
                "build" => ["type=cacheonly,mode=max"],
                "docker" => ["type=docker"],
                _ => ["type=cacheonly,mode=max", $"type=local,dest=.buildcharts/output/{type}"],
            };
        }

        if (rawOutput is not IEnumerable<object> outputs || outputs.Any(output => output is not string))
        {
            return [];
        }

        return outputs.Cast<string>();
    }

    private static string FormatArgValue(IReadOnlyDictionary<string, object> args, string key)
    {
        if (!args.TryGetValue(key, out var value) || value is null)
        {
            return string.Empty;
        }

        if (value is string s)
        {
            return Convert.ToString(s, CultureInfo.InvariantCulture) ?? string.Empty;
        }

        if (value is not IEnumerable<object> list)
        {
            return Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
        }

        var items = list
            .Select(v => Convert.ToString(v, CultureInfo.InvariantCulture))
            .Where(s => !string.IsNullOrEmpty(s));
        return string.Join(",", items);
    }

    private static string Escape(string value) =>
        value
            .Replace("\\", "\\\\")
            .Replace("\"", "\\\"");

    private static Dictionary<string, List<string>> CollectTypeMatrix(BuildConfig buildConfig, string type)
    {
        if (!buildConfig.Types.TryGetValue(type, out var typeMatrix) || typeMatrix?.Matrix == null)
        {
            return [];
        }

        var normalized = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var axis in typeMatrix.Matrix)
        {
            var values = axis.Value?
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList() ?? [];

            if (values.Count > 0)
            {
                normalized[axis.Key] = values;
            }
        }

        return normalized;
    }

    private record TargetItem(string Key, TargetDefinition Definition, string Name, Dictionary<string, object> Args, Dictionary<string, string> Contexts);
}
