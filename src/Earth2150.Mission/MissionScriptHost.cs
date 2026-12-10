using Earth2150.Formats.Text;
using Earth2150.Scripting;
using Earth2150.Simulation;
using Earth2150.Simulation.Scripting;
using Earth2150.Simulation.Units;

namespace Earth2150.Mission;

/// <summary>How a native is handled by <see cref="MissionScriptHost"/>.</summary>
public enum NativeSupport
{
    /// <summary>Not handled: logged once, counted, returns 0.</summary>
    Missing,
    /// <summary>Changes the simulation or mission state.</summary>
    Implemented,
    /// <summary>Produces a presentation request/message only.</summary>
    Presentation,
    /// <summary>Stored for later consumers (AI directives, flags) without immediate effect.</summary>
    Recorded,
}

/// <summary>
/// The engine side of a mission script: maps every native the original mission, base and game-type scripts call
/// onto <see cref="SimWorld"/> and <see cref="MissionRuntime"/>. Unknown natives never throw; they are logged once
/// and counted.
/// </summary>
public sealed class MissionScriptHost : IScriptHost
{
    private readonly MissionRuntime _rt;

    internal MissionScriptHost(MissionRuntime runtime) => _rt = runtime;

    private SimWorld World => _rt.World;

    /// <summary>Support level of each native name this host knows (for reports).</summary>
    public static IReadOnlyDictionary<string, NativeSupport> Support { get; } = BuildSupport();

    public static NativeSupport SupportOf(string name) => Support.GetValueOrDefault(name, NativeSupport.Missing);

    public int CallNative(in NativeCall call)
    {
        _rt.CountNative(call.Name);
        var self = call.This;
        if (call.Function.HasThis && MissionHandles.IsPlayer(self))
        {
            if (Player(call, MissionHandles.PlayerOf(self), out var r))
                return r;
        }
        else if (call.Function.HasThis && MissionHandles.IsUnit(self))
        {
            if (UnitMethod(call, self, out var r))
                return r;
        }
        else if (call.Function.HasThis && self != MissionHandles.Mission && self == 0 && IsObjectMethod(call.Name))
        {
            return 0; // method on a null object: the original would crash; scripts guard against it
        }
        else if (Mission(call, out var r))
        {
            return r;
        }

        _rt.Unimplemented(call);
        return call.Function.ReturnsString ? call.ReturnString(string.Empty) : 0;
    }

    private static bool IsObjectMethod(string name) => Support.ContainsKey(name);

    // ------------------------------------------------------------------------------------------- mission / static

    private bool Mission(in NativeCall c, out int result)
    {
        result = 0;
        switch (c.Name)
        {
            case "GetPlayer":
                // Game types: null for slots nobody plays (the original's mission keeps a player pointer per slot, 0x5907E0).
                result = c.Arg(0) is >= 0 and < 16 && _rt.Context.Players?.Contains(c.Arg(0)) != false ? MissionHandles.Player(c.Arg(0)) : 0;
                return true;
            case "RegisterGoal":
                _rt.RegisterGoal(c.Arg(0), c.GetString(1), FormatArgs(c, 2));
                return true;
            case "EnableGoal":
                _rt.EnableGoal(c.Arg(0), c.Arg(1) != 0);
                return true;
            case "SetGoalState":
                _rt.SetGoalState(c.Arg(0), (GoalState)c.Arg(1));
                return true;
            case "GetGoalState":
                result = (int)_rt.GoalStateOf(c.Arg(0));
                return true;
            case "IsGoalEnabled":
                result = _rt.IsGoalEnabled(c.Arg(0)) ? 1 : 0;
                return true;
            case "AddBriefing":
                _rt.AddMessage(MessageKind.Briefing, c.GetString(0), FormatArgs(c, 1));
                return true;
            case "SetConsoleText":
                _rt.AddMessage(MessageKind.Console, c.GetString(0), FormatArgs(c, 1));
                return true;
            case "SetConsoleTextCol":
                _rt.AddMessage(MessageKind.Console, c.GetString(1), FormatArgs(c, 2), c.Arg(0));
                return true;
            case "MessageBox":
                _rt.AddMessage(MessageKind.MessageBox, c.GetString(0), []);
                return true;
            case "EndMission":
                _rt.End(c.Arg(0) != 0, "EndMission");
                return true;
            case "EnableEndMissionButton":
                _rt.SetEndMissionButton(c.Arg(0) != 0, c.ArgumentCount > 1 ? c.Arg(1) != 0 : null);
                return true;
            case "EnableNextMission":
                _rt.EnableNextMission(c.Arg(0), c.Arg(1)); // raw value: 0/1, or campaign codes 2..6
                return true;
            case "SetTimer":
                _rt.SetTimer(c.Arg(0), c.Arg(1));
                return true;
            case "GetMissionTime":
                result = _rt.MissionTime;
                return true;
            case "GetWorldNum":
                result = _rt.WorldNumber;
                return true;
            case "GetDifficultyLevel":
                result = _rt.Context.Difficulty;
                return true;
            case "GetPointX" or "GetPointY" or "GetPointZ" or "PointExist":
            {
                var markerId = c.Arg(0);
                var marker = _rt.Mission.Markers.FirstOrDefault(m => m.Id == markerId);
                result = c.Name switch
                {
                    "PointExist" => marker != null ? 1 : 0,
                    "GetPointX" => marker?.X ?? 0,
                    "GetPointY" => marker?.Y ?? 0,
                    _ => marker?.Layer ?? 0,
                };
                return true;
            }
            case "GetUnit": // x, y [, z = layer]
                result = World.ScriptUnitAt(c.Arg(0), c.Arg(1), c.ArgumentCount > 2 ? Layer(c.Arg(2)) : 0)?.Id ?? 0;
                return true;
            case "GetLeft" or "GetTop":
                result = 0;
                return true;
            case "GetRight":
                result = World.Nav.Width - 1;
                return true;
            case "GetBottom":
                result = World.Nav.Height - 1;
                return true;
            case "CallCamera":
                _rt.Camera(new CameraRequest(_rt.MissionTime, CameraRequestKind.Call, 0, 0));
                return true;
            case "LookAt": // objectX: x, y, z (zoom), alpha, view, tunnel (layer), world [, delay] [, camera]
                _rt.Camera(new CameraRequest(_rt.MissionTime, CameraRequestKind.LookAt, c.Arg(0), c.Arg(1), c.ArgumentCount >= 8 ? c.Arg(7) : 0,
                    Layer: Layer(c.Arg(5))));
                return true;
            case "SaveCameraPosition" or "SaveCameraPosition2":
                _rt.Camera(new CameraRequest(_rt.MissionTime, CameraRequestKind.SavePosition, 0, 0));
                return true;
            case "RestoreCameraPosition" or "RestoreCameraPosition2":
                _rt.Camera(new CameraRequest(_rt.MissionTime, CameraRequestKind.RestorePosition, 0, 0));
                return true;
            case "KillArea" or "DamageArea": // iFFMask, x, y, z (layer), range
                AreaEffect(c.Arg(0), c.Arg(1), c.Arg(2), c.Arg(4), c.Name == "KillArea", Layer(c.Arg(3)));
                _rt.Present(c.Name, IntArgs(c));
                return true;
            case "ShowArea" or "HideArea":
                // iFFMask (bit per player), x, y, z (layer), range in sight levels like the rules' SightRange (see SimWorld.Visibility).
                // The original takes the range in cells, rounded up to blocks of 4 (0x4D1560).
                if (c.Name == "ShowArea")
                    World.ScriptShowArea(c.Arg(0), c.Arg(1), c.Arg(2), c.Arg(4) * Simulation.Vision.VisionGrid.CellsPerSightLevel, layer: Layer(c.Arg(3)));
                else
                    World.ScriptHideArea(c.Arg(0), c.Arg(1), c.Arg(2), c.ArgumentCount > 3 ? Layer(c.Arg(3)) : null);
                _rt.Present(c.Name, IntArgs(c));
                return true;
            // The weather plays in the simulation (Simulation.SimWorld.Weather: clouds, snow's sight, lightning, meteors);
            // the presentation follows its fronts and strikes.
            case "Rain" or "Snow" when c.ArgumentCount >= 7:
                World.ScriptPrecipitation(c.Name == "Snow", c.Arg(0), c.Arg(1), c.Arg(2), c.Arg(3), c.Arg(4), c.Arg(5), c.Arg(6));
                return true;
            case "Storm" when c.ArgumentCount >= 9:
                World.ScriptStorm(c.Arg(0), c.Arg(1), c.Arg(2), c.Arg(3), c.Arg(4), c.Arg(5), c.Arg(6), c.Arg(7), c.Arg(8));
                return true;
            case "Wind" when c.ArgumentCount >= 5:
                World.ScriptWind(c.Arg(0), c.Arg(1), c.Arg(2), c.Arg(3), c.Arg(4));
                return true;
            case "MeteorRain" when c.ArgumentCount >= 8:
                World.ScriptMeteorRain(c.Arg(0), c.Arg(1), c.Arg(2), c.Arg(3), c.Arg(4), c.Arg(5), c.Arg(6), c.Arg(7));
                return true;
            case "Meteor" when c.ArgumentCount >= 3:
                World.ScriptMeteor(c.Arg(0), c.Arg(1), c.Arg(2));
                return true;
            case "Lighting" when c.ArgumentCount >= 3:
                World.ScriptLightning(c.Arg(0), c.Arg(1), c.Arg(2));
                return true;
            case "SetTime" when c.ArgumentCount >= 1:
                // The game's clock moves (Earth2150.exe 0x469930), with it night sight and solar power; the sky follows it
                // with the rules that read the clock, else the presentation sets its own clock to the hour.
                World.ScriptSetTime(c.Arg(0));
                _rt.Present(c.Name, IntArgs(c));
                return true;
            case "Rain" or "Snow" or "Storm" or "Wind" or "MeteorRain" or "Lighting" or "Meteor"
                or "SetTime" or "EnableMissionGoalsButton" or "EnableInterface" or "EnableCameraMovement":
                _rt.Present(c.Name, IntArgs(c));
                return true;
            case "ShowVideo":
                _rt.Present(c.Name, [], c.GetString(0));
                return true;
            case "EndGame":
                _rt.Present(c.Name, [], c.GetString(0));
                _rt.End(true, "EndGame");
                return true;
            case "SelectUnit":
                _rt.Present(c.Name, [Resolve(c.Arg(0))?.Id ?? 0, c.Arg(1)]);
                return true;
            case "CreateArtefact": // type, x, y, z (layer), number, special type [, player]
                _rt.CreateArtefact(c.GetString(0), c.Arg(1), c.Arg(2), Layer(c.Arg(3)), c.Arg(4), c.Arg(5), c.ArgumentCount > 6 ? c.Arg(6) : -1);
                return true;
            case "ResourcesLeftInMoney":
                // Same conversion as the sim's refineries (ore → credits, with the game type's ore per container); see
                // the scale note in docs/formats/ECO.md.
                result = World.CreditsForOre(World.Resources.Total);
                return true;
            case "ResourcesPerContainer": // the original stores it unchecked (0x5912E0); SimWorld.GameRules
                World.ResourcesPerContainer = c.Arg(0);
                _rt.Record(c.Name, c.Arg(0));
                return true;
            case "SetTimeDivider" or "SetPriceDivider": // research time and price divided (0x591310, 0x5912F0); n > 0 only
                if (c.Name == "SetTimeDivider")
                    World.SetResearchTimeDivider(c.Arg(0));
                else
                    World.SetResearchPriceDivider(c.Arg(0));
                _rt.Record(c.Name, c.Arg(0));
                return true;
            case "SetAvailableWorlds":
                _rt.Record(c.Name, c.Arg(0));
                return true;
            case "GetAvailableWorlds":
                result = _rt.Recorded("SetAvailableWorlds", 1);
                return true;
            case "SendCustomEvent":
                _rt.QueueCustomEvent(c.Arg(0), c.Arg(1), c.Arg(2), c.Arg(3), c.Arg(4));
                return true;
            case "TraceD":
                _rt.Log($"TraceD: {(c.Function.Parameters[0].IsString ? c.GetString(0) : c.Arg(0).ToString())}");
                return true;
            case "Distance":
                result = Dist(c.Arg(0), c.Arg(1), c.Arg(2), c.Arg(3));
                return true;
            case "GetEntranceX" or "GetEntranceY" or "GetEntranceZ":
            {
                var u = Resolve(c.Arg(0));
                result = u == null ? 0 : c.Name == "GetEntranceX" ? u.Position.Cell.X : c.Name == "GetEntranceY" ? u.Position.Cell.Y : u.Layer;
                return true;
            }
            case "GetMaxSideColor":
                result = 15;
                return true;
            case "IsPlayer":
                var color = c.Arg(0);
                result = World.Players.Any(p => p.Id == color) ? 1 : 0;
                return true;
        }

        return false;
    }

    // ------------------------------------------------------------------------------------------- player methods

    private bool Player(in NativeCall c, int p, out int result)
    {
        result = 0;
        var script = World.Scripting.Player(p);
        if (AiConfigNatives.TryHandle(c, script, out result))
            return true;
        switch (c.Name)
        {
            case "SetMoney":
                World.SetMoney(p, c.Arg(0));
                return true;
            case "AddMoney":
                World.SetMoney(p, World.Player(p).Money + c.Arg(0));
                return true;
            case "GetMoney":
                result = World.Player(p).Money;
                return true;
            case "SetEnemy" or "SetNeutral" or "SetAlly":
                if (MissionHandles.IsPlayer(c.Arg(0)))
                {
                    var other = MissionHandles.PlayerOf(c.Arg(0));
                    World.Scripting.SetRelation(p, other, c.Name == "SetEnemy" ? Relation.Enemy : c.Name == "SetAlly" ? Relation.Ally : Relation.Neutral);
                    // An alliance is mutual: the scripts call SetEnemy/SetNeutral in both directions but SetAlly only
                    // once (!264 "follow the guide", !312/!323 the escorting LC players, !341 Neo), and later break it with
                    // SetEnemy both ways. A one-sided ally would be attacked by its partner from the first tick.
                    if (c.Name == "SetAlly")
                        World.Scripting.SetRelation(other, p, Relation.Ally);
                }

                return true;
            case "IsEnemy" or "IsAlly" or "IsNeutral":
            {
                if (!MissionHandles.IsPlayer(c.Arg(0)))
                    return true;
                var rel = World.Scripting.GetRelation(p, MissionHandles.PlayerOf(c.Arg(0)));
                result = rel == (c.Name == "IsEnemy" ? Relation.Enemy : c.Name == "IsAlly" ? Relation.Ally : Relation.Neutral) ? 1 : 0;
                return true;
            }
            case "SetScriptData":
                script.SetScriptData(c.Arg(0), c.Arg(1));
                return true;
            case "GetScriptData":
                result = script.GetScriptData(c.Arg(0));
                return true;
            case "SetScriptUnit":
                script.SetScriptUnit(c.Arg(0), Resolve(c.Arg(1))?.Id ?? (_rt.Elsewhere(c.Arg(1)) != null ? c.Arg(1) : 0));
                return true;
            case "GetScriptUnit":
            {
                // A unit in the campaign's other world (the LC hero at the base) keeps its handle: IsInWorld tells where it is.
                var stored = script.GetScriptUnit(c.Arg(0));
                result = Resolve(stored)?.Id ?? (_rt.Elsewhere(stored) != null ? stored : 0);
                return true;
            }
            case "GiveAllUnitsTo" or "GiveAllBuildingsTo":
                if (MissionHandles.IsPlayer(c.Arg(0)) && c.ArgumentCount == 1)
                {
                    var structures = c.Name == "GiveAllBuildingsTo";
                    foreach (var u in World.Units.Where(u => u.IsAlive && u.Owner == p && u.IsStructure == structures && !World.IsTransporterUnit(u.Id)).ToList())
                        _rt.Transfer(u.Id, MissionHandles.PlayerOf(c.Arg(0)));
                }

                return true;
            case "GiveTo":
                if (MissionHandles.IsPlayer(c.Arg(0)) && Resolve(c.Arg(1)) is { } given)
                    _rt.Transfer(given.Id, MissionHandles.PlayerOf(c.Arg(0)));
                return true;
            case "GetNumberOfUnits":
            {
                var flags = c.ArgumentCount == 1 ? c.Arg(0) : 0;
                // The campaign's transporter (the original model) and the LC building transporters are not among the player's
                // units for the scripts [port].
                result = c.ArgumentCount == 1
                    ? World.Units.Count(u => u.IsAlive && u.Owner == p && !u.IsStructure && !World.IsTransporterUnit(u.Id) && u.DeliveryRole == DeliveryRole.None && MatchesUnitFlags(u, flags))
                    : World.Units.Count(u => u.IsAlive && u.Owner == p && !u.IsStructure && !World.IsTransporterUnit(u.Id) && u.DeliveryRole == DeliveryRole.None);
                return true;
            }
            case "GetNumberOfBuildings":
            {
                // Walls and bridge pieces are passive objects in the original (class 0x201), not buildings (0x10101): a
                // player left with walls is out (Kill'em all and the other game types count buildings and units).
                var type = c.ArgumentCount == 1 ? c.Arg(0) : -1;
                result = c.ArgumentCount == 1 ? World.Units.Count(u => u.IsAlive && u.Owner == p && IsBuilding(u) && _rt.BuildingTypeOf(u) == type)
                    : World.Units.Count(u => u.IsAlive && u.Owner == p && IsBuilding(u));
                return true;
            }
            case "IsAlive":
                // Game types: the original's alive flag (0x58E180), set at the start and cleared by Defeat only; a player
                // whose units are all gone is still in the game (Arena brings new ones). Missions also need a unit.
                result = script.Outcome != PlayerOutcome.Defeat &&
                         (_rt.IsGameType || World.Units.Any(u => u.IsAlive && u.Owner == p && !World.IsTransporterUnit(u.Id))) ? 1 : 0;
                return true;
            case "LoadScript":
                // The original runs the computer-player script's first state right here (the native calls the scheduler
                // once): the mission's AI calls after LoadScript override the script's settings.
                script.Ai.SetScript(c.GetStringOrNull(0));
                script.Ai.SetEnabled(true);
                _rt.LoadAiScript(p, c.GetStringOrNull(0));
                return true;
            case "Attack" or "RussianAttack":
                if (c.ArgumentCount == 3)
                    script.Ai.AddAttack(new AiAttackOrder(_rt.MissionTime, c.Arg(0), c.Arg(1), 0, c.Name == "RussianAttack"));
                else if (Resolve(c.Arg(0)) is { } target)
                    script.Ai.AddAttack(new AiAttackOrder(_rt.MissionTime, target.Position.Cell.X, target.Position.Cell.Y, target.Id, c.Name == "RussianAttack"));
                return true;
            case "AddToMainTargetList":
                if (Resolve(c.Arg(0)) is { } mainTarget)
                    script.Ai.AddMainTarget(mainTarget.Id);
                return true;
            case "ClearMainTargetList":
                script.Ai.ClearMainTargets();
                return true;
            case "GetStartingPointX" or "GetStartingPointY":
            {
                var slot = _rt.Mission.Players.FirstOrDefault(s => s.Index == p);
                result = slot == null ? 0 : c.Name == "GetStartingPointX" ? slot.StartX : slot.StartY;
                return true;
            }
            case "IsPointLocated": // x, y [, z = layer]
            {
                // Whether the player has ever explored the point, not whether a unit of its sees it now: natives 449/450
                // (Earth2150.exe 0x588130, 0x5880A0) test the player's bit in the explored mask of 4 x 4 cell blocks per layer
                // (word_767F70), which sight clears for good (0x40ED90); a layer other than 0 and 1, or a point outside the
                // world's rectangle, answers 0.
                var z = c.ArgumentCount > 2 ? c.Arg(2) : SimWorld.SurfaceLayer;
                result = (z is SimWorld.SurfaceLayer or SimWorld.UndergroundLayer) && World.IsPointExplored(p, c.Arg(0), c.Arg(1), z) ? 1 : 0;
                return true;
            }
            case "Victory" or "Defeat":
                if (_rt.IsGameType)
                {
                    // Per player, for every player (0x5883C0, 0x588260): only while the player is in the game; the first
                    // decision counts, the game goes on for the others (and the script with it).
                    if (script.Outcome != PlayerOutcome.None)
                        return true;
                    script.Outcome = c.Name == "Victory" ? PlayerOutcome.Victory : PlayerOutcome.Defeat;
                    World.DeclareOutcome(p, c.Name == "Victory");
                    return true;
                }

                script.Outcome = c.Name == "Victory" ? PlayerOutcome.Victory : PlayerOutcome.Defeat;
                if (p == _rt.LocalPlayer)
                    _rt.End(c.Name == "Victory", c.Name);
                return true;
            case "LookAt": // x, y, z (zoom), alpha, view, tunnel (layer)
                _rt.Camera(new CameraRequest(_rt.MissionTime, CameraRequestKind.LookAt, c.Arg(0), c.Arg(1), 0, p, Layer(c.Arg(5))));
                return true;
            case "DelayedLookAt": // x, y, z (zoom), alpha, view, tunnel (layer), delay, direction
                _rt.Camera(new CameraRequest(_rt.MissionTime, CameraRequestKind.LookAt, c.Arg(0), c.Arg(1), c.Arg(6), p, Layer(c.Arg(5))));
                return true;
            case "SetName":
                script.Name = c.GetStringOrNull(0);
                return true;
            case "GetName":
                result = c.ReturnString(_rt.PlayerName(p));
                return true;
            case "GetMoneyCollectedByNow":
                // The refined credits only; the original's counter is all income (see MissionRuntime.EarnedBy).
                result = _rt.EarnedBy(p);
                return true;
            case "GetMoneySentToBase":
                // What the resource transporters took to the home base, not what was refined: the "send N CR" goals of the
                // two-world missions (LC 311, 313, 334, 342, ...) count it.
                result = _rt.MoneySentToBase(p);
                return true;
            case "GetMoneySentToOrbit" or "GetMoneyFromFinishedMissions":
                // Campaign money (MissionContext.CarryOver); 0 outside a campaign.
                result = c.Name == "GetMoneySentToOrbit" ? _rt.MoneySentToOrbit : _rt.MoneyFromFinishedMissions;
                return true;
            case "EnableSendingToBase":
                script.SendingToBaseEnabled = c.Arg(0) != 0;
                return true;
            case "EnableMilitaryUnitsLimit":
                script.MilitaryUnitsLimitEnabled = c.Arg(0) != 0;
                return true;
            case "SetMilitaryUnitsLimit":
                script.MilitaryUnitsLimit = c.Arg(0);
                return true;
            case "GetMilitaryUnitsLimit":
                result = script.MilitaryUnitsLimit;
                return true;
            case "EnableStatistics":
                script.Statistics = c.Arg(0) != 0;
                return true;
            case "SetAllowGiveUnits":
                script.AllowGiveUnits = c.Arg(0) != 0;
                return true;
            case "SetAllowGiveMoney":
                script.AllowGiveMoney = c.Arg(0) != 0;
                return true;
            case "IsAllowGiveUnits":
                result = script.AllowGiveUnits ? 1 : 0;
                return true;
            case "IsAllowGiveMoney":
                result = script.AllowGiveMoney ? 1 : 0;
                return true;
            case "GetIFF":
                result = 1 << (p & 31);
                return true;
            case "GetIFFNumber":
                result = p;
                return true;
            case "GetRace":
                result = _rt.RaceOf(p);
                return true;
            case "EnableResearch":
                _rt.EnableResearch(p, c.GetString(0), c.Arg(1) != 0);
                return true;
            case "AddResearch":
                _rt.GrantResearch(p, c.GetString(0));
                return true;
            case "CopyResearches":
                if (MissionHandles.IsPlayer(c.Arg(0)))
                    World.ScriptCopyResearch(MissionHandles.PlayerOf(c.Arg(0)), p);
                return true;
            case "EnableBuilding":
                script.SetBuildingEnabled(c.GetString(0), c.Arg(1) != 0);
                return true;
            case "CreateUnit" or "CreateUnitEx":
            {
                var chassis = c.GetStringOrNull(4);
                if (string.IsNullOrEmpty(chassis))
                    return true;
                var weapons = new List<string>();
                for (var i = 5; i <= 8; i++)
                {
                    if (c.GetStringOrNull(i) is { Length: > 0 } w)
                        weapons.Add(w);
                }

                result = _rt.Spawn(weapons.Count > 0 ? $"{chassis} # {string.Join(' ', weapons)}" : chassis, p, c.Arg(0), c.Arg(1), Layer(c.Arg(2)));
                return true;
            }
            case "CreateDefaultUnit": // x, y, z (layer)
                result = _rt.Spawn(_rt.DefaultUnitOf(p), p, c.Arg(0), c.Arg(1), c.ArgumentCount > 2 ? Layer(c.Arg(2)) : 0);
                return true;
        }

        return false;
    }

    private static bool IsBuilding(Unit u) => u.IsStructure && u.Stats.Works is not (WorksKind.Wall or WorksKind.Bridge);

    private bool MatchesUnitFlags(Unit u, int flags)
    {
        var chassis = flags & 0xFF;
        var role = flags & ~0xFF;
        if (chassis is not (0 or 0xFF))
        {
            var ok = ((chassis & 1) != 0 && u.Stats.Movement == Simulation.Navigation.MovementClass.Ground) ||
                     ((chassis & 2) != 0 && u.Stats.Movement == Simulation.Navigation.MovementClass.Hover) ||
                     ((chassis & ~3) != 0 && u.Stats.Movement is Simulation.Navigation.MovementClass.Naval or Simulation.Navigation.MovementClass.Air);
            if (!ok)
                return false;
        }

        if (role == 0)
            return true;
        return ((role & 0x200) != 0 && u.Stats.CanBuild) ||
               ((role & 0x400) != 0 && u.Stats.Harvest?.Mode == HarvestMode.Dig) ||
               ((role & 0x2000) != 0 && u.Weapons.Count > 0) ||
               ((role & 0x20000) != 0 && u.Stats.Harvest?.Mode == HarvestMode.Carry);
    }

    // ------------------------------------------------------------------------------------------- unit methods

    private bool UnitMethod(in NativeCall c, int handle, out int result)
    {
        result = 0;
        var u = Resolve(handle);
        if (u == null && _rt.Elsewhere(handle) is { } away)
        {
            // In the campaign's other world, or in a transporter between the worlds: alive, but not here.
            result = c.Name switch
            {
                "IsLive" => 1,
                "IsInWorld" => !away.InFlight && c.Arg(0) == away.World ? 1 : 0,
                "GetIFFNumber" => away.Owner,
                "GetIFF" => 1 << (away.Owner & 31),
                "GetHP" => away.Unit?.Hp ?? 0,
                "GetMaxHP" => away.Unit?.Stats.MaxHp ?? 0,
                _ => 0,
            };
            return Support.ContainsKey(c.Name);
        }

        if (u == null)
        {
            // Dead or removed: the destroyed-unit cache still answers identity queries during this tick.
            if (_rt.DestroyedOwner(handle) is { } owner && c.Name is "GetIFFNumber" or "GetIFF")
                result = c.Name == "GetIFF" ? 1 << (owner & 31) : owner;
            else if (c.Name == "GetAttacker")
                result = _rt.DestroyedKiller(handle); // UnitDestroyed/BuildingDestroyed handlers ask who killed the unit
            return Support.ContainsKey(c.Name);
        }

        var cell = u.Position.Cell;
        switch (c.Name)
        {
            case "IsLive":
                result = 1;
                return true;
            case "GetHP":
                result = u.Hp;
                return true;
            case "GetMaxHP":
                result = u.Stats.MaxHp;
                return true;
            case "RegenerateHP":
                World.ScriptSetHp(u.Id, u.Stats.MaxHp);
                return true;
            case "GetLocationX":
                result = cell.X;
                return true;
            case "GetLocationY":
                result = cell.Y;
                return true;
            case "GetLocationZ":
                result = u.Layer;
                return true;
            case "DistanceTo":
                result = Dist(cell.X, cell.Y, c.Arg(0), c.Arg(1));
                return true;
            case "GetIFFNumber":
                result = u.Owner;
                return true;
            case "GetIFF":
                result = 1 << (u.Owner & 31);
                return true;
            case "IsInWorld":
                result = c.Arg(0) == _rt.WorldNumber ? 1 : 0;
                return true;
            case "ChangePlayer":
                if (MissionHandles.IsPlayer(c.Arg(0)))
                    _rt.Transfer(u.Id, MissionHandles.PlayerOf(c.Arg(0)));
                return true;
            case "Repaint":
                _rt.Present("Repaint", [u.Id, MissionHandles.IsPlayer(c.Arg(0)) ? MissionHandles.PlayerOf(c.Arg(0)) : -1]);
                return true;
            case "IsEnemy" or "IsNeutral" or "IsAlliance":
            {
                var other = Resolve(c.Arg(0));
                if (other == null)
                    return true;
                var rel = World.Scripting.GetRelation(u.Owner, other.Owner);
                result = rel == (c.Name == "IsEnemy" ? Relation.Enemy : c.Name == "IsNeutral" ? Relation.Neutral : Relation.Ally) ? 1 : 0;
                return true;
            }
            case "IsMoving":
                result = u.IsMoving ? 1 : 0;
                return true;
            case "IsBuilding":
                result = u.IsStructure ? 1 : 0;
                return true;
            case "IsVisible":
                result = Resolve(c.Arg(0)) is { } seen && World.IsVisibleTo(u.Owner, seen) ? 1 : 0;
                return true;
            case "GetAttacker":
                result = u.LastAttackerId; // the simulation's attacker tracking (0: never attacked)
                return true;
            case "ClearAttacker":
                return true;
            // Ammunition weapons' rounds (SimWorld.Support): what the unit carries, at most, and a full refill.
            case "GetAmmo":
                result = SimWorld.AmmoOf(u).Rounds;
                return true;
            case "GetMaxAmmo":
                result = SimWorld.AmmoOf(u).Max;
                return true;
            case "RegenerateAmmo":
                World.ScriptSetAmmo(u.Id, 100);
                return true;
            case "GetShield" or "GetMaxShield" or "GetElectronics" or "GetMaxElectronics" or "GetTemperature" or "GetMaxTemperature":
                result = 0;
                return true;
            case "RegenerateShield" or "RegenerateElectronics" or "RegenerateTemperature":
                return true;
            case "CommandSetHarvestPoint" when u.Stats.Harvest is { Mode: Simulation.Units.HarvestMode.Dig }: // x, y, z (SimWorld.Routes)
                World.Issue(new SetHarvestPointCommand(u.Owner, [u.Id], c.Arg(0), c.Arg(1), c.ArgumentCount > 2 ? Layer(c.Arg(2)) : u.Layer));
                return true;
            case "CommandMove" or "CommandSetHarvestPoint": // x, y, z (layer); other units than harvesters move there
                World.Issue(new MoveCommand(u.Owner, [u.Id], c.Arg(0), c.Arg(1), c.ArgumentCount > 2 ? Layer(c.Arg(2)) : u.Layer));
                return true;
            case "CommandSetContainerSource":
                if (Resolve(c.Arg(0)) is { } mine)
                    World.Issue(new SetContainerSourceCommand(u.Owner, [u.Id], mine.Id));
                return true;
            case "CommandSetContainerDestination":
                if (Resolve(c.Arg(0)) is { } refinery)
                    World.Issue(new SetContainerDestinationCommand(u.Owner, [u.Id], refinery.Id));
                return true;
            // The unit scripts' own orders (Simulation.SimWorld.Behaviour): patrol between where the unit stands and the
            // point, fire at a ground point, hold the position, escort a unit.
            case "CommandPatrol":
                World.Issue(new PatrolCommand(u.Owner, [u.Id], c.Arg(0), c.Arg(1), c.ArgumentCount > 2 ? Layer(c.Arg(2)) : u.Layer));
                return true;
            case "CommandAttackOnPoint":
                World.Issue(new FireAtPointCommand(u.Owner, [u.Id], c.Arg(0), c.Arg(1), c.ArgumentCount > 2 ? Layer(c.Arg(2)) : u.Layer));
                return true;
            case "CommandHoldPosition":
                World.Issue(new HoldPositionCommand(u.Owner, [u.Id]));
                return true;
            case "CommandStop":
                World.Issue(new StopCommand(u.Owner, [u.Id]));
                return true;
            case "CommandLand": // units that cannot land stop instead, as before (SimWorld.Landing)
                World.Issue(SimWorld.CanLand(u) ? new LandCommand(u.Owner, [u.Id]) : new StopCommand(u.Owner, [u.Id]));
                return true;
            case "CommandAttack":
                if (Resolve(c.Arg(0)) is { } target)
                    World.Issue(new AttackCommand(u.Owner, [u.Id], target.Id));
                return true;
            case "CommandEscort":
                if (Resolve(c.Arg(0)) is { } escorted)
                    World.Issue(new EscortCommand(u.Owner, [u.Id], escorted.Id));
                return true;
            case "CommandEnter":
                if (Resolve(c.Arg(0)) is { } entrance)
                    World.Issue(new MoveCommand(u.Owner, [u.Id], entrance.Position.Cell.X, entrance.Position.Cell.Y, entrance.Layer));
                return true;
        }

        return false;
    }

    // ------------------------------------------------------------------------------------------- helpers

    private Unit? Resolve(int handle) => _rt.ResolveUnit(handle);

    /// <summary>A script's z / tunnel argument as a simulation layer (1 underground, anything else the surface).</summary>
    private static int Layer(int z) => z == SimWorld.UndergroundLayer ? SimWorld.UndergroundLayer : SimWorld.SurfaceLayer;

    private void AreaEffect(int mask, int x, int y, int range, bool kill, int layer)
    {
        foreach (var u in World.ScriptUnitsNear(x, y, range, layer).ToList())
        {
            if (u.Owner < 0 || (mask != -1 && ((mask >> (u.Owner & 31)) & 1) == 0))
                continue;
            if (kill)
                World.ScriptKillUnit(u.Id);
            else
                World.ScriptDamageUnit(u.Id, u.Stats.MaxHp / 2);
        }
    }

    private static int Dist(int x1, int y1, int x2, int y2)
    {
        long dx = x1 - x2, dy = y1 - y2;
        return (int)System.Math.Sqrt(dx * dx + dy * dy);
    }

    private static int[] IntArgs(in NativeCall c)
    {
        var args = new int[c.ArgumentCount];
        for (var i = 0; i < args.Length; i++)
            args[i] = c.Arg(i);
        return args;
    }

    /// <summary>Format arguments from <paramref name="first"/> on: string pointers become text (translated when a translate id), others ints.</summary>
    private object?[] FormatArgs(in NativeCall c, int first)
    {
        var args = new object?[Math.Max(0, c.ArgumentCount - first)];
        var inst = c.Instance;
        for (var i = first; i < c.ArgumentCount; i++)
        {
            var value = c.Arg(i);
            var v = (uint)value;
            var isString = (v - ScriptInstance.ReadOnlyBase < (uint)inst.File.ReadOnlyData.Length ||
                            v - ScriptInstance.ArenaBase < (uint)inst.Options.StringArenaSize) && inst.TryReadString(value, out _);
            args[i - first] = isString ? _rt.Translate(inst.ReadString(value)) : value;
        }

        return args;
    }

    private static Dictionary<string, NativeSupport> BuildSupport()
    {
        var map = new Dictionary<string, NativeSupport>(StringComparer.Ordinal);
        void Set(NativeSupport s, params string[] names)
        {
            foreach (var n in names)
                map[n] = s;
        }

        Set(NativeSupport.Implemented,
            "GetPlayer", "RegisterGoal", "EnableGoal", "SetGoalState", "GetGoalState", "IsGoalEnabled", "EndMission",
            "EnableEndMissionButton", "EnableNextMission", "SetTimer", "GetMissionTime", "GetWorldNum", "GetDifficultyLevel",
            "GetPointX", "GetPointY", "GetPointZ", "PointExist", "GetUnit", "GetLeft", "GetTop", "GetRight", "GetBottom",
            "KillArea", "DamageArea", "CreateArtefact", "ResourcesLeftInMoney", "SendCustomEvent", "Distance",
            "ResourcesPerContainer", "SetPriceDivider", "SetTimeDivider",
            "GetEntranceX", "GetEntranceY", "GetEntranceZ", "GetMaxSideColor", "IsPlayer", "EndGame",
            "SetMoney", "AddMoney", "GetMoney", "SetEnemy", "SetNeutral", "SetAlly", "IsEnemy", "IsAlly", "IsNeutral",
            "SetScriptData", "GetScriptData", "SetScriptUnit", "GetScriptUnit", "GiveAllUnitsTo", "GiveAllBuildingsTo", "GiveTo",
            "GetNumberOfUnits", "GetNumberOfBuildings", "IsAlive", "GetStartingPointX", "GetStartingPointY", "IsPointLocated",
            "Victory", "Defeat", "SetName", "GetName", "GetMoneyCollectedByNow", "GetMoneySentToBase", "GetMoneySentToOrbit",
            "GetMoneyFromFinishedMissions", "GetIFF", "GetIFFNumber", "GetRace", "EnableResearch", "AddResearch",
            "CopyResearches", "CreateUnit", "CreateUnitEx", "CreateDefaultUnit",
            "IsLive", "GetHP", "GetMaxHP", "RegenerateHP", "GetLocationX", "GetLocationY", "GetLocationZ", "DistanceTo",
            "IsInWorld", "ChangePlayer", "IsAlliance", "IsMoving", "IsBuilding", "IsVisible", "ShowArea", "HideArea", "GetAttacker",
            "CommandMove", "CommandPatrol", "CommandAttackOnPoint", "CommandSetHarvestPoint", "CommandSetContainerSource", "CommandSetContainerDestination", "CommandStop",
            "CommandHoldPosition", "CommandLand", "CommandAttack", "CommandEscort", "CommandEnter", "LoadScript");
        Set(NativeSupport.Presentation,
            "AddBriefing", "SetConsoleText", "SetConsoleTextCol", "MessageBox", "CallCamera", "LookAt", "DelayedLookAt",
            "SaveCameraPosition", "SaveCameraPosition2", "RestoreCameraPosition", "RestoreCameraPosition2",
            "Rain", "Snow", "Storm", "Wind", "MeteorRain", "Lighting", "Meteor", "SetTime",
            "EnableMissionGoalsButton", "EnableInterface", "EnableCameraMovement", "ShowVideo", "SelectUnit", "Repaint", "TraceD");
        Set(NativeSupport.Recorded,
            "SetAvailableWorlds", "GetAvailableWorlds",
            "EnableAI", "EnableAIFeatures", "EnableAIFeatures2", "ChooseEnemy", "GetMainEnemy",
            "SetMaxTankPlatoonSize", "SetMaxShipPlatoonSize", "SetMaxHelicopterPlatoonSize", "SetNumberOfOffensiveTankPlatoons",
            "SetNumberOfOffensiveShipPlatoons", "SetNumberOfOffensiveHelicopterPlatoons", "SetNumberOfDefensiveTankPlatoons",
            "SetNumberOfDefensiveShipPlatoons", "SetNumberOfDefensiveHelicopterPlatoons", "SetMaxAttackFrequency",
            "GetMaxAttackFrequency", "SetPointToAssemble", "SetPointToGuard", "SetPointToAvoid", "SetPointToQuarter",
            "Attack", "RussianAttack", "AddToMainTargetList", "ClearMainTargetList", "AddToPreferenceList", "ClearPreferenceList",
            "EnableBuilding", "EnableSendingToBase", "EnableMilitaryUnitsLimit", "SetMilitaryUnitsLimit", "GetMilitaryUnitsLimit",
            "EnableStatistics", "SetAllowGiveUnits", "SetAllowGiveMoney", "IsAllowGiveUnits", "IsAllowGiveMoney",
            "ClearAttacker", "GetAmmo", "GetMaxAmmo", "GetShield", "GetMaxShield", "GetElectronics", "GetMaxElectronics",
            "GetTemperature", "GetMaxTemperature", "RegenerateAmmo", "RegenerateShield", "RegenerateElectronics", "RegenerateTemperature");
        return map;
    }
}
