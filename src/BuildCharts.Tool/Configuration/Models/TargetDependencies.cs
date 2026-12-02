using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

namespace BuildCharts.Tool.Configuration.Models;

/// <summary>Resolves source keys and Bake target names before emitting target contexts.</summary>
public static class TargetDependencies
{
    public sealed record Target(string Source, TargetDefinition Definition, string Name, Dictionary<string, string> Contexts);

    public static List<Target> Resolve(BuildConfig config)
    {
        var targets = CreateTargets(config);
        var builds = targets.Where(target => target.Definition.Type == "build").ToList();
        var expandedNames = targets.ToDictionary(target => target, target => ExpandedNames(config, target).ToList());
        var sources = targets.ToLookup(target => target.Source, StringComparer.Ordinal);
        var concreteNames = targets.SelectMany(target => expandedNames[target].Select(name => (Target: target, Name: name))).ToLookup(candidate => candidate.Name, StringComparer.Ordinal);
        var baseNames = targets.ToLookup(target => target.Name, StringComparer.Ordinal);
        var edges = targets.ToDictionary(target => target, _ => new List<Target>());
        foreach (var target in targets)
        {
            if (target.Definition.Type != "build" && !target.Contexts.ContainsKey("build"))
            {
                if (builds.Count > 1 && target.Definition.DependsOn.Count == 0 && !target.Contexts.Values.Any(value => value.StartsWith("target:", StringComparison.Ordinal)))
                {
                    throw Invalid($"Target '{target.Source}' has ambiguous build wiring. Set depends_on.build or with.contexts.build explicitly.");
                }
            }
            foreach (var (key, value) in target.Contexts.ToList())
            {
                if (string.Equals(key, "chartfiles", StringComparison.OrdinalIgnoreCase))
                {
                    throw Invalid($"Target '{target.Source}' context '{key}' is reserved.");
                }
                if (string.IsNullOrWhiteSpace(key) || !(char.IsLetter(key[0]) || key[0] == '_') || !key.All(character => char.IsLetterOrDigit(character) || character == '_'))
                {
                    throw Invalid($"Target '{target.Source}' context '{key}' must be a valid HCL identifier.");
                }
                if (string.IsNullOrWhiteSpace(value))
                {
                    throw Invalid($"Target '{target.Source}' context '{key}' must not be empty.");
                }
                if (!value.StartsWith("target:", StringComparison.Ordinal))
                {
                    continue;
                }
                var reference = value[7..];
                var sourceMatches = sources[reference].ToList();
                var matches = sourceMatches.Count > 0
                    ? sourceMatches.SelectMany(candidate => expandedNames[candidate].Select(name => (Target: candidate, Name: name))).ToList()
                    : concreteNames[reference].ToList();
                if (matches.Count == 0)
                {
                    matches = baseNames[reference].SelectMany(candidate => expandedNames[candidate].Select(name => (Target: candidate, Name: name))).ToList();
                }
                if (matches.Count != 1)
                {
                    throw Invalid($"Target '{target.Source}' context '{key}' references {(matches.Count == 0 ? "unknown" : "ambiguous")} target '{reference}'. Use a unique source key or concrete Bake target name. Candidates: {string.Join(", ", matches.Select(match => match.Name))}.");
                }
                target.Contexts[key] = $"target:{matches[0].Name}";
                edges[target].Add(matches[0].Target);
            }
        }
        // Explicit stages upstream of build must stay roots rather than inherit a back edge.
        if (builds.Count == 1)
        {
            var upstreamOfBuild = new HashSet<Target>();
            void CollectUpstream(Target target)
            {
                if (upstreamOfBuild.Add(target))
                {
                    foreach (var upstream in edges[target])
                    {
                        CollectUpstream(upstream);
                    }
                }
            }
            CollectUpstream(builds[0]);
            foreach (var target in targets.Where(target => !upstreamOfBuild.Contains(target) && !target.Contexts.ContainsKey("build")))
            {
                var namesOfBuild = expandedNames[builds[0]];
                if (namesOfBuild.Count != 1)
                {
                    throw Invalid($"Target '{target.Source}' has ambiguous build wiring. Set an explicit context using a concrete Bake target name: {string.Join(", ", namesOfBuild)}.");
                }
                target.Contexts["build"] = $"target:{namesOfBuild[0]}";
                edges[target].Add(builds[0]);
            }
        }
        var visited = new HashSet<Target>();
        var active = new HashSet<Target>();
        void Visit(Target target)
        {
            if (active.Contains(target))
            {
                throw Invalid($"Dependency cycle detected at target '{target.Source}' ({target.Name}).");
            }
            if (!visited.Add(target))
            {
                return;
            }
            active.Add(target);
            foreach (var upstream in edges[target])
            {
                Visit(upstream);
            }
            active.Remove(target);
        }
        foreach (var target in targets)
        {
            Visit(target);
        }
        return targets;
    }

    private static List<Target> CreateTargets(BuildConfig config)
    {
        var definitions = config.Targets.SelectMany(pair => pair.Value.Select(definition => (Source: pair.Key, Definition: definition))).ToList();
        var typeCounts = definitions.GroupBy(item => item.Definition.Type, StringComparer.OrdinalIgnoreCase).ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var targets = new List<Target>();
        foreach (var (source, definition) in definitions)
        {
            var type = definition.Type;
            var name = typeCounts[type] == 1
                ? type.ToLowerInvariant()
                : $"{type}__{source.Replace("\\", "/").TrimEnd('/').Replace("/", "-").Replace(".", "-")}".ToLowerInvariant();
            var original = name;
            var suffix = 1;
            while (!names.Add(name))
            {
                name = $"{original}-{suffix++}";
            }
            var contexts = config.Types.TryGetValue(type, out var typeDefinition)
                ? new Dictionary<string, string>(typeDefinition.Contexts, StringComparer.Ordinal)
                : new Dictionary<string, string>(StringComparer.Ordinal);
            if (definition.With.TryGetValue("contexts", out var rawContexts))
            {
                foreach (var (key, value) in ReadContexts(rawContexts))
                {
                    contexts[key] = value;
                }
            }
            foreach (var (key, value) in definition.DependsOn)
            {
                if (definition.With.TryGetValue("contexts", out var explicitContexts) && ReadContexts(explicitContexts).ContainsKey(key))
                {
                    throw Invalid($"Target '{source}' defines context '{key}' in both depends_on and contexts.");
                }
                contexts[key] = $"target:{value}";
            }
            targets.Add(new Target(source, definition, name, contexts));
        }

        return targets;
    }

    public static Dictionary<string, string> ReadContexts(object rawContexts)
    {
        if (rawContexts is not IDictionary mapping)
        {
            throw Invalid("with.contexts must be a mapping.");
        }
        var result = new Dictionary<string, string>();
        foreach (DictionaryEntry entry in mapping)
        {
            if (entry.Key is not string key || entry.Value is not string value)
            {
                throw Invalid("with.contexts must map string names to string values.");
            }
            result.Add(key, value);
        }
        return result;
    }

    private static IEnumerable<string> ExpandedNames(BuildConfig config, Target target)
    {
        IEnumerable<string> names = [target.Name];
        if (config.Types.TryGetValue(target.Definition.Type, out var type))
        {
            foreach (var axis in type.Matrix.OrderBy(axis => axis.Key, StringComparer.OrdinalIgnoreCase))
            {
                var values = axis.Value?.Where(value => !string.IsNullOrWhiteSpace(value)).Distinct(StringComparer.OrdinalIgnoreCase).ToList() ?? [];
                if (values.Count > 0)
                {
                    names = names.SelectMany(name => values.Select(value => $"{name}_{value}")).ToList();
                }
            }
        }
        return names;
    }

    private static InvalidOperationException Invalid(string message) => new($"Invalid build.yml - {message}");
}
