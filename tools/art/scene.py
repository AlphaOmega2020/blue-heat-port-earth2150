# Blue Heat Port cover/icon scene: Earth (NASA Blue Marble, public domain) wrapped in a volumetric blue flame.
# Run: blender --background --factory-startup --python scene.py -- --out FILE --w W --h H --samples N
#      [--layout icon|cover] [--mask] (mask: Earth alpha only, flames hidden, transparent film)
#      [--ice] (continents under ice)
import bpy, math, sys, os

argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
def arg(name, default):
    return argv[argv.index(name) + 1] if name in argv else default
OUT = arg("--out", "render.png")
W, H = int(arg("--w", "512")), int(arg("--h", "512"))
SAMPLES = int(arg("--samples", "64"))
LAYOUT = arg("--layout", "icon")
MASK = "--mask" in argv
ICE = "--ice" in argv
HERE = os.path.dirname(os.path.abspath(__file__))
DAY = os.path.join(HERE, "dl", "earth_day.jpg")
NIGHT = os.path.join(HERE, "dl", "earth_night.jpg")

bpy.ops.wm.read_factory_settings(use_empty=True)
scene = bpy.context.scene
scene.render.engine = "CYCLES"
prefs = bpy.context.preferences.addons["cycles"].preferences
for kind in ("OPTIX", "CUDA"):
    try:
        prefs.compute_device_type = kind
        prefs.get_devices()
        if any(d.type == kind for d in prefs.devices):
            for d in prefs.devices:
                d.use = d.type == kind
            scene.cycles.device = "GPU"
            break
    except Exception:
        pass
scene.cycles.samples = SAMPLES
scene.cycles.use_denoising = True
scene.cycles.volume_step_rate = 0.5
scene.cycles.volume_max_steps = 512
scene.render.resolution_x, scene.render.resolution_y = W, H
scene.render.resolution_percentage = 100
scene.render.film_transparent = MASK
scene.view_settings.view_transform = "AgX"
scene.view_settings.look = "AgX - High Contrast"
scene.render.image_settings.file_format = "PNG"
scene.render.image_settings.color_mode = "RGBA"
scene.render.image_settings.color_depth = "8"
scene.render.filepath = OUT

def node(nt, kind, loc=(0, 0), **props):
    n = nt.nodes.new(kind)
    n.location = loc
    for k, v in props.items():
        setattr(n, k, v)
    return n

# ---------------------------------------------------------------- world: black space with sparse stars
world = bpy.data.worlds.new("Space")
scene.world = world
world.use_nodes = True
wn = world.node_tree
wn.nodes.clear()
out = node(wn, "ShaderNodeOutputWorld", (600, 0))
bg = node(wn, "ShaderNodeBackground", (400, 0))
coord = node(wn, "ShaderNodeTexCoord", (-600, 0))
vor = node(wn, "ShaderNodeTexVoronoi", (-400, 0))
vor.inputs["Scale"].default_value = 420.0
ramp = node(wn, "ShaderNodeValToRGB", (-150, 0))
ramp.color_ramp.elements[0].position = 0.0
ramp.color_ramp.elements[0].color = (1, 1, 1, 1)
ramp.color_ramp.elements[1].position = 0.035
ramp.color_ramp.elements[1].color = (0, 0, 0, 1)
twinkle = node(wn, "ShaderNodeTexNoise", (-400, -250))
twinkle.inputs["Scale"].default_value = 60.0
mul = node(wn, "ShaderNodeMath", (100, -100), operation="MULTIPLY")
wn.links.new(coord.outputs["Generated"], vor.inputs["Vector"])
wn.links.new(vor.outputs["Distance"], ramp.inputs["Fac"])
wn.links.new(coord.outputs["Generated"], twinkle.inputs["Vector"])
wn.links.new(ramp.outputs["Color"], mul.inputs[0])
wn.links.new(twinkle.outputs["Fac"], mul.inputs[1])
mul2 = node(wn, "ShaderNodeMath", (250, -100), operation="MULTIPLY")
mul2.inputs[1].default_value = 0.0 if MASK else 1.4
wn.links.new(mul.outputs[0], mul2.inputs[0])
wn.links.new(mul2.outputs[0], bg.inputs["Strength"])
wn.links.new(bg.outputs["Background"], out.inputs["Surface"])

# ---------------------------------------------------------------- Earth
bpy.ops.mesh.primitive_uv_sphere_add(segments=256, ring_count=128, radius=1.0)
earth = bpy.context.active_object
earth.name = "Earth"
bpy.ops.object.shade_smooth()
# Turn Europe/Africa towards the camera and tilt the axis like on a globe.
earth.rotation_euler = (math.radians(0), math.radians(-23.4), math.radians(-105))
mat = bpy.data.materials.new("Earth")
mat.use_nodes = True
nt = mat.node_tree
nt.nodes.clear()
mo = node(nt, "ShaderNodeOutputMaterial", (900, 0))
bsdf = node(nt, "ShaderNodeBsdfPrincipled", (600, 0))
uv = node(nt, "ShaderNodeTexCoord", (-900, 0))
day = node(nt, "ShaderNodeTexImage", (-600, 200))
day.image = bpy.data.images.load(DAY)
night = node(nt, "ShaderNodeTexImage", (-600, -200))
night.image = bpy.data.images.load(NIGHT)
nt.links.new(uv.outputs["UV"], day.inputs["Vector"])
nt.links.new(uv.outputs["UV"], night.inputs["Vector"])
# Oceans glossier than land: blue dominance of the day map.
sep = node(nt, "ShaderNodeSeparateColor", (-300, 300))
nt.links.new(day.outputs["Color"], sep.inputs["Color"])
# Blueness independent of brightness (linear colours): B / (R + G).
rg = node(nt, "ShaderNodeMath", (-150, 450), operation="ADD")
nt.links.new(sep.outputs["Red"], rg.inputs[0])
nt.links.new(sep.outputs["Green"], rg.inputs[1])
rg2 = node(nt, "ShaderNodeMath", (-50, 450), operation="ADD")
rg2.inputs[1].default_value = 0.002
nt.links.new(rg.outputs[0], rg2.inputs[0])
oc = node(nt, "ShaderNodeMath", (-100, 300), operation="DIVIDE")
nt.links.new(sep.outputs["Blue"], oc.inputs[0])
nt.links.new(rg2.outputs[0], oc.inputs[1])
if ICE:
    # Continents under snow and glaciers (like the campaign's first globe); the oceans stay as they are.
    land = node(nt, "ShaderNodeMapRange", (100, 600), interpolation_type="SMOOTHSTEP")
    land.inputs["From Min"].default_value = 0.95
    land.inputs["From Max"].default_value = 0.62
    nt.links.new(oc.outputs[0], land.inputs["Value"])
    bw = node(nt, "ShaderNodeRGBToBW", (-300, 600))
    nt.links.new(day.outputs["Color"], bw.inputs["Color"])
    relief = node(nt, "ShaderNodeMapRange", (-100, 600))
    relief.inputs["From Min"].default_value = 0.05
    relief.inputs["From Max"].default_value = 0.6
    relief.inputs["To Min"].default_value = 0.72
    relief.inputs["To Max"].default_value = 1.08
    nt.links.new(bw.outputs["Val"], relief.inputs["Value"])
    ice = node(nt, "ShaderNodeMix", (300, 600), data_type="RGBA", blend_type="MULTIPLY")
    ice.inputs["Factor"].default_value = 1.0
    ice.inputs[6].default_value = (0.82, 0.90, 0.98, 1)
    nt.links.new(relief.outputs["Result"], ice.inputs[7])
    icy = node(nt, "ShaderNodeMix", (450, 450), data_type="RGBA")
    nt.links.new(land.outputs["Result"], icy.inputs["Factor"])
    nt.links.new(day.outputs["Color"], icy.inputs[6])
    nt.links.new(ice.outputs[2], icy.inputs[7])
    nt.links.new(icy.outputs[2], bsdf.inputs["Base Color"])
else:
    nt.links.new(day.outputs["Color"], bsdf.inputs["Base Color"])
rough = node(nt, "ShaderNodeMapRange", (100, 300))
rough.inputs["From Min"].default_value = 0.6
rough.inputs["From Max"].default_value = 1.0
rough.inputs["To Min"].default_value = 0.85
rough.inputs["To Max"].default_value = 0.55
bsdf.inputs["Specular IOR Level"].default_value = 0.0 if ICE else 0.15
nt.links.new(oc.outputs[0], rough.inputs["Value"])
nt.links.new(rough.outputs["Result"], bsdf.inputs["Roughness"])
# City lights on the night side: night map × (1 − lit), lit from the normal against the sun direction.
geo = node(nt, "ShaderNodeNewGeometry", (-600, -450))
sun_dir = node(nt, "ShaderNodeCombineXYZ", (-600, -600))
SUN = (-0.70, -0.62, 0.35)
sun_dir.inputs[0].default_value, sun_dir.inputs[1].default_value, sun_dir.inputs[2].default_value = SUN
dot = node(nt, "ShaderNodeVectorMath", (-350, -500), operation="DOT_PRODUCT")
nt.links.new(geo.outputs["Normal"], dot.inputs[0])
nt.links.new(sun_dir.outputs["Vector"], dot.inputs[1])
dark = node(nt, "ShaderNodeMapRange", (-150, -500))
dark.inputs["From Min"].default_value = 0.15
dark.inputs["From Max"].default_value = -0.15
nt.links.new(dot.outputs["Value"], dark.inputs["Value"])
lights = node(nt, "ShaderNodeMix", (150, -300), data_type="RGBA", blend_type="MULTIPLY")
lights.inputs["Factor"].default_value = 1.0
nt.links.new(night.outputs["Color"], lights.inputs[6])
nt.links.new(dark.outputs["Result"], lights.inputs[7])
tint = node(nt, "ShaderNodeMix", (350, -300), data_type="RGBA", blend_type="MULTIPLY")
tint.inputs["Factor"].default_value = 1.0
tint.inputs[7].default_value = (1.0, 0.72, 0.42, 1)
nt.links.new(lights.outputs[2], tint.inputs[6])
nt.links.new(tint.outputs[2], bsdf.inputs["Emission Color"])
bsdf.inputs["Emission Strength"].default_value = 2.2
nt.links.new(bsdf.outputs["BSDF"], mo.inputs["Surface"])
earth.data.materials.append(mat)

# ---------------------------------------------------------------- thin atmosphere rim
bpy.ops.mesh.primitive_uv_sphere_add(segments=128, ring_count=64, radius=1.025)
atmo = bpy.context.active_object
atmo.name = "Atmosphere"
bpy.ops.object.shade_smooth()
am = bpy.data.materials.new("Atmosphere")
am.use_nodes = True
an = am.node_tree
an.nodes.clear()
ao = node(an, "ShaderNodeOutputMaterial", (600, 0))
lw = node(an, "ShaderNodeLayerWeight", (-400, 0))
lw.inputs["Blend"].default_value = 0.35
pw = node(an, "ShaderNodeMath", (-200, 0), operation="POWER")
pw.inputs[1].default_value = 2.2
em = node(an, "ShaderNodeEmission", (0, -100))
em.inputs["Color"].default_value = (0.25, 0.6, 1.0, 1)
em.inputs["Strength"].default_value = 1.1
tr = node(an, "ShaderNodeBsdfTransparent", (0, 100))
mix = node(an, "ShaderNodeMixShader", (300, 0))
an.links.new(lw.outputs["Facing"], pw.inputs[0])
an.links.new(pw.outputs[0], mix.inputs["Fac"])
an.links.new(tr.outputs[0], mix.inputs[1])
an.links.new(em.outputs[0], mix.inputs[2])
an.links.new(mix.outputs[0], ao.inputs["Surface"])
atmo.data.materials.append(am)

# ---------------------------------------------------------------- the blue flame: an emissive volume shell
bpy.ops.mesh.primitive_uv_sphere_add(segments=96, ring_count=48, radius=1.9)
flame = bpy.context.active_object
flame.name = "Flame"
fm = bpy.data.materials.new("BlueFlame")
fm.use_nodes = True
fn = fm.node_tree
fn.nodes.clear()
fo = node(fn, "ShaderNodeOutputMaterial", (1400, 0))
tc = node(fn, "ShaderNodeTexCoord", (-1400, 0))
# r = distance from the centre; dir = direction.
length = node(fn, "ShaderNodeVectorMath", (-1150, 200), operation="LENGTH")
norm = node(fn, "ShaderNodeVectorMath", (-1150, 0), operation="NORMALIZE")
fn.links.new(tc.outputs["Object"], length.inputs[0])
fn.links.new(tc.outputs["Object"], norm.inputs[0])
# Flame tongues: noise over the direction (fine across, stretched along the radius) and the radius (slow).
dscale = node(fn, "ShaderNodeVectorMath", (-950, 0), operation="SCALE")
dscale.inputs["Scale"].default_value = 2.2
fn.links.new(norm.outputs["Vector"], dscale.inputs[0])
rscale = node(fn, "ShaderNodeMath", (-950, 250), operation="MULTIPLY")
rscale.inputs[1].default_value = 1.1
fn.links.new(length.outputs["Value"], rscale.inputs[0])
noise = node(fn, "ShaderNodeTexNoise", (-700, 0), noise_dimensions="4D")
noise.inputs["Scale"].default_value = 2.4
noise.inputs["Detail"].default_value = 9.0
noise.inputs["Roughness"].default_value = 0.62
noise.inputs["Distortion"].default_value = 0.35
fn.links.new(dscale.outputs["Vector"], noise.inputs["Vector"])
fn.links.new(rscale.outputs[0], noise.inputs["W"])
# Second, finer layer for licks and sparks.
dscale2 = node(fn, "ShaderNodeVectorMath", (-950, -250), operation="SCALE")
dscale2.inputs["Scale"].default_value = 9.0
fn.links.new(norm.outputs["Vector"], dscale2.inputs[0])
rscale2 = node(fn, "ShaderNodeMath", (-950, -450), operation="MULTIPLY")
rscale2.inputs[1].default_value = 3.0
fn.links.new(length.outputs["Value"], rscale2.inputs[0])
noise2 = node(fn, "ShaderNodeTexNoise", (-700, -300), noise_dimensions="4D")
noise2.inputs["Scale"].default_value = 3.0
noise2.inputs["Detail"].default_value = 6.0
noise2.inputs["Roughness"].default_value = 0.55
fn.links.new(dscale2.outputs["Vector"], noise2.inputs["Vector"])
fn.links.new(rscale2.outputs[0], noise2.inputs["W"])
nmix = node(fn, "ShaderNodeMath", (-450, -100), operation="MULTIPLY_ADD")
nmix.inputs[1].default_value = 0.65
fn.links.new(noise.outputs["Fac"], nmix.inputs[0])
fn.links.new(noise2.outputs["Fac"], nmix.inputs[2])
nmix2 = node(fn, "ShaderNodeMath", (-300, -100), operation="MULTIPLY_ADD")
nmix2.inputs[1].default_value = 1.0
nmix2.inputs[2].default_value = 0.0
fn.links.new(nmix.outputs[0], nmix2.inputs[0])
# Height of the flame at this direction: 0.12 .. 0.75 above the surface; the tongue fades towards its tip.
height = node(fn, "ShaderNodeMapRange", (-100, -100))
height.inputs["From Min"].default_value = 0.64
height.inputs["From Max"].default_value = 0.90
height.inputs["To Min"].default_value = 0.04
height.inputs["To Max"].default_value = 0.85
fn.links.new(nmix2.outputs[0], height.inputs["Value"])
above = node(fn, "ShaderNodeMath", (-100, 250), operation="SUBTRACT")
above.inputs[1].default_value = 1.0
fn.links.new(length.outputs["Value"], above.inputs[0])
frac = node(fn, "ShaderNodeMath", (100, 100), operation="DIVIDE")
fn.links.new(above.outputs[0], frac.inputs[0])
fn.links.new(height.outputs["Result"], frac.inputs[1])
# 1 at the surface, 0 at the tongue's tip, eased.
tip = node(fn, "ShaderNodeMapRange", (300, 100), interpolation_type="SMOOTHSTEP")
tip.inputs["From Min"].default_value = 1.0
tip.inputs["From Max"].default_value = 0.0
fn.links.new(frac.outputs[0], tip.inputs["Value"])
inside = node(fn, "ShaderNodeMath", (300, 300), operation="GREATER_THAN")
inside.inputs[1].default_value = 0.985
fn.links.new(length.outputs["Value"], inside.inputs[0])
heat0 = node(fn, "ShaderNodeMath", (500, 150), operation="MULTIPLY")
fn.links.new(tip.outputs["Result"], heat0.inputs[0])
fn.links.new(inside.outputs[0], heat0.inputs[1])
# Burn mainly round the outline as the camera sees it (a corona); a faint sheen over the Earth's face.
sepd = node(fn, "ShaderNodeSeparateXYZ", (300, 450))
fn.links.new(norm.outputs["Vector"], sepd.inputs[0])
facing = node(fn, "ShaderNodeMath", (450, 450), operation="ABSOLUTE")
fn.links.new(sepd.outputs["Y"], facing.inputs[0])
limb = node(fn, "ShaderNodeMapRange", (600, 450), interpolation_type="SMOOTHSTEP")
limb.inputs["From Min"].default_value = 0.30
limb.inputs["From Max"].default_value = 0.92
limb.inputs["To Min"].default_value = 1.0
limb.inputs["To Max"].default_value = 0.025
fn.links.new(facing.outputs[0], limb.inputs["Value"])
heatl = node(fn, "ShaderNodeMath", (650, 300), operation="MULTIPLY")
fn.links.new(heat0.outputs[0], heatl.inputs[0])
fn.links.new(limb.outputs["Result"], heatl.inputs[1])
# Tall tongues burn hotter at their base than the low licks between them.
hnorm = node(fn, "ShaderNodeMapRange", (650, 550))
hnorm.inputs["From Min"].default_value = 0.04
hnorm.inputs["From Max"].default_value = 0.85
hnorm.inputs["To Min"].default_value = 0.42
hnorm.inputs["To Max"].default_value = 1.0
fn.links.new(height.outputs["Result"], hnorm.inputs["Value"])
heat = node(fn, "ShaderNodeMath", (800, 300), operation="MULTIPLY")
fn.links.new(heatl.outputs[0], heat.inputs[0])
fn.links.new(hnorm.outputs["Result"], heat.inputs[1])
heat2 = node(fn, "ShaderNodeMath", (650, 150), operation="POWER")
heat2.inputs[1].default_value = 2.4
fn.links.new(heat.outputs[0], heat2.inputs[0])
# Colour by heat: deep blue at the tips, electric blue, cyan, white-hot at the base.
colors = node(fn, "ShaderNodeValToRGB", (850, 250))
cr = colors.color_ramp
cr.elements[0].position = 0.0
cr.elements[0].color = (0.01, 0.02, 0.45, 1)
cr.elements[1].position = 1.0
cr.elements[1].color = (0.75, 0.92, 1.0, 1)
for pos, col in ((0.2, (0.02, 0.08, 1.0, 1)), (0.5, (0.04, 0.32, 1.0, 1)), (0.8, (0.2, 0.7, 1.0, 1))):
    e = cr.elements.new(pos)
    e.color = col
fn.links.new(heat2.outputs[0], colors.inputs["Fac"])
strength = node(fn, "ShaderNodeMath", (850, 0), operation="MULTIPLY")
strength.inputs[1].default_value = 5.5
fn.links.new(heat2.outputs[0], strength.inputs[0])
vol = node(fn, "ShaderNodeEmission", (1150, 0))
fn.links.new(colors.outputs["Color"], vol.inputs["Color"])
fn.links.new(strength.outputs[0], vol.inputs["Strength"])
fn.links.new(vol.outputs[0], fo.inputs["Volume"])
flame.data.materials.append(fm)
flame.hide_render = MASK

# ---------------------------------------------------------------- light and camera
bpy.ops.object.light_add(type="SUN")
sun = bpy.context.active_object
sun.data.energy = 6.0
sun.data.color = (1.0, 0.96, 0.9)
sun.data.angle = math.radians(0.6)
# Point the sun along -SUN (light travels from the SUN direction towards the origin).
import mathutils
sun.rotation_euler = mathutils.Vector(SUN).to_track_quat("Z", "Y").to_euler()

bpy.ops.object.camera_add()
cam = bpy.context.active_object
scene.camera = cam
cam.data.lens = 50
if LAYOUT == "cover":
    # Wide shot: Earth on the right third, room for the title on the left.
    cam.location = (0.0, -9.2, 0.25)
    cam.rotation_euler = (math.radians(88.4), 0, 0)
    cam.data.shift_x = -0.17
else:
    cam.location = (0.0, -5.4, 0.0)
    cam.rotation_euler = (math.radians(90), 0, 0)

bpy.ops.render.render(write_still=True)
print("RENDERED", OUT)
