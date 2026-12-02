using Semver;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace BuildCharts.Tool.Chart;

/// <summary>Helm (Masterminds SemVer) constraint syntax and prerelease filtering.</summary>
public sealed class ChartVersionConstraint
{
    private const string VersionPattern = @"v?(?:[0-9]+|[xX*])(?:\.(?:[0-9]+|[xX*])){0,2}(?:-[0-9A-Za-z.-]+)?(?:\+[0-9A-Za-z.-]+)?";
    private static readonly Regex ComparatorPattern = new($@"\G\s*(?<operator>!=|>=|=>|<=|=<|~>|=|>|<|~|\^)?\s*(?<version>{VersionPattern})(?:\s*,\s*(?=\S)|\s+|$)", RegexOptions.CultureInvariant);
    private readonly List<List<Comparator>> _groups;

    private ChartVersionConstraint(List<List<Comparator>> groups, string exactVersion)
    {
        _groups = groups;
        ExactVersion = exactVersion;
    }

    public string ExactVersion { get; }
    public static string ToRegistryTag(string version) => version.Replace('+', '_');
    public static string FromRegistryTag(string tag) => tag?.Replace('_', '+');

    public static ChartVersionConstraint Parse(string constraint)
    {
        if (string.IsNullOrWhiteSpace(constraint))
        {
            throw new ArgumentException($"Invalid Helm version constraint '{constraint}'.");
        }

        var groups = new List<List<Comparator>>();
        foreach (var alternative in constraint.Split("||", StringSplitOptions.None))
        {
            var text = Regex.Replace(alternative.Trim(), $@"^({VersionPattern})\s+-\s+({VersionPattern})$", ">=$1 <=$2");
            var group = new List<Comparator>();
            var position = 0;
            while (position < text.Length)
            {
                var match = ComparatorPattern.Match(text, position);
                if (!match.Success || match.Index != position)
                {
                    throw new ArgumentException($"Invalid Helm version constraint '{constraint}'.");
                }

                group.Add(ParseComparator(match.Groups["operator"].Value, match.Groups["version"].Value, constraint));
                position += match.Length;
            }

            if (group.Count == 0)
            {
                throw new ArgumentException($"Invalid Helm version constraint '{constraint}'.");
            }

            groups.Add(group);
        }

        var exact = Regex.IsMatch(constraint.Trim(), @"^v?[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z.-]+)?(?:\+[0-9A-Za-z.-]+)?$")
            ? constraint.Trim()
            : null;
        return new ChartVersionConstraint(groups, exact);
    }

    public bool Matches(string version)
    {
        if (!TryParseVersion(version, out var parsed))
        {
            return false;
        }

        return _groups.Any(group => (!parsed.IsPrerelease || group.Any(c => c.Version.IsPrerelease)) && group.All(c => c.Matches(parsed)));
    }

    public bool MatchesLockedVersion(string version) => ExactVersion != null
        ? string.Equals(ExactVersion, version, StringComparison.Ordinal)
        : Matches(version);

    public string SelectHighest(IEnumerable<string> registryTags, string constraint)
    {
        var result = registryTags.Select(FromRegistryTag)
            .Where(version => SemVersion.TryParse(version, SemVersionStyles.Strict, out _))
            .Where(Matches)
            .Select(version => (Version: version, Parsed: SemVersion.Parse(version, SemVersionStyles.Strict)))
            .OrderByDescending(x => x.Parsed, SemVersion.PrecedenceComparer)
            .ThenBy(x => x.Version, StringComparer.Ordinal)
            .FirstOrDefault();
        return result.Version ?? throw new InvalidOperationException($"No chart version matches Helm constraint '{constraint}'.");
    }

    private static bool TryParseVersion(string version, out SemVersion parsed) => SemVersion.TryParse(version, SemVersionStyles.AllowLowerV, out parsed);

    private static Comparator ParseComparator(string operation, string text, string constraint)
    {
        var core = text.TrimStart('v').Split('-', '+')[0].Split('.');
        var precision = Array.FindIndex(core, part => part is "*" or "x" or "X");
        precision = precision < 0 ? core.Length : precision;
        if (core.Skip(precision).Any(part => part is not ("*" or "x" or "X")))
        {
            throw new ArgumentException($"Invalid Helm version constraint '{constraint}'.");
        }

        var suffix = text.TrimStart('v')[string.Join('.', core).Length..];
        var normalized = string.Join('.', Enumerable.Range(0, 3).Select(i => i < precision ? core[i] : "0")) + suffix;
        if (!TryParseVersion(normalized, out var version))
        {
            throw new ArgumentException($"Invalid Helm version constraint '{constraint}'.");
        }

        return new Comparator(operation, version, precision);
    }

    private sealed record Comparator(string Operation, SemVersion Version, int Precision)
    {
        public bool Matches(SemVersion candidate)
        {
            var comparison = candidate.ComparePrecedenceTo(Version);
            var sameMajor = candidate.Major == Version.Major;
            var sameMinor = sameMajor && candidate.Minor == Version.Minor;
            var samePatch = sameMinor && candidate.Patch == Version.Patch;
            var samePrefix = Precision switch { 0 => true, 1 => sameMajor, 2 => sameMinor, _ => comparison == 0 };
            var tildeUpperBound = Precision switch
            {
                0 => true,
                1 => sameMajor,
                3 when Version.Major == 0 && Version.Minor == 0 && Version.Patch == 0 => true,
                _ => sameMinor,
            };
            var caretUpperBound = Precision switch
            {
                0 => samePatch,
                _ when Version.Major > 0 || Precision == 1 => sameMajor,
                _ when Version.Minor > 0 || Precision == 2 => sameMinor,
                _ => samePatch,
            };
            return Operation switch
            {
                "" or "=" => Precision < 3 ? comparison >= 0 && samePrefix : comparison == 0,
                "!=" => Precision switch
                {
                    1 => !sameMajor,
                    2 => !sameMinor || !string.Equals(candidate.Prerelease, Version.Prerelease, StringComparison.Ordinal),
                    _ => comparison != 0,
                },
                ">=" or "=>" => comparison >= 0,
                "<" => comparison < 0,
                ">" => Precision switch
                {
                    0 => comparison > 0,
                    1 => candidate.Major > Version.Major,
                    2 => candidate.Major > Version.Major || (sameMajor && candidate.Minor > Version.Minor),
                    _ => comparison > 0,
                },
                "<=" or "=<" => Precision switch
                {
                    0 => sameMinor,
                    1 or 2 => comparison <= 0 || samePrefix,
                    _ => comparison <= 0,
                },
                "~" or "~>" => comparison >= 0 && tildeUpperBound,
                "^" => comparison >= 0 && caretUpperBound,
                _ => false,
            };
        }
    }
}
