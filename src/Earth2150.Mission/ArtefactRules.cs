using Earth2150.Formats.Par;
using Earth2150.Simulation;
using EarthTool.PAR.Models;

namespace Earth2150.Mission;

/// <summary>The rules of artefact types from the original parameters (ArtifactMask, ArtifactParam, RespawnTime).</summary>
public static class ArtefactRules
{
    /// <summary>
    /// The stats of an artefact type (NEAAMMO: external ammunition, respawn after 6000 / 4 ticks; NEASPECIAL1: a mission
    /// artefact), or null when the rules have no artefact of that name.
    /// </summary>
    public static ArtefactStats? Of(ParDatabase? rules, string type) =>
        rules?.Find(type)?.Model is Artifact a ? new ArtefactStats((ArtefactEffects)(int)a.ArtifactMask, a.ArtifactParam, a.RespawnTime) : null;
}
