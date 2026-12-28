// The catalogue's stars and constellation lines, shared by skybox.wgsl and skybox_mobile.wgsl. Both declare `sky`
// (SkyboxUniform) and `constellations` (binding 4, ConstellationTable from constellations.wgsl).

// The catalogue's real stars, and the lines joining them when asked, for a direction in the sky's own frame
// (east, up, north). Turned into the equatorial frame the catalogue is written in, so they rise and set with the date.
fn to_equatorial(direction : vec3<f32>) -> vec3<f32> {
    return sky.celestial_east.xyz * direction.x + sky.celestial_up.xyz * direction.y + sky.celestial_north.xyz * direction.z;
}

fn has_celestial_frame() -> bool {
    return dot(sky.celestial_up.xyz, sky.celestial_up.xyz) > 0.5;
}

// The patch of sky a direction is in, as ManaConstellationCells.CellOf.
fn sky_cell(direction : vec3<f32>) -> u32 {
    let size = abs(direction);
    var face = 4u;
    var across = direction.xy / size.z;
    var along = direction.z;
    if (size.x >= size.y && size.x >= size.z) {
        face = 0u;
        across = direction.yz / size.x;
        along = direction.x;
    } else if (size.y >= size.z) {
        face = 2u;
        across = direction.xz / size.y;
        along = direction.y;
    }
    if (along < 0.0) {
        face = face + 1u;
    }
    let square = vec2<u32>(clamp((across * 0.5 + 0.5) * f32(SKY_CELLS), vec2<f32>(0.0), vec2<f32>(f32(SKY_CELLS) - 1.0)));
    return (face * SKY_CELLS + square.y) * SKY_CELLS + square.x;
}

fn catalogue_stars(direction : vec3<f32>) -> vec3<f32> {
    if (!has_celestial_frame()) {
        return vec3<f32>(0.0);
    }
    let equatorial = to_equatorial(direction);

    // Only what lies near this patch of sky: all of it for every pixel cost 4.7 ms of a 4K frame.
    let cell = sky_cell(equatorial);
    let near_stars = constellations.near[cell * 2u];
    let near_segments = constellations.near[cell * 2u + 1u];

    var total = vec3<f32>(0.0);
    for (var word = 0u; word < 4u; word = word + 1u) {
        var left = near_stars[word];
        while (left != 0u) {
            let i = word * 32u + firstTrailingBit(left);
            left = left & (left - 1u);
            let star = constellations.stars[i];
            // Squared angle between them; stars further than about 0.8 degrees add nothing (ManaConstellationCells.StarReach).
            let angle_squared = 2.0 * (1.0 - dot(equatorial, star.xyz));
            if (angle_squared > 0.0002) {
                continue;
            }
            let magnitude = star.w;
            let sigma = 0.0013 * (1.0 + 0.3 * clamp(2.5 - magnitude, 0.0, 3.0));
            let brightness = 2.4 * pow(0.55, magnitude);
            let warmth = constellations.warmth[i / 4u][i % 4u];
            let colour = mix(mix(vec3<f32>(0.7, 0.8, 1.0), vec3<f32>(1.0, 0.95, 0.88), clamp(warmth * 2.0, 0.0, 1.0)), vec3<f32>(1.0, 0.55, 0.35), clamp(warmth * 2.0 - 1.0, 0.0, 1.0));
            total = total + colour * brightness * exp(-angle_squared / (2.0 * sigma * sigma));
        }
    }

    let lines = sky.celestial_east.w;
    if (lines > 0.0) {
        // Each figure's lines come up as the view turns toward it: where the camera looks, in the stars' frame.
        let view_centre = to_equatorial(normalize(sky.gaze.xyz));
        var line = 0.0;
        for (var word = 0u; word < 4u; word = word + 1u) {
            var left = near_segments[word];
            while (left != 0u) {
                let i = word * 32u + firstTrailingBit(left);
                left = left & (left - 1u);
                let pair = constellations.segments[i];
                let gaze = dot(view_centre, constellations.centres[pair.z].xyz);
                // Full within about 20 degrees of the figure's middle, gone past about 45.
                let shown = select(smoothstep(0.707, 0.94, gaze), 1.0, lines > 1.5);
                if (shown <= 0.0) {
                    continue;
                }
                let a = constellations.stars[pair.x].xyz;
                let b = constellations.stars[pair.y].xyz;
                let normal = normalize(cross(a, b));
                // Between the two ends, and within a pixel or so of the great circle joining them.
                let side_a = dot(cross(a, equatorial), normal);
                let side_b = dot(cross(equatorial, b), normal);
                if (side_a > 0.0 && side_b > 0.0) {
                    line = max(line, shown * (1.0 - smoothstep(0.0, 0.0011, abs(dot(equatorial, normal)))));
                }
            }
        }
        total = total + vec3<f32>(0.35, 0.5, 0.8) * line * 0.22 * min(lines, 1.0);
    }
    return total;
}
