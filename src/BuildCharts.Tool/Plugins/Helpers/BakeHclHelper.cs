using System;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace BuildCharts.Tool.Plugins.Helpers;

public static class BakeHclHelper
{
    private static readonly Regex TargetRegex = new(@"(?m)^target\s+""([^""]+)""\s*\{");
    private static readonly Regex TestStageRegex = new(@"""target\.stage""\s*=\s*""test""");
    private static readonly Regex ArgsRegex = new(@"(?m)^\s*args\s*=\s*\{");

    /// <summary>
    /// Adds DOCKER_HOST and TESTCONTAINERS_HOST_OVERRIDE args to test targets and stages
    /// and maps host.docker.internal to the detected Docker host gateway IP.
    /// Modifies the supplied StringBuilder in place.
    /// </summary>
    public static void AddExtraHosts(StringBuilder sb, string testcontainersHostOverride, string hostGatewayIp)
    {
        ArgumentNullException.ThrowIfNull(sb);

        var text = sb.ToString();
        var dockerHost = new UriBuilder("tcp", testcontainersHostOverride, 2375).Uri.GetLeftPart(UriPartial.Authority);
        var updated = false;

        // Patch from the last target so earlier positions stay valid.
        foreach (var target in TargetRegex.Matches(text).Reverse())
        {
            var name = target.Groups[1].Value;
            var open = target.Index + target.Length - 1;
            var close = FindClosingDelimiter(text, open, '{', '}');
            if (close < 0)
            {
                throw new InvalidOperationException($"Malformed HCL: unmatched braces in target \"{name}\".");
            }

            var body = text[open..close];
            var isTest = name.Equals("test", StringComparison.OrdinalIgnoreCase) || TestStageRegex.IsMatch(body);
            if (!isTest)
            {
                continue;
            }

            var args = ArgsRegex.Match(body);
            if (!args.Success)
            {
                throw new InvalidOperationException($"Expected an existing `args = {{ ... }}` block in target \"{name}\".");
            }

            if (body.Contains("extra-hosts =", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Malformed HCL: extra-hosts already exists in target \"{name}\".");
            }

            var argsOpen = open + args.Index + args.Length - 1;
            var argsClose = FindClosingDelimiter(text, argsOpen, '{', '}');
            var argsBody = text[argsOpen..argsClose];

            // Keep existing overrides and add only missing arguments.
            string Arg(string key, string value) => Regex.IsMatch(argsBody, $@"(?m)^\s*{key}\s*=") ? "" : $"  {key} = \"{value}\"\n  ";

            // Insert at the later position first so argsClose stays valid.
            sb.Insert(close, $"  extra-hosts = {{\n    \"host.docker.internal\" = \"{hostGatewayIp}\"\n  }}\n");
            sb.Insert(argsClose, Arg("DOCKER_HOST", dockerHost) + Arg("TESTCONTAINERS_HOST_OVERRIDE", testcontainersHostOverride));
            updated = true;
        }

        if (!updated)
        {
            Console.WriteLine("Skipped updating docker-bake.hcl due to missing test target.");
        }
    }

    /// <summary>
    /// Adds a secret to target "_common", creating its secret list if needed.
    /// Preserves existing secrets and skips an identical entry.
    /// Modifies the supplied StringBuilder in place.
    /// </summary>
    public static void AddSecret(StringBuilder builder, string secret)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var text = Regex.Replace(builder.ToString(), @"""(?:\\.|[^""\\])*""|#[^\r\n]*|//[^\r\n]*|/\*[\s\S]*?\*/", match => match.Value.StartsWith('"') ? match.Value : Regex.Replace(match.Value, @"[^\r\n]", " "));
        var target = Regex.Match(text, "(?m)^target\\s+\"_common\"\\s*\\{");
        if (!target.Success)
        {
            throw new InvalidOperationException("Could not find target \"_common\".");
        }
        var open = target.Index + target.Length - 1;
        var close = FindClosingDelimiter(text, open, '{', '}');
        if (close < 0)
        {
            throw new InvalidOperationException("Malformed HCL secret target.");
        }
        var block = text[(open + 1)..close];
        var attribute = Regex.Match(block, @"(?m)^\s*secret\s*=\s*\[");
        if (!attribute.Success)
        {
            builder.Insert(close, "  secret = [\n" + Quote(secret) + "\n  ]\n");
            return;
        }
        var arrayOpen = open + 1 + attribute.Index + attribute.Length - 1;
        var arrayClose = FindClosingDelimiter(text, arrayOpen, '[', ']');
        if (arrayClose < 0 || arrayClose > close)
        {
            throw new InvalidOperationException("Malformed HCL secret target.");
        }
        var existing = text[(arrayOpen + 1)..arrayClose];
        if (existing.Contains(Quote(secret).Trim(), StringComparison.Ordinal))
        {
            return;
        }
        var separator = string.IsNullOrWhiteSpace(existing) || existing.TrimEnd().EndsWith(',') ? string.Empty : ",";
        builder.Insert(arrayClose, separator + "\n" + Quote(secret) + "\n  ");
    }

    public static int FindClosingDelimiter(string text, int open, char opening, char closing)
    {
        var depth = 0;
        var quoted = false;
        for (var i = open; i < text.Length; i++)
        {
            if (quoted && text[i] == '\\')
            {
                i++;
                continue;
            }
            if (text[i] == '"')
            {
                quoted = !quoted;
            }
            if (quoted)
            {
                continue;
            }
            if (text[i] == opening)
            {
                depth++;
            }
            else if (text[i] == closing && --depth == 0)
            {
                return i;
            }
        }
        return -1;
    }

    private static string Quote(string secret)
    {
        return "    \"" + secret.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }
}
