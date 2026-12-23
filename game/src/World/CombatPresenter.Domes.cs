using Earth2150.Audio;
using Earth2150.Core;
using Earth2150.Formats.Par;
using Earth2150.Simulation.Units;
using Godot;

namespace Earth2150.World;

/// <summary>
/// The sounds of the domes over UCS construction sites and the effect at their edges (issue #196; <see cref="DomeShow"/>,
/// <see cref="DomeTicks.CuesAt"/>, <see cref="ScaffoldEdges"/>). A site's progress after each tick tells the moments: one of a site
/// that is out of sight then is not made up later. The looped sound of the work begins with the first tick the site is seen at work
/// in and follows the site's state every frame from then on, so a load, the fog and another layer need nothing of their own.
/// </summary>
public partial class CombatPresenter
{
    /// <summary>What the dome of a building type sounds and shows; <see cref="Edges"/> by quarter turn (<see cref="FootprintShape.Bucket"/>).</summary>
    private sealed record DomeKind(DomeShow Show, string? EffectMesh, ScaffoldEdges[] Edges);

    /// <summary>The loop of a site at work, from the first time it is seen until the work ends or the site is gone.</summary>
    private sealed class DomeLoop(int siteId, AudioStreamPlayer3D? player)
    {
        public int SiteId { get; } = siteId;
        /// <summary>Null when the sound cannot be had: the entry stays, so it is not asked for again every tick.</summary>
        public AudioStreamPlayer3D? Player { get; } = player;
        /// <summary>Started and not stopped. The player's own Playing is false while its stream is paused.</summary>
        public bool On { get; set; } = true;
    }

    private static readonly Dictionary<string, DomeKind?> DomeKinds = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<DomeLoop> _domeLoops = [];

    /// <summary>The dome of a building type (cached), or null when it goes up in none (ED, LC).</summary>
    private static DomeKind? DomeKindOf(string typeId)
    {
        if (DomeKinds.TryGetValue(typeId, out var kind))
            return kind;
        var entity = Rules.Find(typeId.Split('#')[0].Trim());
        if (ParScaffold.ShowOf(Rules, entity) is { } show && ParScaffold.Of(Rules, entity) is { } scaffold)
        {
            // The scaffold's own footprint, which is not always the building's (docs/formats/MSH.md, "Shapes").
            var footprint = GameAssets.GetMeshInfo($"meshes\\{scaffold.Mesh ?? scaffold.Name}.msh")?.Footprint;
            var edges = new ScaffoldEdges[4];
            for (var quarter = 0; quarter < edges.Length; quarter++)
                edges[quarter] = ScaffoldEdges.Of(footprint?.Offsets(quarter * 64) ?? [], show.Flags, quarter);
            kind = new DomeKind(show, EffectMeshOf(show.Effect), edges);
        }

        DomeKinds[typeId] = kind;
        return kind;
    }

    private static DomeTicks DomeTicksOf(Unit site) => new(site.Stats.Structure?.DomeClosingTicks ?? 0, site.Stats.Structure?.DomeOpeningTicks ?? 0);

    private static bool AtWork(Unit site) => DomeTicksOf(site).WorksAt(site.BuildProgress.FloorToInt(), site.Stats.WorkTicks);

    /// <summary>After a tick: the sounds and passes that start in it, and the loops of the sites first seen at work.</summary>
    private void PlayDomes()
    {
        var units = _view.World.Units;
        for (var i = 0; i < units.Count; i++) // not foreach: over the interface it would allocate its enumerator every tick
        {
            var site = units[i];
            if (!site.UnderConstruction || !site.IsAlive || site.Stats.Structure is not { BuildsAlone: true } || DomeKindOf(site.TypeId) is not { } kind)
                continue;
            var cues = DomeTicksOf(site).CuesAt(site.BuildProgress.FloorToInt(), site.Stats.WorkTicks, kind.Show.Animated);
            var starts = Sounds && kind.Show.WorkSound != null && AtWork(site) && !HasDomeLoop(site.Id);
            if ((cues == DomeCues.None && !starts) || !_view.Reveals(site))
                continue;
            if (cues.HasFlag(DomeCues.ClosingSound))
                PlaySound(kind.Show.ClosingSound, DomeCentre(site));
            if (cues.HasFlag(DomeCues.OpeningSound))
                PlaySound(kind.Show.OpeningSound, DomeCentre(site));
            var edges = kind.Edges[FootprintShape.Bucket(site.Heading)];
            if (cues.HasFlag(DomeCues.FirstPass))
                ShowEdges(site, kind.EffectMesh, edges.First);
            if (cues.HasFlag(DomeCues.SecondPass))
                ShowEdges(site, kind.EffectMesh, edges.Second);
            if (starts)
                _domeLoops.Add(new DomeLoop(site.Id, AudioService.Instance?.AttachLoop(this, kind.Show.WorkSound!, at: DomeCentre(site)))); // ! : starts asks for it
        }
    }

    private bool HasDomeLoop(int siteId)
    {
        foreach (var loop in _domeLoops)
        {
            if (loop.SiteId == siteId)
                return true;
        }

        return false;
    }

    /// <summary>The middle of the site's cells, a little above the ground.</summary>
    private Vector3 DomeCentre(Unit site)
    {
        var cells = site.Footprint;
        if (cells.Count == 0)
            return _view.ToWorld(site.Position, site.Layer, 0.4f);
        float x = 0f, z = 0f;
        for (var i = 0; i < cells.Count; i++)
        {
            x += cells[i].X + 0.5f;
            z += cells[i].Y + 0.5f;
        }

        x /= cells.Count;
        z /= cells.Count;
        return new Vector3(x, _view.HeightOn(site.Layer, x, z) + 0.4f, z);
    }

    /// <summary>
    /// The effect at each edge of a pass, facing outwards, at the height of the ground at the edge's end, not at the dome's level
    /// (Earth2150.exe 0x41AB70). Its mesh faces +X (east), as the models do.
    /// </summary>
    private void ShowEdges(Unit site, string? mesh, IReadOnlyList<ScaffoldEdge> edges)
    {
        if (mesh == null)
            return;
        var (cellX, cellY) = site.Position.Cell;
        for (var i = 0; i < edges.Count; i++)
        {
            var (x, z) = edges[i].Middle;
            var vertex = edges[i].Vertex;
            var at = new Vector3(cellX + x, _view.HeightOn(site.Layer, cellX + vertex.X, cellY + vertex.Y), cellY + z);
            if (SpawnMesh(mesh, at, (float)Math.Max(ClockScale, MinEffectSpeed)) is { } effect)
                effect.Rotation = new Vector3(0f, (1 - edges[i].Side) * Mathf.Pi / 2f, 0f); // after the spawn, which resets it
        }
    }

    /// <summary>
    /// Every frame: a loop plays while its site is at work and seen and no save fast-forwards, and stands still on the pause key [port:
    /// the original goes on playing it there]. A world that waits for a network player keeps its speed, and the loop with it.
    /// </summary>
    private void UpdateDomeLoops()
    {
        var paused = ClockScale <= 0;
        for (var i = _domeLoops.Count - 1; i >= 0; i--)
        {
            var loop = _domeLoops[i];
            if (_view.World.Find(loop.SiteId) is not { IsAlive: true, UnderConstruction: true } site || !AtWork(site))
            {
                FreeDomeLoop(loop);
                _domeLoops.RemoveAt(i);
                continue;
            }

            if (loop.Player is not { } player)
                continue;
            // A loop that is off is not started on the pause key: it would sound for a buffer before the pause holds it.
            var on = Sounds && !Holding && (loop.On || !paused) && _view.Reveals(site);
            if (loop.On != on)
            {
                loop.On = on;
                if (on)
                    player.Play();
                else
                    player.Stop();
            }

            // Compared with the player's own flag, not a remembered one: Godot clears it when a paused scene goes on.
            if (player.StreamPaused != (on && paused))
                player.StreamPaused = on && paused;
        }
    }

    /// <summary>This world is no longer shown: its loops stop, and the first frame it is shown again starts those still at work.</summary>
    public override void _Notification(int what)
    {
        if (what != NotificationDisabled)
            return;
        foreach (var loop in _domeLoops)
        {
            loop.On = false;
            loop.Player?.Stop();
        }
    }

    private void ClearDomeLoops()
    {
        foreach (var loop in _domeLoops)
            FreeDomeLoop(loop);
        _domeLoops.Clear();
    }

    private static void FreeDomeLoop(DomeLoop loop)
    {
        if (loop.Player is not { } player)
            return;
        player.Stop();
        player.QueueFree();
    }
}
