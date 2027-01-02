// Haze over a planet seen from inside or above its air (ManaWebGpuFrameUniform's haze fields; off when haze_color.w is
// 0): the air between the camera and a point, thinning with height, blends the point toward the sunlit air's colour.

// How much of a point a level's Fog hides: exponential height fog integrated along the ray from the camera, thinning above
// its base (fog_shape.x) by fog_shape.y a metre, nothing within fog_shape.z, never more than fog_shape.w.
fn mana_fog_amount(world_position : vec3<f32>) -> f32 {
    let density = frame.fog_color.w;
    if (density <= 0.0) {
        return 0.0;
    }
    let eye = frame.camera_position.xyz;
    let distance = length(world_position - eye);
    let reach = distance - frame.fog_shape.z;
    if (reach <= 0.0) {
        return 0.0;
    }
    var depth = density * reach;
    let falloff = frame.fog_shape.y;
    if (falloff > 0.0) {
        let eye_height = max(eye.y - frame.fog_shape.x, 0.0);
        let point_height = max(world_position.y - frame.fog_shape.x, 0.0);
        let rise = point_height - eye_height;
        let at_eye = exp(-falloff * eye_height);
        // The mean density along the ray: the integral of exp(-falloff * h) over the heights it crosses.
        if (abs(rise) > 0.01) {
            depth = depth * (at_eye - exp(-falloff * point_height)) / (falloff * rise);
        } else {
            depth = depth * at_eye;
        }
    }
    return min(1.0 - exp(-depth), frame.fog_shape.w);
}

// A level's Fog over a shaded colour. sky_colour is the sky toward the horizon behind the point, which the fog takes when
// fog_sun.w is 1 so far ground meets the sky with no line; it glows in the sun's colour looking toward the sun.
fn mana_fog(colour : vec3<f32>, world_position : vec3<f32>, sky_colour : vec3<f32>) -> vec3<f32> {
    let amount = mana_fog_amount(world_position);
    if (amount <= 0.0) {
        return colour;
    }
    let direction = normalize(world_position - frame.camera_position.xyz);
    var fog = frame.fog_color.rgb;
    if (frame.fog_sun.w > 0.5) {
        fog = sky_colour * frame.fog_color.rgb;
    }
    // fog_sun.rgb is zero with no sun.
    let toward_sun = max(dot(direction, -frame.sun_direction.xyz), 0.0);
    fog = fog + frame.fog_sun.rgb * pow(toward_sun, 8.0);
    return mix(colour, fog, amount);
}

// Points along the part of the ray inside the air.
const HazeSamples : i32 = 8;

fn mana_haze(colour : vec3<f32>, world_position : vec3<f32>) -> vec3<f32> {
    let density = frame.haze_color.w;
    if (density <= 0.0) {
        return colour;
    }
    let centre = frame.haze_planet.xyz;
    let radius = frame.haze_planet.w;
    let scale_height = frame.haze_sun.w;
    let top = radius + scale_height * 8.0;

    // Only the stretch inside the air counts, so from orbit the samples are not spent on empty space.
    let eye = frame.camera_position.xyz - centre;
    let surface = world_position - centre;
    let to_surface = surface - eye;
    // Below sea level is water, not air: over a deep floor the ray ends where it meets the sea, or the whole depth counted
    // as the thickest air and greyed the ocean by how deep each patch's height data put its floor.
    var share = 1.0;
    let eye_above = dot(eye, eye) - radius * radius;
    if (eye_above > 0.0 && dot(surface, surface) < radius * radius) {
        let along = dot(eye, normalize(to_surface));
        let meets = along * along - eye_above;
        if (meets > 0.0) {
            share = clamp((-along - sqrt(meets)) / max(length(to_surface), 0.0001), 0.0, 1.0);
        }
    }
    let span = to_surface * share;
    let span_length = length(span);
    if (span_length <= 0.0) {
        return colour;
    }
    let direction = span / span_length;
    let b = dot(eye, direction);
    let c = dot(eye, eye) - top * top;
    let d = b * b - c;
    if (d <= 0.0) {
        return colour;
    }
    let enter = clamp(-b - sqrt(d), 0.0, span_length);
    let step = (span_length - enter) / f32(HazeSamples);

    var depth = 0.0;
    for (var i = 0; i < HazeSamples; i = i + 1) {
        let point = eye + direction * (enter + (f32(i) + 0.5) * step);
        depth = depth + exp(-max(length(point) - radius, 0.0) / scale_height);
    }
    // Squared, as a game's distance fog: the near ground stays clear and the haze closes in toward the horizon.
    let air = density * depth * step;
    let amount = 1.0 - exp(-air * air);

    // Lit where the sun is up over the point, dark air over the night side.
    let lit = smoothstep(-0.12, 0.3, dot(normalize(surface), frame.haze_sun.xyz));
    return mix(colour, frame.haze_color.rgb * lit, amount);
}
