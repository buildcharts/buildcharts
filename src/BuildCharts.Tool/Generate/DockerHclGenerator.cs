using BuildCharts.Tool.Configuration.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace BuildCharts.Tool.Generate;

public class DockerHclGenerator
{
    private readonly HashSet<string> _usedNames = [];

    public async Task<StringBuilder> GenerateAsync(BuildConfig buildConfig, ChartConfig chartConfig, bool useInlineDockerFile)
    {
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
        var groupedTargetsByType = buildConfig.Targets
            .SelectMany(kvp => kvp.Value.Select(def => new { kvp.Key, def }))
            .GroupBy(x => x.def.Type)
            .ToList();

        foreach (var targetGroup in groupedTargetsByType)
        {
            var type = targetGroup.Key;
            var chartAlias = chartConfig.Dependencies.FirstOrDefault(d => d.Alias.Equals(type, StringComparison.OrdinalIgnoreCase))?.Name;
            var targets = targetGroup.Select(x => new TargetItem(x.Key, x.def, ExtractArgs(x.def.With), ExtractContexts(x.def.With))).ToList();

            var typeMatrix = CollectTypeMatrix(buildConfig, type);
            var typeContexts = CollectTypeContexts(buildConfig, type);

            var argKeys = CollectArgKeys(targets);
            var contextKeys = CollectContextKeys(targets);

            var hasArgs = argKeys.Count > 0;
            var hasContexts = contextKeys.Count > 0;
            var hasTags = targets.Any(x => x.Definition.With.ContainsKey("tags"));
            var hasAllow = targets.Any(x => x.Definition.With.ContainsKey("allow"));
            var hasDockerfile = targets.Any(x => x.Definition.With.ContainsKey("dockerfile"));
            var hasOutput = targets.Any(x => x.Definition.With.ContainsKey("output"));
            var hasSecrets = targets.Any(x => x.Secrets.Length > 0);
            var hasTypeMatrix = typeMatrix.Count > 0;
            var hasTypeContexts = typeContexts.Count > 0;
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

            if (type == "build")
            {
                sb.AppendLine("  context = \".\"");
            }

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

            if (hasSecrets)
            {
                sb.AppendLine("  secret = item[\"with.secrets\"]");
            }

            // Emit targets in type matrix.
            sb.AppendLine("  matrix = {");
            sb.AppendLine("    item = [");

            foreach (var item in targets)
            {
                var targetName = CreateUniqueName(buildConfig, item.Key, type);

                sb.AppendLine("      {");
                sb.AppendLine($"        name = \"{targetName}\",");
                sb.AppendLine($"        src  = \"{item.Key}\"");

                if (hasSecrets)
                {
                    sb.AppendLine($"        \"with.secrets\" = [{string.Join(", ", item.Secrets.Select(QuoteLiteral))}]");
                }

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

                // Emit contexts in matrix.
                if (hasContexts)
                {
                    sb.AppendLine("        contexts = {");
                    foreach (var contextKey in contextKeys)
                    {
                        sb.AppendLine($"          {contextKey} = \"{Escape(FormatContextValue(item.Contexts, contextKey))}\"");
                    }

                    sb.AppendLine("        }");
                }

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

            // Emit contexts.
            sb.AppendLine("  contexts = {");
            if (type != "build") // Target build cannot link to itself.
            {
                sb.AppendLine("    build = \"target:build\"");
            }

            if (hasContexts)
            {
                foreach (var contextKey in contextKeys)
                {
                    sb.AppendLine($"    {contextKey} = \"${{item.contexts.{contextKey}}}\"");
                }
            }
            if (hasTypeContexts)
            {
                foreach (var (contextKey, contextValue) in typeContexts.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase))
                {
                    sb.AppendLine($"    {contextKey} = \"{Escape(contextValue)}\"");
                }
            }
            sb.AppendLine("  }");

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

    private static List<string> CollectArgKeys(IEnumerable<TargetItem> targets)
    {
        return targets
            .SelectMany(t => t.Args.Keys)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static List<string> CollectContextKeys(IEnumerable<TargetItem> targets)
    {
        return targets
            .SelectMany(t => t.Contexts.Keys)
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

    private static Dictionary<string, string> ExtractContexts(IReadOnlyDictionary<string, object> with)
    {
        if (with.TryGetValue("contexts", out var rawContexts) && rawContexts is Dictionary<object, object> contexts)
        {
            return contexts.ToDictionary(k => k.Key.ToString(), v => v.Value?.ToString() ?? string.Empty);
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

    private static string FormatContextValue(IReadOnlyDictionary<string, string> contexts, string key)
    {
        if (!contexts.TryGetValue(key, out var value) || value is null)
        {
            return string.Empty;
        }

        return value;
    }

    private static bool IsSecretDescriptor(string descriptor)
    {
        var options = ReadSecretOptions(descriptor);
        if (!options.TryGetValue("id", out var id) || !Regex.IsMatch(id, @"^[A-Za-z0-9_.-]+$"))
        {
            return false;
        }

        var type = options.GetValueOrDefault("type");
        var source = options.GetValueOrDefault("src");
        if (options.TryGetValue("env", out var variableName))
        {
            return source == null && (type is null or "env") && IsEnvironmentVariableName(variableName);
        }

        // With type=env, Bake reads src as a variable name. Otherwise src names a file.
        if (type == "env")
        {
            return IsEnvironmentVariableName(source);
        }
        return (type is null or "file") && !string.IsNullOrWhiteSpace(source);
    }

    private static bool IsEnvironmentVariableName(string name)
    {
        return name != null && Regex.IsMatch(name, @"^[A-Za-z_][A-Za-z0-9_]*$");
    }

    private static Dictionary<string, string> ReadSecretOptions(string descriptor)
    {
        // Match whole CSV fields so a quoted path such as "src=files/a,b" stays together.
        const string csvField = """
            [^",]+|"(?:[^"]|"")*"
            """;
        var fields = Regex.Matches(descriptor, csvField).Select(match => match.Value).ToArray();
        // Rejoining the matches exposes stray quotes and empty fields.
        if (descriptor.Any(char.IsControl) || string.Join(',', fields) != descriptor)
        {
            return [];
        }

        var options = new Dictionary<string, string>();
        foreach (var field in fields)
        {
            var option = field.StartsWith('"') ? field[1..^1] : field;
            var pair = option.Split('=', 2);
            if (pair.Length != 2)
            {
                return [];
            }

            var key = pair[0] == "source" ? "src" : pair[0];
            if (key is not ("id" or "type" or "env" or "src") || !options.TryAdd(key, pair[1]))
            {
                return [];
            }
        }
        return options;
    }

    private static string QuoteLiteral(string value)
    {
        return "\"" + Escape(value).Replace("${", "$${").Replace("%{", "%%{") + "\"";
    }

    private static string Escape(string value)
    {
        return value
            .Replace("\\", "\\\\")
            .Replace("\"", "\\\"");
    }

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

    private static Dictionary<string, string> CollectTypeContexts(BuildConfig buildConfig, string type)
    {
        if (!buildConfig.Types.TryGetValue(type, out var typeContexts) || typeContexts?.Contexts == null)
        {
            return [];
        }

        return new Dictionary<string, string>(typeContexts.Contexts, StringComparer.OrdinalIgnoreCase);
    }

    private string CreateUniqueName(BuildConfig buildConfig, string src, string type)
    {
        // Count how many targets share this type.
        var totalOfType = buildConfig.Targets
            .SelectMany(kvp => kvp.Value)
            .Count(def => def.Type.Equals(type, StringComparison.OrdinalIgnoreCase));

        // If there's only one, keep it short.
        if (totalOfType == 1)
        {
            return type.ToLowerInvariant();
        }

        // Normalize src (remove extension and sanitize path).
        var cleanSrc = src
            .Replace("\\", "/") // normalize slashes
            .TrimEnd('/')
            .Replace("/", "-")
            .Replace(".", "-");

        var name = $"{type}__{cleanSrc}".ToLowerInvariant();

        // Ensure uniqueness in case of collisions.
        var originalName = name;
        var counter = 1;

        while (!_usedNames.Add(name))
        {
            name = $"{originalName}-{counter++}";
        }

        return name;
    }
    private record TargetItem(string Key, TargetDefinition Definition, Dictionary<string, object> Args, Dictionary<string, string> Contexts)
    {
        public string[] Secrets { get; } = Definition.With.GetValueOrDefault("secrets") is IEnumerable<object> entries
            ? entries.OfType<string>().Where(IsSecretDescriptor).ToArray()
            : [];
    }
}
