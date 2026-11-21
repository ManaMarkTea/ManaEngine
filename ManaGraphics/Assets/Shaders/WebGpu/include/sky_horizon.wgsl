// The same horizon for the atmosphere, clouds and the simplified sky. Ordinary scenes use world +Y.
fn sky_local_up(planet_eye : vec4<f32>) -> vec3<f32> {
    if (planet_eye.w > 0.5 && dot(planet_eye.xyz, planet_eye.xyz) > 1e-8) {
        return normalize(planet_eye.xyz);
    }
    return vec3<f32>(0.0, 1.0, 0.0);
}
