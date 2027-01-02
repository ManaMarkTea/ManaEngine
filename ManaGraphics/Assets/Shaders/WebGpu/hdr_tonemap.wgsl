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

// ---- Bloom: what is bright, shrunk to a small picture for the wide halo, and blurred at both sizes. ----
// Brightest a pixel counts as: keeps fireflies and explosive blooming out.
const BloomMost = 8.0;
const BloomThreshold = 1.0;
// A coloured light counts by this share of its strongest channel. The eye's own weights alone give a pure blue 7% and a
// red 21%, so police lights and neon never bloomed; at a half, sunlit paint (under 2) still does not.
const BloomColourShare = 0.5;
// How much of the wide halo joins the tight one.
const BloomWide = 1.0;

fn bright(uv : vec2<f32>) -> vec3<f32> {
    var color = max(textureSampleLevel(hdr_color, color_sampler, uv, 0.0).rgb, vec3<f32>(0.0));
    let most = max(color.r, max(color.g, color.b));
    // Scaled down as a whole, so a hot red stays red.
    color = color * min(1.0, BloomMost / max(most, 0.0001));

    let luma = max(dot(color, vec3<f32>(0.2126, 0.7152, 0.0722)), min(most, BloomMost) * BloomColourShare);

    // Smooth threshold extraction to prevent hard-edges
    let knee = 0.1;
    let soft = clamp(luma - BloomThreshold + knee, 0.0, 2.0 * knee);
    let rq = soft * soft / (4.0 * knee + 0.0001);
    return color * max(rq, luma - BloomThreshold) / max(luma, 0.0001);
}

// 1. Extract bright colors. A read for every 2x2 pixels (four reads; more when the scene is finer than the window) covers
// all that each one stands for, so a small lamp does not flicker.
@fragment
fn fs_bright(input : VertexOutput) -> @location(0) vec4<f32> {
    let texel = 1.0 / vec2<f32>(textureDimensions(hdr_color, 0u));
    let reads = clamp(i32(round(abs(dpdx(input.uv.x)) / texel.x * 0.5)), 2, 4);
    var sum = vec3<f32>(0.0);
    for (var y = 0; y < reads; y = y + 1) {
        for (var x = 0; x < reads; x = x + 1) {
            let offset = vec2<f32>(f32(2 * x - reads + 1), f32(2 * y - reads + 1));
            sum = sum + bright(input.uv + texel * offset);
        }
    }
    return vec4<f32>(sum / f32(reads * reads), 1.0);
}

// The bright picture shrunk for the wide halo: sixteen reads spread over what each pixel stands for.
@fragment
fn fs_shrink(input : VertexOutput) -> @location(0) vec4<f32> {
    let size = vec2<f32>(abs(dpdx(input.uv.x)), abs(dpdy(input.uv.y)));
    var sum = vec3<f32>(0.0);
    for (var y = 0; y < 4; y = y + 1) {
        for (var x = 0; x < 4; x = x + 1) {
            let offset = (vec2<f32>(f32(x), f32(y)) - 1.5) * 0.25;
            sum = sum + textureSampleLevel(hdr_color, color_sampler, input.uv + offset * size, 0.0).rgb;
        }
    }
    return vec4<f32>(sum / 16.0, 1.0);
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
fn blur_v(uv : vec2<f32>) -> vec3<f32> {
    var tex_offset = 1.0 / vec2<f32>(textureDimensions(hdr_color, 0u));
    var weights = array<f32, 5>(0.227027, 0.1945946, 0.1216216, 0.054054, 0.016216);
    
    var result = textureSample(hdr_color, color_sampler, uv).rgb * weights[0];
    
    for (var i = 1u; i < 5u; i = i + 1u) {
        let offset = vec2<f32>(0.0, f32(i) * tex_offset.y);
        result = result + textureSample(hdr_color, color_sampler, uv + offset).rgb * weights[i];
        result = result + textureSample(hdr_color, color_sampler, uv - offset).rgb * weights[i];
    }
    
    return result;
}

@fragment
fn fs_blur_v(input : VertexOutput) -> @location(0) vec4<f32> {
    return vec4<f32>(blur_v(input.uv), 1.0);
}

// 4. The last blur of the tight halo, with the wide one (bloom_color) added.
@fragment
fn fs_gather(input : VertexOutput) -> @location(0) vec4<f32> {
    let wide = textureSampleLevel(bloom_color, color_sampler, input.uv, 0.0).rgb;
    return vec4<f32>(blur_v(input.uv) + wide * BloomWide, 1.0);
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

// True when hdr_color is the tone-mapped picture already (fs_smooth), so each read of it is only a read.
var<private> mapped_already : bool = false;

fn picture(uv : vec2<f32>) -> vec3<f32> {
    if (mapped_already) {
        return textureSampleLevel(hdr_color, color_sampler, uv, 0.0).rgb;
    }
    return scene_color(uv);
}

fn fxaa(uv : vec2<f32>) -> vec3<f32> {
    let pixel_size = 1.0 / vec2<f32>(textureDimensions(hdr_color, 0u));
    let center = picture(uv);
    let luma_center = scene_luma(center);
    let nw = scene_luma(picture(uv + vec2<f32>(-1.0, -1.0) * pixel_size));
    let ne = scene_luma(picture(uv + vec2<f32>(1.0, -1.0) * pixel_size));
    let sw = scene_luma(picture(uv + vec2<f32>(-1.0, 1.0) * pixel_size));
    let se = scene_luma(picture(uv + vec2<f32>(1.0, 1.0) * pixel_size));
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
    let narrow = 0.5 * (picture(uv - direction / 6.0) + picture(uv + direction / 6.0));
    let wide = narrow * 0.5 + 0.25 * (picture(uv - direction * 0.5) + picture(uv + direction * 0.5));
    let luma_wide = scene_luma(wide);
    return select(wide, narrow, luma_wide < luma_min || luma_wide > luma_max);
}

// 4. FXAA on the tone-mapped scene; selection outlines and UI stay crisp above it.
@fragment
fn fs_main(input : VertexOutput) -> @location(0) vec4<f32> {
    return with_outline(fxaa(input.uv), input.uv);
}

// The same over a picture fs_tonemap has made: FXAA reads five to nine points a pixel, and tone-mapping each of them was
// most of its cost.
@fragment
fn fs_smooth(input : VertexOutput) -> @location(0) vec4<f32> {
    mapped_already = true;
    return with_outline(fxaa(input.uv), input.uv);
}

// The tone-mapped scene alone, for fs_smooth or SMAA to work on (each draws the outline itself, in its last pass).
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
