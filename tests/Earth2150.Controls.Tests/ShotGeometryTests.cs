using Earth2150.World;
using Godot;
using Xunit;

namespace Earth2150.Controls.Tests;

/// <summary>
/// Beams and projectiles are drawn from the weapon's muzzle to the target's aim point (World/ShotGeometry): a beam ends
/// exactly at its target, whatever the parent's transform, and a projectile never flies past its aim point.
/// </summary>
public class ShotGeometryTests
{
    private const float Epsilon = 1e-4f;

    private static void Near(Vector3 expected, Vector3 actual) =>
        Assert.True(expected.DistanceTo(actual) < Epsilon, $"expected {expected}, got {actual}");

    [Fact]
    public void Beam_endpoint_is_relative_to_the_effect()
    {
        // The effect sits at the muzzle; its endpoint is local. Passing the world position as is (the bug before
        // 2026-10-22) put every beam's end at muzzle + target: far past the target, parallel to the others.
        var muzzle = new Vector3(100.2f, 3.4f, 57.8f);
        var target = new Vector3(104.5f, 3.1f, 60.0f);
        var local = ShotGeometry.LocalTarget(Basis.Identity, muzzle, target);
        Near(target - muzzle, local);
        Near(target, muzzle + local);
        Assert.True(local.Length() < 6f); // a laser's range, not the map coordinates
    }

    [Fact]
    public void Beam_endpoint_holds_under_a_turned_and_scaled_parent()
    {
        var parent = new Transform3D(new Basis(Vector3.Up, 0.7f).Scaled(new Vector3(2f, 2f, 2f)), new Vector3(5, 1, -3));
        var muzzle = new Vector3(10, 2, 10);
        var target = new Vector3(14, 2.5f, 7);
        var local = ShotGeometry.LocalTarget(parent.Basis, muzzle, target);
        // The effect node at the muzzle with no rotation of its own: its local offset turned back into world space.
        Near(target, muzzle + parent.Basis * local);
    }

    [Fact]
    public void Muzzle_follows_the_turret_and_cycles_the_barrels()
    {
        var turret = new Transform3D(new Basis(Vector3.Up, Mathf.Pi / 2), new Vector3(20, 1, 30));
        Vector3[] markers = [new(0.22f, 0.04f, 0.18f), new(0.22f, 0.04f, -0.21f)];
        Near(turret * markers[0], ShotGeometry.Muzzle(turret, markers, 0));
        Near(turret * markers[1], ShotGeometry.Muzzle(turret, markers, 1));
        Near(turret * markers[0], ShotGeometry.Muzzle(turret, markers, 2));
        Near(turret.Origin, ShotGeometry.Muzzle(turret, [], 3)); // no markers: the weapon's origin
        // A turret turned a quarter: the barrel 0.22 ahead points along the turned axis.
        Assert.True(Mathf.Abs(ShotGeometry.Muzzle(turret, markers, 0).Z - (30 - 0.22f)) < 0.01f);
    }

    [Fact]
    public void Aim_point_follows_the_models_pose()
    {
        var hovering = new Transform3D(Basis.Identity, new Vector3(3, 2.5f, 4));
        Near(new Vector3(3, 2.8f, 4), ShotGeometry.OnModel(hovering, 0.3f));
        var tilted = new Transform3D(new Basis(Vector3.Right, 0.3f), new Vector3(3, 1, 4));
        Near(tilted * new Vector3(0, 0.3f, 0), ShotGeometry.OnModel(tilted, 0.3f));
    }

    [Theory]
    [InlineData(0f, 0f)]
    [InlineData(2f, 0.5f)]
    [InlineData(4f, 1f)]
    [InlineData(5f, 1f)] // past the aim point (a step over it): never further than the target
    public void Projectile_flies_the_straight_line_to_the_aim_point(float along, float expected)
    {
        var start = new Vector2(10, 10);
        var aim = new Vector2(14, 10);
        var position = new Vector2(10 + along, 10);
        var progress = ShotGeometry.Progress(start, position, aim);
        Assert.Equal(expected, progress, 3);
        var muzzle = new Vector3(10.2f, 1.14f, 10);
        var end = new Vector3(14, 2.07f, 10);
        var point = ShotGeometry.Along(muzzle, end, progress, ground: 0f, clearance: 0f);
        Near(muzzle.Lerp(end, expected), point);
    }

    [Fact]
    public void Shots_without_a_line_of_fire_stay_above_the_ground()
    {
        var point = ShotGeometry.Along(new Vector3(0, 1, 0), new Vector3(10, 1, 0), 0.5f, ground: 3f, clearance: 0.15f);
        Assert.Equal(3.15f, point.Y, 4);
        Assert.Equal(5f, point.X, 4);
    }
}
