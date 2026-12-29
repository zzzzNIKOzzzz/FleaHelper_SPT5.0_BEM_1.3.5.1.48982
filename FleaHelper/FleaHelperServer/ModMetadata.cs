using SPTarkov.Server.Core.Models.Spt.Mod;

namespace FleaHelperServer;

public record ModMetadata : IModMetadata
{
    public string ModGuid { get; init; } = "zzzNIKOzzz.FleaHelperServer";
    public string Name { get; init; } = "FleaHelperServer";
    public string Author { get; init; } = "zzzNIKOzzz";
    public List<string>? Contributors { get; init; } = null;
    public SemanticVersioning.Version Version { get; init; } = new("3.1.0");
    public SemanticVersioning.Range SptVersion { get; init; } = new("5.0.1");
    public List<string>? Incompatibilities { get; init; }
    public Dictionary<string, SemanticVersioning.Range>? ModDependencies { get; init; }
    public string? Url { get; init; }
    public bool HasPrepatcher { get; init; }
    public string License { get; init; } = "MIT";
}