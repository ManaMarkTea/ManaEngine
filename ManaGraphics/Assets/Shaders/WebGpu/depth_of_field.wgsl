// Depth of field: each pixel gathers its neighbours on a spiral, taking those whose own blur reaches it. Before the
// bloom, on the HDR picture, so bright points open into discs of light.

struct Lens {
    focus : f32,        // metres in focus
    blur : f32,         // blur of the far distance, pixels (radius)
    most : f32,         // largest blur, pixels
    near : f32,
    far : f32,
    orthographic : f32,
    size : vec2<f32>,
};

@group(0) @binding(0) var<uniform> lens : Lens;
@group(0) @binding(1) var picture : texture_2d<f32>;
@group(0) @binding(2) var depth : texture_depth_2d;

@vertex
fn vs_main(@builtin(vertex_index) index : u32) -> @builtin(position) vec4<f32> {
    return vec4<f32>(f32(index & 1u) * 4.0 - 1.0, f32(index >> 1u) * 4.0 - 1.0, 0.0, 1.0);
}

fn distance_at(pixel : vec2<i32>) -> f32 {
    let d = textureLoad(depth, pixel, 0);
    if (lens.orthographic > 0.5) {
        return lens.near + d * (lens.far - lens.near);
    }
    return lens.near * lens.far / max(lens.far - d * (lens.far - lens.near), 0.0001);
}

// The radius a point this far off spreads over: none at the focus, `blur` at infinity, growing fast toward the lens.
fn spread(away : f32) -> f32 {
    return min(abs(1.0 - lens.focus / max(away, 0.01)) * lens.blur, lens.most);
}

const GoldenAngle = 2.39996323;
// Fireflies would open into solid discs: a sample counts as no brighter than this.
const Brightest = 12.0;

fn picture_at(pixel : vec2<i32>) -> vec3<f32> {
    return min(max(textureLoad(picture, pixel, 0).rgb, vec3<f32>(0.0)), vec3<f32>(Brightest));
}

@fragment
fn fs_gather(@builtin(position) position : vec4<f32>) -> @location(0) vec4<f32> {
    let here = vec2<i32>(position.xy);
    let last = vec2<i32>(lens.size) - vec2<i32>(1);
    let centre = distance_at(here);
    let own = spread(centre);
    var total = picture_at(here);
    var count = 1.0;
    // Only as far as some blur here reaches: steps spread over the largest would leave gaps in a slight one, and a glint
    // would come out as dots.
    var extent = own;
    for (var i = 1; i <= 24; i++) {
        let radius = sqrt(f32(i) / 24.0) * lens.most;
        let turn = f32(i) * GoldenAngle;
        let at = clamp(here + vec2<i32>(round(vec2<f32>(cos(turn), sin(turn)) * radius)), vec2<i32>(0), last);
        let away = distance_at(at);
        if (away < centre) {
            let reach = spread(away);
            extent = max(extent, select(0.0, reach, reach > radius * 0.7));
        }
    }
    extent = clamp(extent + 1.0, 1.0, lens.most);
    let step = extent * extent / 120.0;
    var angle = 0.0;
    for (var i = 1; i <= 120; i++) {
        let radius = sqrt(f32(i) * step);
        angle += GoldenAngle;
        let at = clamp(here + vec2<i32>(round(vec2<f32>(cos(angle), sin(angle)) * radius)), vec2<i32>(0), last);
        let away = distance_at(at);
        var reach = spread(away);
        if (away > centre) {
            // What lies behind never spills over something sharper in front of it.
            reach = min(reach, own * 2.0);
        }
        let share = smoothstep(radius - 1.0, radius + 1.0, reach);
        total += mix(total / count, picture_at(at), share);
        count += 1.0;
    }
    return vec4<f32>(total / count, own);
}

// Back into the scene's picture, the spiral's grain smoothed away wherever the blur is wide enough to show it.
@group(0) @binding(3) var gathered : texture_2d<f32>;

@fragment
fn fs_finish(@builtin(position) position : vec4<f32>) -> @location(0) vec4<f32> {
    let here = vec2<i32>(position.xy);
    let last = vec2<i32>(lens.size) - vec2<i32>(1);
    let middle = textureLoad(gathered, here, 0);
    let soft = smoothstep(2.0, 6.0, middle.a);
    var total = middle.rgb;
    var count = 1.0;
    for (var y = -1; y <= 1; y++) {
        for (var x = -1; x <= 1; x++) {
            if (x != 0 || y != 0) {
                let other = textureLoad(gathered, clamp(here + vec2<i32>(x, y), vec2<i32>(0), last), 0);
                let share = soft * smoothstep(2.0, 6.0, other.a);
                total += other.rgb * share;
                count += share;
            }
        }
    }
    return vec4<f32>(total / count, 1.0);
}
