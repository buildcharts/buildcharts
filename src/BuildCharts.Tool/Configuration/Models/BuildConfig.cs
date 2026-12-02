using System.Collections.Generic;

namespace BuildCharts.Tool.Configuration.Models;

public class BuildConfig
{
    public string Version { get; set; }
    public Dictionary<string, VariableDefinition> Variables { get; set; } = [];
    public List<string> Plugins { get; set; } = [];
    public Dictionary<string, List<TargetDefinition>> Targets { get; set; } = [];
    public Dictionary<string, TypeMatrixDefinition> Types { get; set; } = [];
}

public class VariableDefinition
{
    public string Default { get; set; } = string.Empty;
}

public class TargetDefinition
{
    public string Type { get; set; }
    [YamlDotNet.Serialization.YamlMember(Alias = "depends_on", ApplyNamingConventions = false)]
    public Dictionary<string, string> DependsOn { get; set; } = [];
    public Dictionary<string, object> With { get; set; } = new();
}

public class TypeMatrixDefinition
{
    public Dictionary<string, string> Contexts { get; set; } = [];
    public Dictionary<string, List<string>> Matrix { get; set; } = [];
}
