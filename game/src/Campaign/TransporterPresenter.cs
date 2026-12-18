using Earth2150.Core;
using Earth2150.Mission.Campaigns;
using Earth2150.Rendering;
using Earth2150.Simulation;
using Earth2150.Simulation.Units;
using Earth2150.UI;
using Earth2150.World;
using EarthTool.PAR.Models;
using Godot;

namespace Earth2150.Campaigns;

/// <summary>
/// The original's unit transporters (<c>EDUTA1</c>, <c>UCSUTA1</c>, <c>LCUTA1</c>: the landing zone's rules name them) at
/// the landing zones of one campaign world, presentation only (docs/ROADMAP.md, "Two-world campaign"). The simulation's
/// transfers (<see cref="CampaignWorldLink"/>) keep their timing; this follows them:
/// <list type="bullet">
/// <item>Leaving this world: as soon as units head for a landing zone (or a flight loads there) a transporter flies in
/// from the nearest map edge, comes down over the zone to its docking height (the rules' <c>DockingHeight</c>) and
/// opens (the rules' loading frames of MSH animation class D); the units drive up and board. When the flight takes off
/// it closes, rises and flies out of the map.</item>
/// <item>Arriving in this world: a transporter flies in from the map edge so that it touches down at the zone when the
/// flight lands (the units appear around the zone then), opens to unload (the unloading frames), closes and flies out
/// again.</item>
/// <item>Each of the player's landing zones shows the original's "Restzeit: m - ss" (<c>translateBuildingLandingTimeLong</c>,
/// <c>…MinSec</c>) while a transporter is on its way to it, and "Status: warte" with the units on board while one
/// loads there.</item>
/// </list>
/// The transporters are the campaign player's. In a replay with another player watched (<see cref="FogOfWar.Watched"/>) the original
/// model's, while it is a unit of the world, shows like any unit (where that player sees its landing zone), a model drawn here
/// where that player sees the place drawn, and the zones' displays not at all.
/// Every pose is a function of the current tick and a few anchor ticks per transporter, so a world shown again after a
/// while (or a save being fast-forwarded) simply shows the right moment.
/// </summary>
public partial class TransporterPresenter : Node3D
{
    /// <summary>Presentation speed of a transporter in the air (cells per tick: 10 cells per second).</summary>
    private const float Speed = 0.5f;
    private const float CruiseHeight = 26f, HoverHeight = 9f;
    /// <summary>Ticks to come in over the zone before loading (and how far out it starts, cells), to descend, to open, to close, to rise.</summary>
    private const int ApproachTicks = 70, DescendTicks = 30, OpenTicks = 40, CloseTicks = 24, RiseTicks = 36, UnloadHoldTicks = 50;
    private const float ApproachCells = 35f, BeyondEdge = 40f;

    public required CampaignWorldLink Link { get; init; }
    public required SimWorld World { get; init; }
    /// <summary>This world's script number (0 the mission, 1-3 the base).</summary>
    public required int WorldNumber { get; init; }
    public required SimulationView View { get; init; }
    public PartAnimator? Animator { get; init; }
    public int LocalPlayer { get; init; }

    private readonly Dictionary<int, Craft> _crafts = [];
    /// <summary>Flights whose transporter has left the map here (not shown again while the flight is in the air).</summary>
    private readonly HashSet<int> _finished = [];
    private readonly Dictionary<int, Label3D> _labels = [];
    private double _labelRefresh;
    private bool _labelsShown;

    /// <summary>Whether what the campaign's player knows is shown: that player is watched, or a replay shows the whole map.</summary>
    private bool OwnerWatched => View.Fog?.Watched is not { } player || player == LocalPlayer;

    /// <summary>One transporter on screen: its model and the ticks that anchor its timeline.</summary>
    private sealed class Craft
    {
        public required Node3D Model;
        public MeshAnimation? Animation;
        public required TransporterRules Rules;
        public required Vector3 Pad;
        /// <summary>Unit direction (x, z) from the zone towards the nearest map edge, and the distance to beyond it.</summary>
        public required Vector2 Out;
        public required float OutDistance;
        public float ApproachStart, DockAt;
        /// <summary>Approach from the map edge (arrivals) or from <see cref="ApproachCells"/> out (pick-ups).</summary>
        public float ApproachFrom;
        public bool Arrival;
        /// <summary>When it closes and when it rises (NaN: still waiting at the zone).</summary>
        public float CloseAt = float.NaN, LeaveAt = float.NaN;
        public int ZoneId;
    }

    /// <summary>What the rules say about a faction's unit transporter.</summary>
    private sealed record TransporterRules(string Id, float Docking, int LoadOpen, int LoadOpenEnd, int LoadClose, int LoadCloseEnd,
        int UnloadOpen, int UnloadOpenEnd, int UnloadClose, int UnloadCloseEnd);

    private static readonly Dictionary<string, TransporterRules> RulesCache = [];
    private static readonly HashSet<string> LoggedModels = [];

    // Posed after the simulation view presented its units (the original model's transporter is one of them).
    public override void _Ready() => ProcessPriority = 10;

    public override void _Process(double delta)
    {
        // The original model poses by the world's own tick (a carried base's goes on from where it was), the per-flight
        // model by the link's (its flights' clock).
        var alpha = Mathf.Clamp(View.Alpha, 0f, 1f);
        var now = Link.Routes != null ? World.Tick + alpha : Link.Ticks + alpha;
        // Shown with its world (a hidden world keeps its transporters on schedule), not in the tunnel view.
        Visible = View.Presenting && !LayerView.IsUnderground;
        if (Link.Routes != null)
            TrackOriginal(now);
        else
            Track(now);
        foreach (var (key, craft) in _crafts.ToList())
        {
            if (!Pose(craft, now))
            {
                craft.Model.QueueFree();
                _crafts.Remove(key);
                if (key > 0)
                    _finished.Add(key);
            }
        }

        _labelRefresh -= delta;
        if (_labelRefresh <= 0 || OwnerWatched != _labelsShown)
        {
            _labelRefresh = 0.2;
            _labelsShown = OwnerWatched;
            RefreshLabels();
        }
    }

    // ------------------------------------------------------------------------------------------------ which transporters

    /// <summary>Creates, adopts and schedules transporters for the flights and the units on their way to a landing zone.</summary>
    private void Track(float now)
    {
        // Units heading for a landing zone: its transporter comes down to pick them up (key: minus the zone id).
        var waiting = new HashSet<int>();
        foreach (var (id, _) in World.Travelling)
        {
            if (World.Find(id) is { IsAlive: true } unit && NearestZone(unit.Owner, unit.Position) is { } zone)
                waiting.Add(zone.Id);
        }

        _finished.RemoveWhere(id => Link.Flights.All(f => f.Id != id));
        foreach (var flight in Link.Flights)
        {
            if (flight.Credits > 0 || _finished.Contains(flight.Id))
                continue; // a transport base's resource transporter (not a landing zone's), or one gone already
            if (flight.Source == WorldNumber && !_crafts.ContainsKey(flight.Id))
            {
                var zone = World.Find(flight.ZoneId) is { IsAlive: true } z ? z : NearestZone(flight.Owner, null);
                if (zone == null)
                    continue;
                if (_crafts.TryGetValue(-zone.Id, out var picking) && float.IsNaN(picking.LeaveAt))
                {
                    _crafts.Remove(-zone.Id);
                    _crafts[flight.Id] = picking; // the one that came down for the units takes them
                }
                else
                {
                    // Seen as it was ordered: it comes in now (a little after the simulation's take-off for a credits-only
                    // flight). Seen later (the world was hidden): as if it had come in before the first unit boarded.
                    var start = flight.Departed >= Link.Ticks - 2 ? now : flight.Departed - ApproachTicks - DescendTicks;
                    if (NewCraft(zone, flight.Owner, arrival: false) is { } craft)
                    {
                        craft.ApproachStart = start;
                        craft.DockAt = start + ApproachTicks + DescendTicks;
                        _crafts[flight.Id] = craft;
                    }
                }
            }

            if (flight.Source == WorldNumber && _crafts.TryGetValue(flight.Id, out var leaving) && flight.Airborne && float.IsNaN(leaving.LeaveAt))
            {
                // It takes off with the flight (never before it has opened and closed again).
                leaving.LeaveAt = Mathf.Max(flight.Departs, leaving.DockAt + OpenTicks + CloseTicks);
                leaving.CloseAt = leaving.LeaveAt - CloseTicks;
            }

            if (flight.Destination == WorldNumber && !_crafts.ContainsKey(flight.Id) && flight.Arrives > now &&
                ArrivalZone(flight.Owner) is { } pad && NewCraft(pad, flight.Owner, arrival: true) is { } incoming)
            {
                incoming.DockAt = flight.Arrives;
                incoming.ApproachStart = flight.Arrives - DescendTicks - incoming.ApproachFrom / Speed;
                incoming.CloseAt = flight.Arrives + OpenTicks + UnloadHoldTicks;
                incoming.LeaveAt = incoming.CloseAt + CloseTicks;
                _crafts[flight.Id] = incoming;
            }
        }

        foreach (var zoneId in waiting)
        {
            if (_crafts.ContainsKey(-zoneId) || _crafts.Values.Any(c => !c.Arrival && c.ZoneId == zoneId && float.IsNaN(c.LeaveAt)))
                continue;
            if (World.Find(zoneId) is { } zone && NewCraft(zone, zone.Owner, arrival: false) is { } craft)
            {
                craft.ApproachStart = now;
                craft.DockAt = now + ApproachTicks + DescendTicks;
                _crafts[-zoneId] = craft;
            }
        }

        // A pick-up nobody boarded (the trip was called off): it leaves again.
        foreach (var (key, craft) in _crafts)
        {
            if (key < 0 && float.IsNaN(craft.LeaveAt) && !waiting.Contains(-key))
            {
                craft.LeaveAt = Mathf.Max(now, craft.DockAt) + CloseTicks;
                craft.CloseAt = craft.LeaveAt - CloseTicks;
            }
        }
    }

    // ------------------------------------------------------------------------------------------------ the original model

    /// <summary>The original model's transporter while it is in this world: its unit (selectable, attackable) and the timeline of its pose.</summary>
    private Craft? _unitCraft;
    private int _unitId;
    private TransporterPhase _unitPhase;
    private int _unitPhaseTick, _departed;

    /// <summary>
    /// The original model (<see cref="CampaignWorldLink.Routes"/>): the player's one transporter is a unit of the world it
    /// is in. Its view is posed here, after the simulation view presented it: coming in from the nearest map edge and
    /// down over the landing zone while arriving (the doors open as it docks), hovering at the rules' docking height
    /// while docked, unloading and resting, closing and rising while leaving; once it left the world, a model of it flies
    /// on out of the map. <paramref name="now"/> is the world's tick.
    /// </summary>
    private void TrackOriginal(float now)
    {
        var t = World.TransporterOf(LocalPlayer);
        if (_unitCraft != null && (t == null || t.UnitId != _unitId))
        {
            // It left (the model flies on out of the map) or was shot down (the wreck is the simulation view's).
            if (_unitPhase == TransporterPhase.Leaving && World.Find(_unitId) == null &&
                NewCraftAt(_unitCraft.Rules.Id, LocalPlayer, _unitCraft.Pad, _unitCraft.Out, _unitCraft.OutDistance, arrival: false) is { } flyer)
            {
                flyer.ApproachStart = flyer.DockAt = float.MinValue / 4;
                flyer.CloseAt = _unitPhaseTick;
                flyer.LeaveAt = _unitPhaseTick + CloseTicks;
                _crafts[-1_000_000 - ++_departed] = flyer;
            }

            _unitCraft = null;
            _unitId = 0;
        }

        if (t == null || View.ViewOf(t.UnitId) is not { } view || World.Find(t.UnitId) is not { } unit)
            return;
        if (_unitCraft == null)
        {
            var rules = RulesOf(unit.TypeId.Split('#')[0].Trim());
            var pad = View.ToWorld(unit.Position);
            // In from the map edge it faces (the simulation turns it so).
            var facing = -Simulation.Math.BinaryAngle.ToRadians(unit.Heading);
            var outward = -new Vector2(Mathf.Cos(facing), -Mathf.Sin(facing));
            float w = World.Nav.Width, h = World.Nav.Height;
            var edge = outward.X < -0.5f ? pad.X : outward.X > 0.5f ? w - pad.X : outward.Y < -0.5f ? pad.Z : h - pad.Z;
            _unitCraft = new Craft
            {
                Model = view, Animation = view.Model is { } model ? MeshAnimation.Of(model) : null, Rules = rules, Pad = pad, Out = outward,
                OutDistance = edge + BeyondEdge, ZoneId = 0,
            };
            _unitCraft.ApproachFrom = Mathf.Min(ApproachCells, _unitCraft.OutDistance);
            _unitId = t.UnitId;
        }

        var c = _unitCraft;
        _unitPhase = t.Phase;
        _unitPhaseTick = t.PhaseTick;
        switch (t.Phase)
        {
            case TransporterPhase.Arriving:
                c.ApproachStart = t.PhaseTick;
                c.DockAt = t.PhaseTick + SimWorld.TransporterArriveTicks;
                c.CloseAt = c.LeaveAt = float.NaN;
                break;
            case TransporterPhase.Leaving:
                c.CloseAt = t.PhaseTick;
                c.LeaveAt = t.PhaseTick + CloseTicks;
                if (c.DockAt > t.PhaseTick)
                    c.DockAt = c.ApproachStart = t.PhaseTick - OpenTicks; // left before it was down: from where it was
                break;
            default:
                // Docked, unloading or resting: down and open (since it docked, or for a while when it was there already).
                if (float.IsNaN(c.DockAt) || c.DockAt == 0 || c.DockAt > now)
                {
                    c.DockAt = Mathf.Min(t.PhaseTick, now - OpenTicks);
                    c.ApproachStart = c.DockAt - ApproachTicks - DescendTicks;
                }

                c.CloseAt = c.LeaveAt = float.NaN;
                break;
        }

        if (Place(c, now, out var position, out var forward) != Placement.Shown)
            return;
        view.OffsetPosition(position - view.Position);
        view.SetYaw(Mathf.Atan2(-forward.Z, forward.X));
        Animate(c, now);
    }

    /// <summary>A transporter model of a type over a pad (the original model's, flying on after it left the world).</summary>
    private Craft? NewCraftAt(string id, int owner, Vector3 pad, Vector2 outward, float outDistance, bool arrival)
    {
        if (UnitComposer.Compose(id) is not { } model)
            return null;
        UnitComposer.ApplyPlayer(model, owner, UnitComposer.FactionOf(id));
        model.Name = $"Transporter_{id}";
        AddChild(model);
        Animator?.Register(model);
        var craft = new Craft
        {
            Model = model, Animation = MeshAnimation.Of(model), Rules = RulesOf(id), Pad = pad, Out = outward, OutDistance = outDistance, Arrival = arrival,
        };
        craft.ApproachFrom = Mathf.Min(ApproachCells, outDistance);
        model.Visible = false;
        return craft;
    }

    private static bool IsZone(Unit u) => u is { IsAlive: true, UnderConstruction: false, Layer: SimWorld.SurfaceLayer, Stats.Structure.Role: StructureRole.LandingZone };

    /// <summary>The player's landing zone nearest to a position (the one units drive to), or their first one.</summary>
    private Unit? NearestZone(int owner, Simulation.Math.FixVec2? from)
    {
        Unit? best = null;
        var bestDistance = long.MaxValue;
        foreach (var zone in World.Units)
        {
            if (!IsZone(zone) || zone.Owner != owner)
                continue;
            var d = from is { } p ? (zone.Position - p).LengthSquared.Raw : zone.Id;
            if (d < bestDistance)
            {
                best = zone;
                bestDistance = d;
            }
        }

        return best;
    }

    /// <summary>Where a flight lands in this world: the player's first landing zone (as <see cref="SimWorld.Arrive"/> picks it).</summary>
    private Unit? ArrivalZone(int owner) => World.Units.Where(u => IsZone(u) && u.Owner == owner).OrderBy(u => u.Id).FirstOrDefault();

    private Craft? NewCraft(Unit zone, int owner, bool arrival)
    {
        var rules = RulesFor(zone);
        if (rules == null || UnitComposer.Compose(rules.Id) is not { } model)
            return null;
        UnitComposer.ApplyPlayer(model, owner, UnitComposer.FactionOf(rules.Id));
        model.Name = $"Transporter_{rules.Id}";
        AddChild(model);
        Animator?.Register(model);
        foreach (var node in model.FindChildren("*", nameof(GeometryInstance3D), recursive: true, owned: false))
        {
            if (node is GeometryInstance3D geometry)
                geometry.CastShadow = GeometryInstance3D.ShadowCastingSetting.On;
        }

        var pad = PadOf(zone);
        // Out of the map over the nearest edge.
        float w = World.Nav.Width, h = World.Nav.Height;
        var (dir, edge) = new[] { (new Vector2(-1, 0), pad.X), (new Vector2(1, 0), w - pad.X), (new Vector2(0, -1), pad.Z), (new Vector2(0, 1), h - pad.Z) }
            .MinBy(e => e.Item2);
        var craft = new Craft
        {
            Model = model, Animation = MeshAnimation.Of(model), Rules = rules, Pad = pad, Out = dir, OutDistance = edge + BeyondEdge,
            Arrival = arrival, ZoneId = zone.Id,
        };
        craft.ApproachFrom = arrival ? craft.OutDistance : Mathf.Min(ApproachCells, craft.OutDistance);
        model.Visible = false;
        if (LoggedModels.Add(rules.Id))
            GD.Print($"Transporter {rules.Id}: model {(craft.Animation is { } a ? $"with {a.Length(3)} frames of loading animation (class D){(a.HasTracks(3) ? "" : ", no tracks")}" : "without frame animation")}");
        return craft;
    }

    private readonly Dictionary<int, Vector3> _pads = [];

    /// <summary>
    /// Where a landing zone's pad is: the middle of its model (the pad lies beside the building's anchor cell, which is its
    /// one-cell footprint), on the ground; the anchor cell when the model is not there.
    /// </summary>
    private Vector3 PadOf(Unit zone)
    {
        if (_pads.TryGetValue(zone.Id, out var cached))
            return cached;
        var anchor = View.ToWorld(zone.Position);
        if (View.ViewOf(zone.Id) is not { } view)
            return anchor;
        Aabb? box = null;
        foreach (var node in view.FindChildren("*", nameof(MeshInstance3D), recursive: true, owned: false))
        {
            if (node is MeshInstance3D { Mesh: not null } mesh)
            {
                var b = mesh.GlobalTransform * mesh.GetAabb();
                box = box is { } merged ? merged.Merge(b) : b;
            }
        }

        if (box is not { } bounds)
            return anchor;
        var middle = bounds.GetCenter();
        var pad = middle.DistanceTo(anchor with { Y = middle.Y }) > 3f ? anchor : new Vector3(middle.X, View.HeightSampler(middle.X, middle.Z), middle.Z);
        _pads[zone.Id] = pad;
        return pad;
    }

    private static TransporterRules? RulesFor(Unit zone)
    {
        var rules = GameAssets.Rules;
        var faction = UnitComposer.FactionOf(zone.TypeId);
        var id = rules.Find(zone.TypeId.Split('#')[0].Trim())?.Model is Building { TransporterId: { Length: > 0 } named } ? named
            : faction switch { Formats.Par.ParFaction.UCS => "UCSUTA1", Formats.Par.ParFaction.LC => "LCUTA1", _ => "EDUTA1" };
        return RulesOf(id);
    }

    /// <summary>The rules of a unit transporter (EDUTA1, UCSUTA1, LCUTA1).</summary>
    private static TransporterRules RulesOf(string id)
    {
        var rules = GameAssets.Rules;
        lock (RulesCache)
        {
            if (RulesCache.TryGetValue(id, out var cached))
                return cached;
            var t = rules.Find(id)?.Model as UnitTransporter;
            var result = new TransporterRules(id, (t?.DockingHeight ?? 518) / 256f,
                t?.AnimLoadingStartStart ?? 0, t?.AnimLoadingStartEnd ?? 0, t?.AnimLoadingEndStart ?? 0, t?.AnimLoadingEndEnd ?? 0,
                t?.AnimUnloadingStartStart ?? 0, t?.AnimUnloadingStartEnd ?? 0, t?.AnimUnloadingEndStart ?? 0, t?.AnimUnloadingEndEnd ?? 0);
            RulesCache[id] = result;
            GD.Print($"Transporter {id}: docking {result.Docking:0.00}, loading frames {result.LoadOpen}-{result.LoadOpenEnd} / {result.LoadClose}-{result.LoadCloseEnd}, " +
                     $"unloading {result.UnloadOpen}-{result.UnloadOpenEnd} / {result.UnloadClose}-{result.UnloadCloseEnd}");
            return result;
        }
    }

    // ------------------------------------------------------------------------------------------------ poses

    /// <summary>Places a transporter for the moment <paramref name="t"/> (ticks); false once it has left the map.</summary>
    private bool Pose(Craft c, float t)
    {
        var model = c.Model;
        switch (Place(c, t, out var position, out var facing))
        {
            case Placement.Gone:
                return false;
            case Placement.Hidden:
                model.Visible = false;
                return true;
        }

        model.Visible = OwnerWatched || View.Reveals(Simulation.Math.FixVec2.CellCenter(Mathf.FloorToInt(position.X), Mathf.FloorToInt(position.Z)));
        model.Position = position;
        model.Rotation = new Vector3(0, Mathf.Atan2(-facing.Z, facing.X), 0);
        Animate(c, t);
        return true;
    }

    private enum Placement { Shown, Hidden, Gone }

    /// <summary>Where a transporter is at the moment <paramref name="t"/> (ticks) and where it faces.</summary>
    private static Placement Place(Craft c, float t, out Vector3 position, out Vector3 facing)
    {
        position = facing = Vector3.Zero;
        if (t < c.ApproachStart)
            return Placement.Hidden;
        var ground = c.Pad.Y;
        var dock = ground + c.Rules.Docking;
        var hover = ground + HoverHeight;
        var outward = new Vector3(c.Out.X, 0, c.Out.Y);
        var approachEnd = c.DockAt - DescendTicks;
        var bob = Mathf.Sin(t * 0.09f) * 0.12f;
        if (t < approachEnd)
        {
            // In from the map edge (or from a little way out), slowing down over the zone.
            var k = Mathf.Clamp((t - c.ApproachStart) / Mathf.Max(approachEnd - c.ApproachStart, 1f), 0f, 1f);
            var e = 1f - (1f - k) * (1f - k);
            var from = c.Pad + outward * c.ApproachFrom;
            position = from.Lerp(c.Pad, e) with { Y = Mathf.Lerp(ground + CruiseHeight, hover, e) };
            facing = -outward;
        }
        else if (float.IsNaN(c.LeaveAt) || t < c.LeaveAt)
        {
            // Down to its docking height over the zone, and waiting there.
            var k = Mathf.Clamp((t - approachEnd) / DescendTicks, 0f, 1f);
            position = c.Pad with { Y = Mathf.Lerp(hover, dock, Mathf.SmoothStep(0f, 1f, k)) + bob * k };
            facing = -outward;
        }
        else
        {
            // Up and away over the nearest edge, speeding up.
            var rise = Mathf.Clamp((t - c.LeaveAt) / RiseTicks, 0f, 1f);
            var cruise = Mathf.Max(t - c.LeaveAt - RiseTicks * 0.75f, 0f);
            var travel = Speed * cruise * cruise / (cruise + 60f); // eases in from standing to full speed over a few seconds
            if (travel > c.OutDistance)
                return Placement.Gone;
            var height = Mathf.Lerp(dock, hover, Mathf.SmoothStep(0f, 1f, rise)) + (CruiseHeight - HoverHeight) * Mathf.Clamp(travel / 40f, 0f, 1f);
            position = (c.Pad + outward * travel) with { Y = height };
            facing = outward;
        }

        return Placement.Shown;
    }

    /// <summary>The loading / unloading frames (MSH class D) for the moment <paramref name="t"/>.</summary>
    private static void Animate(Craft c, float t)
    {
        if (c.Animation is not { } animation || !animation.HasTracks(3))
            return;
        var r = c.Rules;
        var (open, openEnd, close, closeEnd) = c.Arrival ? (r.UnloadOpen, r.UnloadOpenEnd, r.UnloadClose, r.UnloadCloseEnd) : (r.LoadOpen, r.LoadOpenEnd, r.LoadClose, r.LoadCloseEnd);
        float frame;
        if (!float.IsNaN(c.CloseAt) && t >= c.CloseAt)
            frame = Mathf.Lerp(close, closeEnd, Mathf.Clamp((t - c.CloseAt) / CloseTicks, 0f, 1f));
        else if (t >= c.DockAt)
            frame = Mathf.Lerp(open, openEnd, Mathf.Clamp((t - c.DockAt) / OpenTicks, 0f, 1f));
        else
            frame = open;
        animation.SetFrame(3, frame);
    }

    // ------------------------------------------------------------------------------------------------ the landing zones' displays

    /// <summary>"Restzeit: m - ss" over the player's landing zones while a transporter flies to them, "Status: warte" while one loads.</summary>
    private void RefreshLabels()
    {
        var seen = new HashSet<int>();
        foreach (var zone in World.Units)
        {
            if (!_labelsShown || !IsZone(zone) || zone.Owner != LocalPlayer)
                continue;
            var text = Link.Routes != null
                ? World.ActiveLandingZone(LocalPlayer)?.Id == zone.Id ? TransporterText.OriginalZoneStatus(Link, World, WorldNumber, LocalPlayer) : null
                : TransporterText.ZoneStatus(Link, World, WorldNumber, zone, ArrivalZone(LocalPlayer)?.Id == zone.Id);
            if (text == null)
                continue;
            seen.Add(zone.Id);
            if (!_labels.TryGetValue(zone.Id, out var label))
            {
                label = new Label3D
                {
                    Modulate = HudStyle.Credits, OutlineModulate = new Color(0, 0, 0, 0.85f), OutlineSize = 12, FontSize = 34, PixelSize = 0.0007f,
                    Billboard = BaseMaterial3D.BillboardModeEnum.Enabled, NoDepthTest = true, FixedSize = true, Font = HudStyle.Bold,
                    RenderPriority = 10, OutlineRenderPriority = 9, HorizontalAlignment = HorizontalAlignment.Center,
                };
                AddChild(label);
                _labels[zone.Id] = label;
            }

            label.Text = text;
            label.Position = PadOf(zone) + Vector3.Up * 4.2f;
        }

        foreach (var id in _labels.Keys.Where(id => !seen.Contains(id)).ToList())
        {
            _labels[id].QueueFree();
            _labels.Remove(id);
        }
    }
}

/// <summary>The transporter's and landing zone's texts, from the install's language.lan where the original had them.</summary>
public static class TransporterText
{
    /// <summary>A text of the original (language.lan) or <paramref name="fallback"/>.</summary>
    public static string Lan(string id, string fallback)
    {
        // The fallback is the port's German text, shown in the UI language like MenuText.T's.
        if (GameAssets.Files == null)
            return UiText.L(fallback);
        try
        {
            var text = GameAssets.Translate(id);
            return string.IsNullOrWhiteSpace(text) || string.Equals(text, id, StringComparison.OrdinalIgnoreCase) ? UiText.L(fallback) : text;
        }
        catch (Exception)
        {
            return UiText.L(fallback);
        }
    }

    /// <summary>The landing zone's "Restzeit: m - ss" (the original's <c>translateBuildingLandingTimeMinSec</c>, "%d - %02d").</summary>
    public static string RemainingTime(int ticks)
    {
        var seconds = Math.Max(0, (ticks + SimWorld.TicksPerSecond - 1) / SimWorld.TicksPerSecond);
        return $"{Lan("translateBuildingLandingTimeLong", "Restzeit: ").TrimEnd()} {Printf(Lan("translateBuildingLandingTimeMinSec", "%d - %02d"), seconds / 60, seconds % 60)}";
    }

    /// <summary>Fills the original's printf placeholders (<c>%d</c>, <c>%02d</c>) in order.</summary>
    public static string Printf(string format, params int[] values)
    {
        var text = new System.Text.StringBuilder();
        var next = 0;
        for (var i = 0; i < format.Length; i++)
        {
            if (format[i] == '%' && next < values.Length)
            {
                var j = i + 1;
                var zero = j < format.Length && format[j] == '0';
                var width = 0;
                while (j < format.Length && char.IsAsciiDigit(format[j]))
                    width = width * 10 + (format[j++] - '0');
                if (j < format.Length && format[j] == 'd')
                {
                    var value = values[next++].ToString(System.Globalization.CultureInfo.InvariantCulture);
                    text.Append(zero ? value.PadLeft(width, '0') : value.PadLeft(width));
                    i = j;
                    continue;
                }
            }

            text.Append(format[i]);
        }

        return text.ToString();
    }

    /// <summary>"CR an Bord: 5.000".</summary>
    public static string OnBoard(int credits) =>
        Lan("translateTransporterMoneyInsideShort", "CR an Bord: %d").Replace("%d", HudStyle.Number(credits));

    /// <summary>
    /// What a landing zone shows over it: the time until a transporter lands there (it flies to the player's first
    /// landing zone), or "Status: warte" with the units on board while one loads there; null when nothing happens.
    /// </summary>
    public static string? ZoneStatus(CampaignWorldLink link, SimWorld world, int worldNumber, Unit zone, bool landsHere)
    {
        var lines = new List<string>();
        if (landsHere && link.Flights.Where(f => f.Owner == zone.Owner && f.Destination == worldNumber && f.Credits == 0).MinBy(f => f.Arrives) is { } inbound)
            lines.Add(RemainingTime(inbound.Arrives - link.Ticks));
        if (link.Flights.FirstOrDefault(f => f.Owner == zone.Owner && f.Source == worldNumber && f.Credits == 0 && !f.Airborne &&
                                             (f.ZoneId == zone.Id || f.ZoneId == 0)) is { } loading)
            lines.Add($"{Lan("translateTransporterWaitingShort", "Status: warte")} · " +
                      Printf(Lan("translateTransporterCountUnitsShort", "Einheiten: %d/%d"), loading.Units.Count, CampaignWorldLink.TransporterCapacity));
        return lines.Count == 0 ? null : string.Join('\n', lines);
    }

    /// <summary>The landing zone's panel in the world switch bar: credits on board, loading, the transporter on its way.</summary>
    // ---- the original model (one transporter, CampaignWorldLink.Routes)

    private static string WorldName(int number) => number == CampaignWorldLink.MissionWorldNumber ? UiText.L("Einsatzgebiet") : UiText.L("Hauptbasis");

    /// <summary>"3 Einheiten + 5.000 CR" (empty when nothing is on board).</summary>
    public static string Cargo(int units, int credits)
    {
        var text = units > 0 ? UiText.P("{0} Einheit", "{0} Einheiten", units) : "";
        if (credits > 0)
            text += (text.Length > 0 ? " + " : "") + $"{HudStyle.Number(credits)} CR";
        return text;
    }

    /// <summary>The transporter's info lines as the original showed them: status, "Einheiten: n/10", "CR an Bord: n".</summary>
    public static string Status(SimWorld world, TransporterState t)
    {
        var status = t.Phase switch
        {
            TransporterPhase.Unloading => Lan("translateTransporterUnloadingShort", "Status: entladen"),
            TransporterPhase.Docked or TransporterPhase.Resting => Lan("translateTransporterWaitingShort", "Status: warte"),
            TransporterPhase.Arriving => UiText.L("Status: landet"),
            _ => UiText.L("Status: startet"),
        };
        return $"{status} · {Printf(Lan("translateTransporterCountUnitsShort", "Einheiten: %d/%d"), t.Cargo.Count, world.CapacityOf(t))}\n{OnBoard(t.Credits)}";
    }

    /// <summary>Ticks until the transporter is down over the active landing zone of world <paramref name="worldNumber"/>; null when it is not coming there.</summary>
    public static int? Eta(CampaignWorldLink link, int worldNumber, int player)
    {
        if (link.Routes is not { } routes)
            return null;
        if (routes.TransitOf(player) is { } transit)
            return transit.Destination == worldNumber ? Math.Max(transit.Arrives - link.Ticks, 0) + SimWorld.TransporterArriveTicks : null;
        if (routes.Locate(player) is not { } at || routes.World(at.World) is not { } world)
            return null;
        var t = at.State;
        if (at.World == worldNumber && t.Phase == TransporterPhase.Arriving)
            return Math.Max(t.PhaseTick + SimWorld.TransporterArriveTicks - world.Tick, 0);
        if (at.World != worldNumber && t.Phase == TransporterPhase.Leaving && t.Destination == worldNumber)
            return Math.Max(t.PhaseTick + SimWorld.TransporterLeaveTicks - world.Tick, 0) + link.FlightTicks + SimWorld.TransporterArriveTicks;
        return null;
    }

    /// <summary>
    /// Over the active landing zone of a world: "Restzeit: m - ss" while the transporter comes, its status while it unloads
    /// or has units on board there; null otherwise.
    /// </summary>
    public static string? OriginalZoneStatus(CampaignWorldLink link, SimWorld world, int worldNumber, int player)
    {
        if (Eta(link, worldNumber, player) is { } eta)
            return RemainingTime(eta);
        if (world.TransporterOf(player) is { } t && (t.Phase == TransporterPhase.Unloading || t.Cargo.Count > 0))
            return Status(world, t).Split('\n')[0];
        return null;
    }

    /// <summary>A landing zone's panel in the bar: whether it is the active one and where the transporter is.</summary>
    public static string Whereabouts(CampaignWorldLink link, int worldNumber, int player, bool active)
    {
        var lines = new List<string>
        {
            active ? UiText.L("Landezone: aktiv (hier landet der Transporter)") : UiText.L("Landezone: inaktiv (der Transporter landet an der aktiven)"),
        };
        var routes = link.Routes!;
        if (Eta(link, worldNumber, player) is { } eta)
            lines.Add(UiText.F("{0} (Transporter im Anflug)", RemainingTime(eta)));
        if (routes.Locate(player) is { } at && routes.World(at.World) is { } world)
        {
            lines.Add(at.World == worldNumber ? UiText.F("Transporter: hier · {0}", Status(world, at.State).Split('\n')[0])
                : UiText.F("Transporter: {0}", WorldName(at.World)));
            if (Cargo(at.State.Cargo.Count, at.State.Credits) is { Length: > 0 } cargo)
                lines.Add(UiText.F("An Bord: {0}", cargo));
        }
        else if (routes.TransitOf(player) is { } transit)
        {
            lines.Add(UiText.F("Transporter: unterwegs → {0}", WorldName(transit.Destination)));
        }
        else
        {
            lines.Add(UiText.L("Kein Transporter: Er kommt, sobald eine Landezone steht."));
        }

        return string.Join('\n', lines);
    }

    public static string ZoneInfo(CampaignWorldLink link, SimWorld world, int worldNumber, int player)
    {
        var lines = new List<string> { UiText.F("Transporter · {0}", OnBoard(world.TransporterCredits(player))) };
        if (link.Flights.FirstOrDefault(f => f.Owner == player && f.Source == worldNumber && f.Credits == 0 && !f.Airborne) is { } loading)
            lines.Add(UiText.P("{0} · {1}/{2} Einheit · Start in {3}", "{0} · {1}/{2} Einheiten · Start in {3}", CampaignWorldLink.TransporterCapacity, Lan("translateTransporterWaitingShort", "Status: warte"), loading.Units.Count,
                CampaignWorldLink.TransporterCapacity, HudStyle.Duration(Math.Max(loading.Departs - link.Ticks, 0))));
        if (link.Flights.Where(f => f.Owner == player && f.Destination == worldNumber && f.Credits == 0).MinBy(f => f.Arrives) is { } inbound)
        {
            var cargo = inbound.CreditsOnBoard > 0 ? $", {OnBoard(inbound.CreditsOnBoard)}" : "";
            lines.Add(UiText.F("{0} (Transporter im Anflug{1})", RemainingTime(inbound.Arrives - link.Ticks), cargo));
        }

        return string.Join('\n', lines);
    }
}
