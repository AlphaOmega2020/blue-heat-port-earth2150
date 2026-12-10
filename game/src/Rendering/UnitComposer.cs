using Earth2150.Core;
using Earth2150.Formats.Par;
using Godot;

namespace Earth2150.Rendering;

/// <summary>
/// Assembles EFTBP's designer units: a chassis mesh with weapon meshes on its cannon mounts (attachments 0..3) and
/// optional sub-weapons hung on a weapon part's MI marker (minus the sub-weapon's IN offset), as the original renderer does.
/// Blueprint strings use the objdef.txt notation: "CHASSIS # WEAPON@SUB WEAPON2".
/// </summary>
public static class UnitComposer
{
    public const string TurretGroup = "e2150_turret";
    /// <summary>Godot yaw of a turret's mount centre (radians); live aiming is added on top of it.</summary>
    public const string BaseYawMeta = "e2150_base_yaw";

    public static string Blueprint(ObjDefEntry entry) =>
        entry.Name + " # " + string.Join(" ", entry.Mounts.Select(m => m.SubWeapon == null ? m.Weapon : $"{m.Weapon}@{m.SubWeapon}"));

    public static Node3D? Compose(string blueprint)
    {
        var parts = blueprint.Split('#', 2);
        var chassisName = parts[0].Trim();
        var chassis = InstantiateEntity(chassisName, out var chassisInfo);
        if (chassis == null)
            return null;

        var mounts = parts.Length > 1 ? parts[1].Split(' ', StringSplitOptions.RemoveEmptyEntries) : [];
        for (var slot = 0; slot < mounts.Length && slot < 4; slot++)
        {
            var names = mounts[slot].Split('@');
            var weapon = InstantiateEntity(names[0], out var weaponInfo);
            if (weapon == null || chassisInfo?.Attachments[MeshInfo.FirstCannon + slot] is not { } mount)
                continue;

            // The turret node rotates in place for aiming; the visible position is the full-precision cannon vector.
            var turret = new Node3D { Name = $"Turret{slot + 1}", Position = chassisInfo.CannonPositions[slot] ?? mount.Position, Rotation = new Vector3(0, mount.Yaw, 0) };
            turret.SetMeta("yaw_half_range", mount.YawHalfRange);
            turret.SetMeta(BaseYawMeta, mount.Yaw);
            turret.AddToGroup(TurretGroup);
            chassis.AddChild(turret);
            turret.AddChild(weapon);

            if (names.Length > 1 && weaponInfo != null)
                AttachSubWeapon(weapon, weaponInfo, names[1]);
        }

        return chassis;
    }

    /// <summary>
    /// Sub-weapons (and banners) sit on the weapon's own cannon slot 0 on top of the turret, minus their IN offset.
    /// (A weapon's MI markers are its barrel muzzles, used for projectiles and effects.)
    /// </summary>
    private static void AttachSubWeapon(Node3D weapon, MeshInfo weaponInfo, string subName)
    {
        var sub = InstantiateEntity(subName, out var subInfo);
        if (sub == null)
            return;

        var anchor = weaponInfo.CannonPositions[0] ?? weaponInfo.Attachments[MeshInfo.FirstCannon]?.Position ?? Vector3.Zero;
        var offset = subInfo?.Attachments[MeshInfo.Interface]?.Position ?? Vector3.Zero;
        sub.Position = anchor - offset;
        weapon.AddChild(sub);
    }

    /// <summary>
    /// Applies a player's identity: side-colour surfaces use the player's frame of the 16-colour SIDECOLOR textures
    /// (<see cref="GameAssets.ColorFrameOf"/>), and the generic banner becomes the faction's banner. A mod's replacement
    /// model wears the colour on the surfaces whose material keeps "sidecolor" in its name.
    /// </summary>
    public static void ApplyPlayer(Node3D model, int player, ParFaction faction)
    {
        var colorIndex = GameAssets.ColorFrameOf(player);
        var banner = faction switch
        {
            ParFaction.UCS => "Textures\\BannerUCS.tex",
            ParFaction.LC => "Textures\\BANNERLC.tex",
            _ => "Textures\\BANNERED.tex",
        };

        foreach (var node in model.FindChildren("*", nameof(MeshInstance3D), recursive: true, owned: false))
        {
            if (node is not MeshInstance3D instance || instance.Mesh == null)
                continue;
            for (var s = 0; s < instance.Mesh.GetSurfaceCount(); s++)
            {
                var name = instance.Mesh.SurfaceGetMaterial(s)?.ResourceName ?? "";
                // The texture is named here, not taken from the material: the glTF export turns "sidecolor.tex" into "sidecolor_tex".
                if (name.Contains("sidecolor"))
                    instance.SetSurfaceOverrideMaterial(s, GameAssets.GetMeshMaterial(name.Contains("sidecolorb") ? "Textures\\SIDECOLORB.tex" : "Textures\\SIDECOLOR.tex", colorIndex));
                else if (name.EndsWith("\\banner.tex"))
                    instance.SetSurfaceOverrideMaterial(s, GameAssets.GetMeshMaterial(banner));
            }
        }
    }

    /// <summary>Faction of a blueprint's chassis according to the rules.</summary>
    public static ParFaction FactionOf(string blueprint) =>
        GameAssets.Rules.Find(blueprint.Split('#')[0].Trim())?.Faction ?? ParFaction.ED;

    /// <summary>Mesh name of a blueprint's chassis: the one the rules give, else the type's own name.</summary>
    public static string MeshOf(string blueprint)
    {
        var type = blueprint.Split('#')[0].Trim();
        return GameAssets.Rules.Find(type)?.Mesh ?? type;
    }

    private static Node3D? InstantiateEntity(string entityName, out MeshInfo? info)
    {
        var path = $"meshes\\{MeshOf(entityName)}.msh";
        info = GameAssets.GetMeshInfo(path);
        var node = GameAssets.InstantiateMesh(path);
        if (node != null)
            node.Name = entityName;
        return node;
    }
}
