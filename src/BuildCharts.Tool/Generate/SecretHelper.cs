using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace BuildCharts.Tool.Generate;

internal static class SecretHelper
{
    public static bool IsValidDescriptor(string descriptor)
    {
        if (string.IsNullOrWhiteSpace(descriptor) || descriptor.Any(char.IsControl))
        {
            return false;
        }

        // Bake uses CSV fields. A quoted option such as "src=files/a,b" is one field.
        const string csvField = """
            [^",]+|"(?:[^"]|"")*"
            """;
        var fields = Regex.Matches(descriptor, csvField).Select(match => match.Value).ToArray();
        if (string.Join(',', fields) != descriptor)
        {
            return false;
        }

        var options = new Dictionary<string, string>();
        foreach (var field in fields)
        {
            var option = field.StartsWith('"') ? field[1..^1] : field;
            var pair = option.Split('=', 2);
            if (pair.Length != 2)
            {
                return false;
            }

            var key = pair[0] == "source" ? "src" : pair[0];
            if (key is not ("id" or "type" or "env" or "src") || !options.TryAdd(key, pair[1]))
            {
                return false;
            }
        }

        if (!options.TryGetValue("id", out var id) || !Regex.IsMatch(id, @"^[A-Za-z0-9_.-]+$"))
        {
            return false;
        }

        var type = options.GetValueOrDefault("type");
        var source = options.GetValueOrDefault("src");
        if (options.TryGetValue("env", out var variableName))
        {
            if (source != null || (type != null && type != "env"))
            {
                return false;
            }
            type = "env";
            source = variableName;
        }

        // Both env=NAME and type=env,src=NAME name an environment variable.
        if (type == "env")
        {
            return source != null && Regex.IsMatch(source, @"^[A-Za-z_][A-Za-z0-9_]*$");
        }
        return (type is null or "file") && !string.IsNullOrWhiteSpace(source);
    }
}
