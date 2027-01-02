struct VertexOutput {
    @builtin(position) clip_position : vec4<f32>,
    @location(0) color : vec4<f32>,
    @location(1) uv0 : vec2<f32>,
    @location(2) world_position : vec3<f32>,
    @location(3) world_normal : vec3<f32>,
#if MANA_INSTANCED
    @location(4) @interpolate(flat) instance : u32,
#endif
    // The position less the camera's, worked out exactly (include/camera_relative.wgsl) for the shadow lookups.
    @location(5) relative_position : vec3<f32>,
};

#include "include/uniforms.wgsl"
#include "include/point_lights.wgsl"

@group(0) @binding(0) var<uniform> frame : FrameUniform;
#include "include/shadows.wgsl"
#if MANA_POINT_SHADOWS
#include "include/point_shadows.wgsl"
#endif
#include "include/probe_volume.wgsl"
#include "include/haze.wgsl"
#include "include/camera_relative.wgsl"
#if MANA_INSTANCED
// Instanced (ManaWebGpuMaterialPass batches meshes alike): each instance's object uniform from an array, copied into
// `object` at the top of each stage so the rest of the shader reads it as the single-mesh build does.
@group(1) @binding(0) var<storage, read> mana_objects : array<ObjectUniform>;
var<private> object : ObjectUniform;
#else
@group(1) @binding(0) var<uniform> object : ObjectUniform;
#endif
@group(1) @binding(1) var color_sampler : sampler;
@group(1) @binding(2) var color_texture : texture_2d<f32>;
@group(1) @binding(3) var environment_map : texture_cube<f32>;
@group(1) @binding(4) var irradiance_map : texture_cube<f32>;
@group(1) @binding(5) var prefiltered_reflection_map : texture_cube<f32>;
@group(1) @binding(6) var brdf_lut : texture_2d<f32>;
@group(1) @binding(7) var clamp_sampler : sampler;

// The rest of the material's maps. Every one is always bound: an unassigned channel gets a neutral 1x1
// -- white for the multiplied ones, (0.5, 0.5, 1) for the normal -- so "no map" needs no branch here.
@group(1) @binding(8) var normal_texture : texture_2d<f32>;
@group(1) @binding(9) var emission_texture : texture_2d<f32>;
@group(1) @binding(10) var metallic_texture : texture_2d<f32>;
@group(1) @binding(11) var roughness_texture : texture_2d<f32>;
@group(1) @binding(12) var occlusion_texture : texture_2d<f32>;
@group(1) @binding(13) var opacity_texture : texture_2d<f32>;

const PI : f32 = 3.14159265359;

// How much sky and fill light is left in the sun's shadow; the floor keeps 0.35 of its light there (grid.wgsl).
const ShadowedAmbient : f32 = 0.45;

const StandOutEdge : f32 = 0.34;
const StandOutTop : f32 = 0.09;
const StandOutAll : f32 = 0.016;
// Something being built (MeshRendererComponent.BuiltTo): how thick the white-hot edge is, metres; how fast the layers under it
// cool, per metre; and the layers' lines, radians per metre.
const BuiltEdge : f32 = 0.03;
const BuiltCooling : f32 = 9.0;
const BuiltLayers : f32 = 160.0;

// A swaying mesh's bend at a vertex (ManaRenderMeshInstance.Sway): leaning downwind with the breeze and its gusts, rocking
// round that lean and a little across it, each tree on its own phase from where it stands. weight is 0 at the foot, 1 at the top.
fn mana_sway(world : vec3<f32>, weight : f32, strength : f32) -> vec3<f32> {
    let downwind = frame.wind.xy;
    let across = vec2<f32>(-downwind.y, downwind.x);
    let speed = frame.wind.z;
    let t = frame.time;
    let phase = dot(world.xz, vec2<f32>(0.071, 0.113));
    let reach = strength * weight * weight * (0.04 + 0.05 * speed) * (0.75 + 0.5 * frame.wind_motion.w);
    let rock = 0.6 + 0.3 * sin(t * 1.3 + phase) + 0.12 * sin(t * 3.1 + phase * 1.7);
    let side = 0.25 * sin(t * 1.9 + phase * 1.3);
    let offset = (downwind * rock + across * side) * reach;
    return vec3<f32>(offset.x, 0.0, offset.y);
}

@vertex
fn vs_main(
    @location(0) position : vec3<f32>,
    @location(1) normal : vec3<f32>,
    @location(2) color : vec4<f32>,
    @location(3) uv0 : vec2<f32>,
    @builtin(instance_index) instance_index : u32
) -> VertexOutput {
    var output : VertexOutput;
#if MANA_INSTANCED
    object = mana_objects[instance_index];
    output.instance = instance_index;
#endif
    let world = object.model * vec4<f32>(position, 1.0);
    var bend = vec3<f32>(0.0);
    var vertex_color = color;
    if (object.parallax.w > 0.0) {
        bend = mana_sway(world.xyz, color.a, object.parallax.w);
        vertex_color.a = 1.0;
    }
    output.relative_position = mana_camera_relative(object, position) + bend;
    output.clip_position = mana_relative_clip_position(output.relative_position);
    output.color = vertex_color;
    output.uv0 = uv0;
    output.world_position = world.xyz + bend;
    output.world_normal = normalize((object.normal_matrix * vec4<f32>(normal, 0.0)).xyz);
    return output;
}

// A textured terrain's maps are a 2 x 2 atlas of its four layers (Tools/Terrain/make_terrain_atlas.py): each quarter a
// tile shrunk to 448 of its 512 pixels inside a 32 px wrapped border, repeated every TerrainTileMetres of ground.
const TerrainTileMetres : f32 = 4.0;
const TerrainBorder : f32 = 32.0 / 1024.0;
const TerrainInner : f32 = 448.0 / 1024.0;
// Gradients are capped so the furthest mip read still has border round its tile: no neighbour bleeds in.
const TerrainMaxGradient : f32 = 1.0 / 48.0;

struct TerrainSurface {
    albedo : vec3<f32>,
    normal : vec3<f32>,
};

fn mana_terrain_gradient(g : vec2<f32>) -> vec2<f32> {
    let length_g = length(g);
    return g * min(1.0, TerrainMaxGradient / max(length_g, 1e-8));
}

fn mana_terrain_uv(p : vec2<f32>, layer : u32) -> vec2<f32> {
    let column = f32(layer % 2u);
    let row = f32(layer / 2u);
    // Pictures load bottom row first, so the atlas's top half (layers 0 and 1) is v 0.5..1.
    let corner = vec2<f32>(column * 0.5, 0.5 - row * 0.5) + vec2<f32>(TerrainBorder);
    return corner + fract(p) * TerrainInner;
}

// Blends the layers by their weights, sharpened by each layer's own brightness: where grass meets dirt the brighter
// tufts and stones win first, so the edge breaks up as real ground does rather than smearing.
// One projection of the ground: where along it (in tiles) and its two screen gradients.
struct TerrainProjection {
    p : vec2<f32>,
    dx : vec2<f32>,
    dy : vec2<f32>,
};

fn mana_terrain_projection(p : vec2<f32>) -> TerrainProjection {
    var projection : TerrainProjection;
    projection.p = p;
    projection.dx = mana_terrain_gradient(dpdx(p) * TerrainInner);
    projection.dy = mana_terrain_gradient(dpdy(p) * TerrainInner);
    return projection;
}

// Colour is triplanar -- seen from above, and from the sides on steep ground, weighted by the normal (tri), so a cliff
// is not smeared down its face; the side reads are skipped where the ground is near flat. Normals are the top's only.
fn mana_terrain_surface(weights_in : vec4<f32>, top_view : TerrainProjection, side_x : TerrainProjection, side_z : TerrainProjection, tri : vec3<f32>) -> TerrainSurface {
    let weights = max(weights_in, vec4<f32>(0.0)) / max(dot(max(weights_in, vec4<f32>(0.0)), vec4<f32>(1.0)), 1e-4);
    let p = top_view.p;
    let dx = top_view.dx;
    let dy = top_view.dy;
    var albedo : array<vec3<f32>, 4>;
    var normal : array<vec3<f32>, 4>;
    var height : vec4<f32>;
    for (var i = 0u; i < 4u; i = i + 1u) {
        let uv = mana_terrain_uv(p, i);
        albedo[i] = textureSampleGrad(color_texture, color_sampler, uv, dx, dy).rgb * tri.y;
        if (tri.x > 0.01) {
            albedo[i] = albedo[i] + textureSampleGrad(color_texture, color_sampler, mana_terrain_uv(side_x.p, i), side_x.dx, side_x.dy).rgb * tri.x;
        }
        if (tri.z > 0.01) {
            albedo[i] = albedo[i] + textureSampleGrad(color_texture, color_sampler, mana_terrain_uv(side_z.p, i), side_z.dx, side_z.dy).rgb * tri.z;
        }
        normal[i] = textureSampleGrad(normal_texture, color_sampler, uv, dx, dy).rgb;
        height[i] = weights[i] + 0.35 * dot(albedo[i], vec3<f32>(0.3, 0.6, 0.1));
    }
    let top = max(max(height.x, height.y), max(height.z, height.w)) - 0.15;
    let blend = max(height - vec4<f32>(top), vec4<f32>(0.0)) * select(vec4<f32>(0.0), vec4<f32>(1.0), weights > vec4<f32>(0.001));
    let total = max(dot(blend, vec4<f32>(1.0)), 1e-4);
    var surface : TerrainSurface;
    surface.albedo = (albedo[0] * blend.x + albedo[1] * blend.y + albedo[2] * blend.z + albedo[3] * blend.w) / total;
    surface.normal = (normal[0] * blend.x + normal[1] * blend.y + normal[2] * blend.z + normal[3] * blend.w) / total;
    return surface;
}

// Project the view ray onto a plane behind the surface. Dual UV gradients preserve scale and mirroring. `position` is
// relative to the camera.
fn mana_inset_uv(uv : vec2<f32>, position : vec3<f32>, normal : vec3<f32>) -> vec2<f32> {
    let dx = dpdx(position);
    let dy = dpdy(position);
    let ux = dpdx(uv);
    let uy = dpdy(uv);
    let area = cross(dx, dy);
    let area_squared = dot(area, area);
    let n = normalize(normal);
    let view = normalize(-position);
    let offset = -view * object.parallax.x / max(abs(dot(n, view)), 0.15);
    let dual_x = cross(dy, area) / max(area_squared, 1e-20);
    let dual_y = cross(area, dx) / max(area_squared, 1e-20);
    return uv + ux * dot(offset, dual_x) + uy * dot(offset, dual_y);
}

fn saturate(value : f32) -> f32 {
    return clamp(value, 0.0, 1.0);
}

/// A tangent frame built from screen-space derivatives rather than a vertex attribute.
///
/// The meshes here carry no tangents, and adding the attribute would mean touching every generator and
/// every loader. Reconstructing it costs four derivatives and is exact for the flat-shaded case: the UV
/// gradients across the triangle are precisely what a tangent basis encodes. The one thing it cannot do
/// is give a sensible frame where the UVs are degenerate, which is why it falls back to the geometric
/// normal there rather than producing a NaN.
fn mana_perturb_normal(n : vec3<f32>, world_position : vec3<f32>, uv : vec2<f32>, sampled : vec3<f32>, strength : f32) -> vec3<f32> {
    let dp_dx = dpdx(world_position);
    let dp_dy = dpdy(world_position);
    let duv_dx = dpdx(uv);
    let duv_dy = dpdy(uv);

    let determinant = duv_dx.x * duv_dy.y - duv_dy.x * duv_dx.y;
    if (abs(determinant) < 1e-12) {
        return n;
    }

    let inverse = 1.0 / determinant;
    let tangent_raw = (dp_dx * duv_dy.y - dp_dy * duv_dx.y) * inverse;

    // Gram-Schmidt: the raw tangent is only orthogonal to the normal on a perfectly flat, evenly mapped
    // surface, and a skewed basis tilts the lighting in a way that reads as a shading error.
    let tangent = normalize(tangent_raw - n * dot(n, tangent_raw));
    if (any(tangent != tangent)) {
        return n;
    }

    // Mirrored UVs (a sprite flipped left to right) turn the basis inside out. Screen y runs down while v runs
    // up, so an unmirrored mesh has a negative determinant; a positive one means green must point the other way.
    let bitangent = normalize(cross(n, tangent)) * select(1.0, -1.0, determinant > 0.0);

    // A neutral map is (0.5, 0.5, 1), so this decodes to straight up and the mix below is a no-op.
    // Z is rebuilt from X and Y: a two-channel (BC5) map stores none, and for a three-channel one it is the same normal.
    let xy = sampled.xy * 2.0 - vec2<f32>(1.0);
    let tangent_normal = normalize(vec3<f32>(xy, sqrt(max(1.0 - dot(xy, xy), 0.0))));
    let perturbed = normalize(tangent * tangent_normal.x + bitangent * tangent_normal.y + n * tangent_normal.z);

    return normalize(mix(n, perturbed, saturate(strength)));
}

// By multiplying: pow() is several times dearer, and this runs for every light at every pixel.
fn mana_fifth_power(value : f32) -> f32 {
    let squared = value * value;
    return squared * squared * value;
}

fn fresnel_schlick(cos_theta : f32, f0 : vec3<f32>) -> vec3<f32> {
    return f0 + (vec3<f32>(1.0) - f0) * mana_fifth_power(1.0 - saturate(cos_theta));
}

fn fresnel_schlick_roughness(cos_theta : f32, f0 : vec3<f32>, roughness : f32) -> vec3<f32> {
    return f0 + (max(vec3<f32>(1.0 - roughness), f0) - f0) * mana_fifth_power(1.0 - saturate(cos_theta));
}

fn distribution_ggx(n : vec3<f32>, h : vec3<f32>, roughness : f32) -> f32 {
    let a = roughness * roughness;
    let a2 = a * a;
    let ndoth = max(dot(n, h), 0.0);
    let ndoth2 = ndoth * ndoth;
    let denom = (ndoth2 * (a2 - 1.0) + 1.0);
    if (a2 <= 0.0) {
        return 0.0;
    }
    return a2 / (PI * denom * denom);
}

fn geometry_schlick_ggx(ndotv : f32, roughness : f32) -> f32 {
    let r = roughness + 1.0;
    let k = (r * r) / 8.0;
    return ndotv / max(ndotv * (1.0 - k) + k, 0.0001);
}

fn geometry_smith(n : vec3<f32>, v : vec3<f32>, l : vec3<f32>, roughness : f32) -> f32 {
    let ndotv = max(dot(n, v), 0.0);
    let ndotl = max(dot(n, l), 0.0);
    return geometry_schlick_ggx(ndotv, roughness) * geometry_schlick_ggx(ndotl, roughness);
}

fn mana_environment_radiance(direction : vec3<f32>) -> vec3<f32> {
    return textureSample(environment_map, clamp_sampler, normalize(direction)).rgb;
}

// Bevy's radiance_sample_direction. Rough surfaces sample along N rather than R -- R swings toward the
// horizon at grazing angles, which is what makes matte terrain shimmer along ridgelines.
fn mana_radiance_direction(n : vec3<f32>, r : vec3<f32>, roughness : f32) -> vec3<f32> {
    let smoothness = saturate(1.0 - roughness);
    let lerp_factor = smoothness * (sqrt(smoothness) + roughness);
    return mix(n, r, lerp_factor);
}

fn mana_environment_reflection(direction : vec3<f32>, roughness : f32) -> vec3<f32> {
    // Inverse of the prefilter compute's roughness = mip / (mipCount - 1). Queried, not hardcoded --
    // the mip count follows PrefilterCubeSize.
    let max_lod = max(f32(textureNumLevels(prefiltered_reflection_map)) - 1.0, 0.0);
    return textureSampleLevel(prefiltered_reflection_map, clamp_sampler, normalize(direction), saturate(roughness) * max_lod).rgb;
}

fn mana_irradiance(normal : vec3<f32>) -> vec3<f32> {
    return textureSample(irradiance_map, clamp_sampler, normalize(normal)).rgb;
}

fn debug_color_to_surface(value : vec3<f32>) -> vec3<f32> {
    // OpenGL debug modes write raw RGB into a non-sRGB default framebuffer.
    // This WebGPU target is sRGB, so pre-linearize diagnostic colors to display
    // the same values after the attachment's linear-to-sRGB conversion.
    return pow(max(value, vec3<f32>(0.0)), vec3<f32>(2.2));
}

// Unlit: the value the tone map (ACES, hdr_tonemap.wgsl) turns back into this colour, so flat art shows as drawn.
// Exact up to 0.9; brighter is held there, where only the whitest parts bloom a touch.
fn mana_unlit(colour : vec3<f32>) -> vec3<f32> {
    let y = min(max(colour, vec3<f32>(0.0)), vec3<f32>(0.9));
    let qa = 2.51 - 2.43 * y;
    let qb = 0.03 - 0.59 * y;
    let qc = -0.14 * y;
    return (-qb + sqrt(qb * qb - 4.0 * qa * qc)) / (2.0 * qa);
}

@fragment
fn fs_main(input : VertexOutput) -> @location(0) vec4<f32> {
#if MANA_INSTANCED
    object = mana_objects[input.instance];
#endif
    // One transform for every map, so a tiled brick stays registered across albedo, normal and roughness.
    let base_uv = input.uv0 * object.uv_transform.xy + object.uv_transform.zw;
    let uv = mana_inset_uv(base_uv, input.relative_position, input.world_normal);

    let sampled = textureSample(color_texture, color_sampler, uv);
    let vertex_color_linear = pow(max(input.color.rgb, vec3<f32>(0.0)), vec3<f32>(2.2));
    let material_albedo_linear = pow(max(object.material_albedo.rgb, vec3<f32>(0.0)), vec3<f32>(2.2));
    var vertex_albedo = vertex_color_linear * sampled.rgb * material_albedo_linear;
    let opacity_sample = textureSample(opacity_texture, color_sampler, uv).r;
    var alpha = input.color.a * sampled.a * object.material_albedo.a * opacity_sample;

#if MANA_TERRAIN
    // A textured terrain (its own build, so no branch): the vertex colour is its four layer weights. Gradients come
    // from the unbroken world position, so the wrap at each tile's edge leaves no seam.
    let terrain_p = input.world_position.xz / TerrainTileMetres;
    let terrain_top = mana_terrain_projection(terrain_p);
    let terrain_side_x = mana_terrain_projection(input.world_position.zy / TerrainTileMetres);
    let terrain_side_z = mana_terrain_projection(input.world_position.xy / TerrainTileMetres);
    // Sharpened, so only real slopes take the side views; a gentle hill stays all top.
    let terrain_facing = pow(abs(normalize(input.world_normal)), vec3<f32>(6.0));
    let terrain_tri = terrain_facing / max(terrain_facing.x + terrain_facing.y + terrain_facing.z, 1e-4);
    let surface = mana_terrain_surface(input.color, terrain_top, terrain_side_x, terrain_side_z, terrain_tri);
    vertex_albedo = surface.albedo * material_albedo_linear;
    alpha = object.material_albedo.a;
#endif

#if MANA_PAINTED
    // A planet painted from a picture of facts (painted_earth.wgsl, which includes this).
    vertex_albedo = mana_painted_ground(sampled, input.world_position) * material_albedo_linear;
    alpha = object.material_albedo.a;
#endif

    // Two-sided sheets (cloth) light whichever side faces the camera.
    let interpolated_n = normalize(input.world_normal);
    let back_side = object.parallax.y > 0.5 && dot(interpolated_n, frame.camera_position.xyz - input.world_position) < 0.0;
    let smooth_n = select(interpolated_n, -interpolated_n, back_side);

    // Flat shading from screen-space derivatives: the cross of the world-position gradients IS the
    // triangle's geometric normal, so faceting needs no duplicated vertices. Derivatives must be taken
    // in uniform control flow, hence computed unconditionally and selected after. The sign flip keeps it
    // in the same hemisphere as the interpolated normal, since winding varies across procedural meshes.
    // Derivatives of the camera-relative position: the world position's last bits are half a metre on a true-size
    // planet, neighbouring pixels often read the same, and a zero cross product normalized to NaN -- black specks.
    let derivative_n = normalize(cross(dpdx(input.relative_position), dpdy(input.relative_position)));
    let facet_n = select(-derivative_n, derivative_n, dot(derivative_n, smooth_n) >= 0.0);
    let geometric_n = select(smooth_n, facet_n, object.flat_shading > 0.5);

#if MANA_TERRAIN
    let n = mana_perturb_normal(geometric_n, input.relative_position, terrain_p, surface.normal, object.normal_strength);
#else
    let normal_sample = textureSample(normal_texture, color_sampler, uv).rgb;
    let n = mana_perturb_normal(geometric_n, input.relative_position, base_uv, normal_sample, object.normal_strength);
#endif

    let v = normalize(-input.relative_position);

    // Each map multiplies its scalar, and an absent one samples white -- so the scalar alone is what you
    // get, and a map narrows it from there. That is the glTF convention and what a slider beside a map
    // slot implies.
    // Channels follow the glTF packing: occlusion in R, roughness in G, metallic in B, all in one
    // texture. A standalone greyscale map has the same value in every channel, so reading the packed
    // channel is right for both -- whereas reading R gave the packed map's unused channel, which is
    // usually 1 and made every glTF material fully metallic and fully rough.
    let metallic = saturate(object.material_factors.x * textureSample(metallic_texture, color_sampler, uv).b);
    // Floor from Filament/Bevy (perceptualRoughnessToRoughness): below ~0.089 GGX loses precision and
    // the surface becomes a mirror that aliases badly.
    // The floor is for the lights' highlights only: reflections read the material's own roughness, or a pure
    // mirror would sample a blurred level of the reflection map.
    let raw_roughness = saturate(object.material_factors.y * textureSample(roughness_texture, color_sampler, uv).g);
    let roughness = max(raw_roughness, 0.089);
    let specular_roughness = roughness;
    let ao = saturate(object.material_factors.z * textureSample(occlusion_texture, color_sampler, uv).r);

    let f0 = mix(vec3<f32>(0.04), vertex_albedo, metallic);
    let exposure = frame.irradiance_factors.x;
    let ibl_intensity = frame.irradiance_factors.y;

    // The sun's shadow, worked out once: it also dims the sky and the fill lights below, as the floor's does
    // (grid.wgsl), or an object in shadow keeps most of its light and reads as unshadowed on a dark floor.
    // Only where something else blocks the sun: a face turned away keeps its sky light, faded in over the
    // terminator so round things get no hard line there. Both go by the surface itself, not its normal map: under a
    // low sun the map's bumps counted as turned away and stayed bright inside a shadow on flat ground.
    var sun_shadow = 1.0;
    var shade = 1.0;
    if (frame.sun_direction.w > 0.5) {
        let sun_ndotl = dot(geometric_n, normalize(-frame.sun_direction.xyz));
        sun_shadow = mana_sun_shadow_factor(input.relative_position, geometric_n, max(sun_ndotl, 0.0001));
        shade = mix(1.0, mix(ShadowedAmbient, 1.0, sun_shadow), smoothstep(0.0, 0.25, sun_ndotl));
    }

    // The four far fill lights stand in for general fill, so they light diffusely and draw no highlight: on a
    // shiny surface theirs were blobs in places the sky has nothing.
    var fill = vec3<f32>(0.0);
    for (var i = 0u; i < 4u; i = i + 1u) {
        let to_light = frame.light_positions[i].xyz - input.world_position;
        let attenuation = 1.0 / dot(to_light, to_light);
        let l = to_light * sqrt(attenuation);
        // dot(h, v) for the half vector h between two unit vectors, without building it.
        let hdotv = sqrt(max(0.5 + 0.5 * dot(v, l), 0.0));
        fill = fill + (vec3<f32>(1.0) - fresnel_schlick(hdotv, f0)) * frame.light_colors[i].xyz * (attenuation * max(dot(n, l), 0.0));
    }
    fill = fill * vertex_albedo * ((1.0 - metallic) / PI);

    var direct = fill * shade;

    // Placed point lights -- lamps, torches. Inverse square, windowed to reach zero at the light's range so a
    // lamp lights its surroundings and not the whole level.
    let cell = mana_light_cell(input.clip_position, input.world_position);
    for (var i = 0u; i < cell.y; i = i + 1u) {
        let lamp = mana_cell_light(cell, i);
        let light_color = lamp.color.rgb;
        let range = lamp.position_range.w;

        let to_light = lamp.position_range.xyz - input.world_position;
        let distance = max(length(to_light), 0.05);
        var radiance = light_color * mana_point_light_attenuation(distance, range);
#if MANA_POINT_SHADOWS
        let shadow_slot = u32(lamp.color.w + 0.5);
        if (shadow_slot > 0u) {
            radiance = radiance * mana_point_shadow(shadow_slot - 1u, lamp.position_range.xyz, input.world_position, input.world_normal);
        }
#endif

        let l = to_light / distance;
        let h = normalize(v + l);
        let ndotl = max(dot(n, l), 0.0);

        let ndf = distribution_ggx(n, h, specular_roughness);
        let g = geometry_smith(n, v, l, specular_roughness);
        let f = fresnel_schlick(max(dot(h, v), 0.0), f0);
        let specular = (ndf * g * f) / max(4.0 * max(dot(n, v), 0.0) * ndotl, 0.0001);

        let kd = (vec3<f32>(1.0) - f) * (1.0 - metallic);
        direct = direct + (kd * vertex_albedo / PI + specular) * radiance * ndotl;
    }

    // The scene's single directional "sun" (frame.sun_direction.w > 0 -- see ManaWorld.CreateRenderScene),
    // separate from the 4-slot point light grid above. No attenuation: a directional light has none by
    // definition. Only this term is shadow-tested; the point lights above never cast shadows in this pass.
    if (frame.sun_direction.w > 0.5) {
        let l = normalize(-frame.sun_direction.xyz);
        let h = normalize(v + l);
        let radiance = frame.sun_color.rgb * frame.sun_color.a;

        let ndotl = max(dot(n, l), 0.0);

        // Half the usual floor: the glint stands for a sun or moon disc the reflection also shows.
        let sun_roughness = max(raw_roughness, 0.045);
        let ndf = distribution_ggx(n, h, sun_roughness);
        let g = geometry_smith(n, v, l, sun_roughness);
        let f = fresnel_schlick(max(dot(h, v), 0.0), f0);
        let specular = (ndf * g * f) / max(4.0 * max(dot(n, v), 0.0) * ndotl, 0.0001);

        let kd = (vec3<f32>(1.0) - f) * (1.0 - metallic);
        direct = direct + (kd * vertex_albedo / PI + specular) * radiance * ndotl * sun_shadow;
    }

    // Inside a baked probe volume the ambient is what actually reaches this spot (include/probe_volume.wgsl): walled-off
    // sky and bounced sun included. Reflections dim by the same share of the open sky, and the sun's shadow no longer
    // has to stand in for the sky being blocked.
    let probe = mana_probe_irradiance(input.world_position, n);
    let sky_irradiance = mana_irradiance(n) * ibl_intensity;
    let luma = vec3<f32>(0.2126, 0.7152, 0.0722);
    let reflection_share = mix(1.0, saturate(dot(probe.rgb, luma) / max(dot(sky_irradiance, luma), 0.0001)), probe.w);
    let ambient_shade = mix(shade, 1.0, probe.w);
    let F = fresnel_schlick_roughness(max(dot(n, v), 0.0), f0, roughness);
    let kd_ambient = (vec3<f32>(1.0) - F) * (1.0 - metallic);
    let diffuse_ibl = mix(sky_irradiance, probe.rgb, probe.w) * vertex_albedo;

    let reflection = reflect(-v, n);
    let reflection_radiance = mana_environment_reflection(mana_radiance_direction(n, reflection, raw_roughness), raw_roughness);
    let ndotv = max(dot(n, v), 0.0);
    let brdf = textureSample(brdf_lut, clamp_sampler, vec2<f32>(ndotv, roughness)).rg;
    // f0, not F: the LUT already integrates Fresnel (Karis split-sum is F0 * A + B). Using F here
    // applies it twice and blows out grazing angles.
    let specular_ibl = reflection_radiance * (f0 * brdf.x + brdf.y) * ibl_intensity * reflection_share;
    // Screen-space occlusion darkens only the ambient: corners and contacts the sky cannot reach. Not glass, which would
    // take the occlusion of what is behind it.
    var screen_ao = 1.0;
    if (u32(object.opacity_mode + 0.5) != 3u) {
        screen_ao = mana_ambient_occlusion(input.clip_position);
    }
    let ambient = (kd_ambient * diffuse_ibl + specular_ibl) * ao * screen_ao * ambient_shade;
    // With an emission map, it says what glows (glTF's rule). Without one, emission shows the surface's own
    // colour -- texture and all -- as if in full daylight, tinted by the emission colour: a glowing coin still
    // looks like the coin, where a white stand-in map painted it over in one flat colour.
    let emission_sample = textureSample(emission_texture, color_sampler, uv).rgb;
    let emission_source = select(vertex_albedo, emission_sample, object.outline_parameters.z > 0.5);
    let emissive_color = pow(max(object.material_emission.rgb, vec3<f32>(0.0)), vec3<f32>(2.2)) * emission_source;
    let emissive_strength = object.material_emission.a;
    let emissive = emissive_color * emissive_strength;

    var color = ambient + direct + emissive;
    // Standing out (ManaRenderMeshInstance.StandOut): the open sky's light caught on the edges and laid over the faces turned
    // up to it, added whatever the paint and the shade, so a black car under trees keeps its shape.
    if (object.fade_from.z > 0.0) {
        let edge = pow(1.0 - ndotv, 3.0);
        let upward = saturate(n.y * 0.5 + 0.5);
        color = color + sky_irradiance * object.fade_from.z * (StandOutEdge * edge + StandOutTop * upward * upward + StandOutAll) * screen_ao;
    }
    if (object.outline_parameters.w > 0.5) {
        color = mana_unlit(vertex_albedo);
    }

    // ManaOpacityMode: 1 opaque, 2 cutout, 3 blend. Cutout discards below the threshold and is otherwise
    // fully solid, which is what foliage and grates want -- no sorting, no depth-write cost. Blend keeps
    // the alpha for the blend state to use, and needs back-to-front ordering to be correct. Opaque throws
    // the alpha away entirely, which is the default and right for almost everything.
    //
    // The discard sits here rather than at the top on purpose: every derivative in this shader -- the
    // flat-shading facet normal and the tangent frame -- has already been taken, and derivatives after a
    // discard are undefined.
    let opacity_mode = u32(object.opacity_mode + 0.5);
#if MANA_SOLID
    // Nothing to drop (ManaWebGpuMaterialPass.IsSolid).
#else
    if (opacity_mode == 2u && alpha < object.material_factors.w) {
        discard;
    }
    // Built up to a height (MeshRendererComponent.BuiltTo): nothing above it, the newest layers still hot, and the hollow
    // inside, seen over the cut, lit by them.
    if (object.fade_from.y < -0.5) {
        let below = object.fade_from.x - input.world_position.y;
        if (below < 0.0) {
            discard;
        }
        let inside = dot(interpolated_n, frame.camera_position.xyz - input.world_position) < 0.0;
        let layer = 0.75 + 0.25 * cos(input.world_position.y * BuiltLayers);
        let heat = exp(-below * BuiltCooling);
        if (inside) {
            color = object.outline_color.rgb * (0.08 + 0.6 * heat) * layer;
        }
        color = mix(color, color * layer, heat) + object.outline_color.rgb * (heat * 0.5 + 4.0 * (1.0 - smoothstep(0.0, BuiltEdge, below)));
    }
    // A fade (MeshRendererComponent.Fade): a 4x4 Bayer pattern drops that share of the pixels, so it dissolves in.
    // One that only clears the view keeps the foot, breaking up over the last few tens of centimetres below its height.
    var faded = object.parallax.z;
    if (object.fade_from.y > 0.5) {
        faded = faded * smoothstep(object.fade_from.x - 0.3, object.fade_from.x + 0.3, input.world_position.y);
    }
    if (faded > 0.0) {
        let cell = vec2<u32>(input.clip_position.xy) % vec2<u32>(4u, 4u);
        var bayer = array<f32, 16>(0.0, 8.0, 2.0, 10.0, 12.0, 4.0, 14.0, 6.0, 3.0, 11.0, 1.0, 9.0, 15.0, 7.0, 13.0, 5.0);
        if ((bayer[cell.y * 4u + cell.x] + 0.5) / 16.0 < faded) {
            discard;
        }
    }
#endif

    var output_alpha = select(1.0, alpha, opacity_mode == 3u || opacity_mode == 4u);

    // Blended glass reflects at full strength and lets through only what it does not reflect; straight alpha scaled
    // its reflections down with its body, and clear glass all but vanished. Raise alpha by the Fresnel share and divide
    // the colour back out, so the blend gives reflection + body * alpha + behind * (1 - alpha) * (1 - F).
    if (opacity_mode == 3u && object.outline_parameters.w < 0.5) {
        let reflected = specular_ibl * ao * ambient_shade;
        let fresnel = saturate(dot(F, vec3<f32>(1.0 / 3.0)));
        let glass_alpha = alpha + (1.0 - alpha) * fresnel;
        color = ((color - reflected) * alpha + reflected) / max(glass_alpha, 0.001);
        output_alpha = glass_alpha;
    }

    color = mana_haze(color, input.world_position);
    if (frame.fog_color.w > 0.0) {
        // The sky toward the horizon behind the point, from the blurred reflection cube; divided by exposure, which the
        // shaded colour gets below and the sky does not, so fogged ground lands on the sky's own brightness.
        let to_point = normalize(input.world_position - frame.camera_position.xyz);
        let horizon = normalize(vec3<f32>(to_point.x, max(to_point.y, 0.02), to_point.z));
        let sky_colour = mana_environment_reflection(horizon, 0.45) / max(exposure, 0.001);
        color = mana_fog(color, input.world_position, sky_colour);
    }

    // object.debug_mode_override < 0 means "no per-object override, use the frame's global mode".
    let effective_debug_mode = select(frame.webgpu_debug_mode, object.debug_mode_override, object.debug_mode_override >= 0.0);
    let debug_mode = u32(effective_debug_mode + 0.5);
    if (debug_mode == 1u) {
        // Mode 1: View Vector (V)
        color = v * 0.5 + vec3<f32>(0.5);
    } else if (debug_mode == 2u) {
        // Mode 2: World Normal (N)
        color = n * 0.5 + vec3<f32>(0.5);
    } else if (debug_mode == 3u) {
        // Mode 3: Reflection Vector (R)
        color = reflection * 0.5 + vec3<f32>(0.5);
    } else if (debug_mode == 4u) {
        // Mode 4: Cubemap direction
        color = normalize(reflection) * 0.5 + vec3<f32>(0.5);
    } else if (debug_mode == 5u) {
        // Mode 5: Reflection Radiance
        color = reflection_radiance * ibl_intensity;
    } else if (debug_mode == 6u) {
        // Mode 6: BRDF Scale
        color = (F * brdf.x + brdf.y) * ibl_intensity;
    } else if (debug_mode == 7u) {
        // Mode 7: Linear Albedo
        color = vertex_albedo;
    } else if (debug_mode == 8u) {
        // Mode 8: F0
        color = f0;
    } else if (debug_mode == 9u) {
        // Mode 9: Fresnel
        color = F;
    } else if (debug_mode == 10u) {
        // Mode 10: BRDF LUT
        color = vec3<f32>(brdf, 0.0);
    } else if (debug_mode == 11u) {
        // Mode 11: Diffuse IBL
        color = kd_ambient * diffuse_ibl;
    } else if (debug_mode == 12u) {
        // Mode 12: Specular IBL
        color = specular_ibl;
    } else if (debug_mode == 13u) {
        // Mode 13: Direct Lighting
        color = direct;
    } else if (debug_mode == 14u) {
        // Mode 14: Final Linear
        color = color * exposure;
    } else if (debug_mode == 15u) {
        // Mode 15: Light Count -- how many placed lights this pixel's cell lists, over the tile grid.
        color = mix(mana_light_count_heat(cell.y), vec3<f32>(0.0), mana_light_tile_edge(input.clip_position) * 0.6);
    } else if (debug_mode == 16u) {
        // Mode 16: Light Cells -- each depth slice its own colour, tiles in a checker.
        let slice = mana_light_slice(input.world_position);
        let hue = fract(slice * 0.618034);
        let rgb = clamp(abs(fract(vec3<f32>(hue) + vec3<f32>(0.0, 0.6667, 0.3333)) * 6.0 - vec3<f32>(3.0)) - vec3<f32>(1.0), vec3<f32>(0.0), vec3<f32>(1.0));
        let grid = max(frame.cluster_grid.xy, vec2<f32>(1.0));
        let tile = floor(input.clip_position.xy / (frame.cluster_depth.zw / grid));
        let checker = select(0.75, 1.0, (u32(tile.x) + u32(tile.y)) % 2u == 0u);
        color = rgb * checker;
    } else if (debug_mode == 17u) {
        // Mode 17: Shadow Cascades -- red nearest, green, blue farthest, over the lit picture.
        var tint = vec3<f32>(0.2, 0.3, 1.0);
        let cascade = mana_sun_cascade(input.relative_position);
        if (cascade == 0u) {
            tint = vec3<f32>(1.0, 0.25, 0.2);
        } else if (cascade == 1u) {
            tint = vec3<f32>(0.25, 1.0, 0.3);
        }
        let lit = clamp(color * exposure, vec3<f32>(0.0), vec3<f32>(1.0));
        color = tint * (0.35 + 0.65 * dot(lit, vec3<f32>(0.299, 0.587, 0.114)));
    } else if (debug_mode == 18u) {
        // Mode 18: View Depth -- white at the camera to black at 1 km, log scaled so the near metres read.
        let depth = max(dot(input.world_position - frame.camera_position.xyz, frame.camera_forward.xyz), 0.0);
        color = vec3<f32>(1.0 - clamp(log2(1.0 + depth) / log2(1001.0), 0.0, 1.0));
    } else if (debug_mode == 19u) {
        // Mode 19: Ambient Occlusion -- the screen-space term alone, white open to black hidden.
        color = vec3<f32>(screen_ao);
    } else {
        // Mode 0: Normal shading
        color = color * exposure;
    }
    if (debug_mode != 0u) {
        // The -1 alpha marks the colour for the tone map to leave alone, which a blended pipeline would blend with
        // instead (behind * 2 - colour, black after a few layers of glass): blended surfaces step aside.
#if MANA_SOLID
#else
        if (opacity_mode == 3u || opacity_mode == 4u) {
            discard;
        }
#endif
        color = debug_color_to_surface(color);
        output_alpha = -1.0;
    }
    return vec4<f32>(color, output_alpha);
}
