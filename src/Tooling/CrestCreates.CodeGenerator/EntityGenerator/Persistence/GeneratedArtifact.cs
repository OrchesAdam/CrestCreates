#nullable enable

namespace CrestCreates.CodeGenerator.EntityGenerator;

/// <summary>
/// #197 P4a S-A3: one artifact an emitter hands back to the host. The hint name is the artifact's
/// generation identity; the ownership contract asserts exactly one emitter produces it per entity.
/// </summary>
internal readonly struct GeneratedArtifact
{
    public GeneratedArtifact(string hintName, string source)
    {
        HintName = hintName;
        Source = source;
    }

    public string HintName { get; }

    public string Source { get; }
}
