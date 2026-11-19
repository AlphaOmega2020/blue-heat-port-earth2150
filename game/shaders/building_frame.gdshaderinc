// The outline of a selection frame (World/UnitOverlays.cs, World/BuildingFrames.cs): a rectangle with rounded corners
// along the frame's own axes, a line of constant width on screen with a soft glow mostly outside it. Shared by the
// building frames drawn over the ground and the water (shaders/building_frames.gdshader) and the ring of units,
// underground buildings and bridge pieces (SelectionRing).

// Signed distance (world units) from p to the outline with half sides h and corner radius r, both in the frame's axes;
// grad is its gradient in the same axes.
float bf_distance(vec2 p, vec2 h, float r, out vec2 grad) {
	vec2 w = abs(p) - h + r;
	vec2 q = max(w, 0.0);
	float outside = length(q);
	float g = max(w.x, w.y);
	vec2 n = g > 0.0 ? q / max(outside, 1e-6) : (w.x > w.y ? vec2(1.0, 0.0) : vec2(0.0, 1.0));
	grad = n * vec2(p.x < 0.0 ? -1.0 : 1.0, p.y < 0.0 ? -1.0 : 1.0);
	return (g > 0.0 ? outside : g) - r;
}

// Coverage of the line and its glow at a distance d (world units) from the outline, given world units per pixel across
// it: the line is line_px wide on screen, scaled with the interface; inside the outline only a fainter glow.
float bf_coverage(float d, float per_px, float line_px, float ui_scale) {
	float distance_px = abs(d) / max(per_px, 1e-5);
	float line = 1.0 - smoothstep(line_px * ui_scale * 0.5 - 0.5, line_px * ui_scale * 0.5 + 0.5, distance_px);
	float glow = exp(-distance_px / (2.5 * ui_scale)) * (d > 0.0 ? 0.35 : 0.2);
	return max(line, glow);
}
