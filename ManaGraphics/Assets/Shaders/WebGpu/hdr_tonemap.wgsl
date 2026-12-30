struct VertexOutput {
    @builtin(position) position : vec4<f32>,
    @location(0) uv : vec2<f32>,
};

@group(0) @binding(0) var color_sampler : sampler;
@group(0) @binding(1) var hdr_color : texture_2d<f32>;
@group(0) @binding(2) var bloom_color : texture_2d<f32>;
@group(0) @binding(3) var outline_mask : texture_2d<f32>;

// A level's ColorGrade (ManaWebGpuHdrPostProcessor.GradeUniform); the defaults leave the picture as drawn.
struct Grade {
    balance : vec4<f32>,     // temperature, tint, contrast, saturation
    shadows : vec4<f32>,     // lift rgb, vibrance
    highlights : vec4<f32>,  // gain rgb, vignette
    bloom : vec4<f32>,       // bloom strength, exposure multiplier
};
@group(0) @binding(4) var<uniform> grade : Grade;

#include "include/outline_composite.wgsl"

@vertex
fn vs_main(@builtin(vertex_index) vertex_index : u32) -> VertexOutput {
    var positions = array<vec2<f32>, 3>(
        vec2<f32>(-1.0, -1.0),
        vec2<f32>(3.0, -1.0),
        vec2<f32>(-1.0, 3.0)
    );

    var output : VertexOutput;
    let position = positions[vertex_index];
    output.position = vec4<f32>(position, 0.0, 1.0);
    output.uv = position * vec2<f32>(0.5, -0.5) + vec2<f32>(0.5, 0.5);
    return output;
}

// 1. Extract bright colors
@fragment
fn fs_bright(input : VertexOutput) -> @location(0) vec4<f32> {
    let raw_color = textureSample(hdr_color, color_sampler, input.uv).rgb;
    
    // Clamp maximum bloom input brightness to prevent fireflies and explosive blooming
    let color = clamp(raw_color, vec3<f32>(0.0), vec3<f32>(8.0));
    
    // Calculate relative luminance
    let luma = dot(color, vec3<f32>(0.2126, 0.7152, 0.0722));
    
    // Smooth threshold extraction to prevent hard-edges
    let threshold = 1.0;
    let knee = 0.1;
    let soft = luma - threshold + knee;
    let soft_clamp = clamp(soft, 0.0, 2.0 * knee);
    let rq = soft_clamp * soft_clamp / (4.0 * knee + 0.0001);
    let br = max(rq, luma - threshold) / max(luma, 0.0001);
    
    return vec4<f32>(color * br, 1.0);
}

// 2. Horizontal Gaussian Blur (9-tap)
@fragment
fn fs_blur_h(input : VertexOutput) -> @location(0) vec4<f32> {
    var tex_offset = 1.0 / vec2<f32>(textureDimensions(hdr_color, 0u));
    var weights = array<f32, 5>(0.227027, 0.1945946, 0.1216216, 0.054054, 0.016216);
    
    var result = textureSample(hdr_color, color_sampler, input.uv).rgb * weights[0];
    
    for (var i = 1u; i < 5u; i = i + 1u) {
        let offset = vec2<f32>(f32(i) * tex_offset.x, 0.0);
        result = result + textureSample(hdr_color, color_sampler, input.uv + offset).rgb * weights[i];
        result = result + textureSample(hdr_color, color_sampler, input.uv - offset).rgb * weights[i];
    }
    
    return vec4<f32>(result, 1.0);
}

// 3. Vertical Gaussian Blur (9-tap)
@fragment
fn fs_blur_v(input : VertexOutput) -> @location(0) vec4<f32> {
    var tex_offset = 1.0 / vec2<f32>(textureDimensions(hdr_color, 0u));
    var weights = array<f32, 5>(0.227027, 0.1945946, 0.1216216, 0.054054, 0.016216);
    
    var result = textureSample(hdr_color, color_sampler, input.uv).rgb * weights[0];
    
    for (var i = 1u; i < 5u; i = i + 1u) {
        let offset = vec2<f32>(0.0, f32(i) * tex_offset.y);
        result = result + textureSample(hdr_color, color_sampler, input.uv + offset).rgb * weights[i];
        result = result + textureSample(hdr_color, color_sampler, input.uv - offset).rgb * weights[i];
    }
    
    return vec4<f32>(result, 1.0);
}

fn scene_color(uv : vec2<f32>) -> vec3<f32> {
    // Explicit LOD keeps edge-dependent FXAA branches valid under WebGPU uniformity rules.
    let hdr = max(textureSampleLevel(hdr_color, color_sampler, uv, 0.0).rgb, vec3<f32>(0.0));
    let bloom = max(textureSampleLevel(bloom_color, color_sampler, uv, 0.0).rgb, vec3<f32>(0.0));
    
    let color = (hdr + bloom * grade.bloom.x) * grade.bloom.y;
    
    // Aces Filmic Tonemapping for cinema-grade HDR colors
    let a = 2.51;
    let b = 0.03;
    let c = 2.43;
    let d = 0.59;
    let e = 0.14;
    let mapped = clamp((color * (a * color + b)) / (color * (c * color + d) + e), vec3<f32>(0.0), vec3<f32>(1.0));
    return graded(mapped, uv);
}

fn graded(colour : vec3<f32>, uv : vec2<f32>) -> vec3<f32> {
    let temperature = grade.balance.x;
    let tint = grade.balance.y;
    // White balance: warm pushes red up and blue down, tint trades green for magenta.
    var c = colour * vec3<f32>(1.0 + 0.18 * temperature + 0.06 * tint, 1.0 - 0.12 * tint, 1.0 - 0.18 * temperature + 0.06 * tint);

    // Contrast about middle grey in a perceptual (square root) space, so it does not crush the darks.
    var p = sqrt(max(c, vec3<f32>(0.0)));
    p = (p - vec3<f32>(0.5)) * grade.balance.z + vec3<f32>(0.5);
    c = max(p, vec3<f32>(0.0));
    c = c * c;

    // Lift and gain: shadows tinted by adding, highlights by multiplying.
    c = c * grade.highlights.rgb + grade.shadows.rgb * (vec3<f32>(1.0) - c);

    // Saturation, then vibrance -- which lifts dull colours more than vivid ones.
    let luma = dot(c, vec3<f32>(0.2126, 0.7152, 0.0722));
    c = mix(vec3<f32>(luma), c, grade.balance.w);
    let chroma = max(c.r, max(c.g, c.b)) - min(c.r, min(c.g, c.b));
    c = mix(vec3<f32>(luma), c, 1.0 + grade.shadows.w * (1.0 - saturate(chroma * 2.0)));

    let vignette = grade.highlights.w;
    if (vignette > 0.0) {
        let offset = (uv - vec2<f32>(0.5)) * vec2<f32>(1.0, 0.8);
        c = c * (1.0 - vignette * smoothstep(0.25, 0.75, length(offset)));
    }
    return clamp(c, vec3<f32>(0.0), vec3<f32>(1.0));
}

fn scene_luma(color : vec3<f32>) -> f32 {
    return dot(sqrt(color), vec3<f32>(0.299, 0.587, 0.114));
}

fn fxaa(uv : vec2<f32>) -> vec3<f32> {
    let pixel_size = 1.0 / vec2<f32>(textureDimensions(hdr_color, 0u));
    let center = scene_color(uv);
    let luma_center = scene_luma(center);
    let nw = scene_luma(scene_color(uv + vec2<f32>(-1.0, -1.0) * pixel_size));
    let ne = scene_luma(scene_color(uv + vec2<f32>(1.0, -1.0) * pixel_size));
    let sw = scene_luma(scene_color(uv + vec2<f32>(-1.0, 1.0) * pixel_size));
    let se = scene_luma(scene_color(uv + vec2<f32>(1.0, 1.0) * pixel_size));
    let luma_min = min(luma_center, min(min(nw, ne), min(sw, se)));
    let luma_max = max(luma_center, max(max(nw, ne), max(sw, se)));

    // Leave low-contrast regions alone so the filter does not soften the whole scene.
    if (luma_max - luma_min < max(0.0312, luma_max * 0.125)) {
        return center;
    }

    var direction = vec2<f32>(-((nw + ne) - (sw + se)), (nw + sw) - (ne + se));
    let reduction = max((nw + ne + sw + se) * (0.25 * 0.125), 1.0 / 128.0);
    let inverse_min = 1.0 / (min(abs(direction.x), abs(direction.y)) + reduction);
    direction = clamp(direction * inverse_min, vec2<f32>(-8.0), vec2<f32>(8.0)) * pixel_size;
    let narrow = 0.5 * (scene_color(uv - direction / 6.0) + scene_color(uv + direction / 6.0));
    let wide = narrow * 0.5 + 0.25 * (scene_color(uv - direction * 0.5) + scene_color(uv + direction * 0.5));
    let luma_wide = scene_luma(wide);
    return select(wide, narrow, luma_wide < luma_min || luma_wide > luma_max);
}

// 4. FXAA on the tone-mapped scene; selection outlines and UI stay crisp above it.
@fragment
fn fs_main(input : VertexOutput) -> @location(0) vec4<f32> {
    return with_outline(fxaa(input.uv), input.uv);
}

// The tone-mapped scene alone, for SMAA to work on (it draws the outline itself, in its last pass).
@fragment
fn fs_tonemap(input : VertexOutput) -> @location(0) vec4<f32> {
    return vec4<f32>(scene_color(input.uv), 1.0);
}

// A finished picture scaled to the window: one read a pixel, however many more the window has than the scene.
@fragment
fn fs_enlarge(input : VertexOutput) -> @location(0) vec4<f32> {
    return vec4<f32>(textureSampleLevel(hdr_color, color_sampler, input.uv, 0.0).rgb, 1.0);
}

// The same without FXAA: anti-aliasing off, or already done (MSAA in the scene pass).
@fragment
fn fs_plain(input : VertexOutput) -> @location(0) vec4<f32> {
    return with_outline(scene_color(input.uv), input.uv);
}

fn with_outline(scene : vec3<f32>, uv : vec2<f32>) -> vec4<f32> {
    return mana_outline_composite(scene, uv, outline_mask);
}
