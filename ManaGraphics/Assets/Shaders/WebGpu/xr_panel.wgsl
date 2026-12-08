// The UI on a panel in VR: the window's UI, drawn into a texture (premultiplied alpha), placed in front of the player
// in each eye, with a dot where the right controller's ray touches it.

struct PanelUniform {
    // Panel space (x right, y up, each -0.5..0.5) to this eye's clip space.
    clip_from_panel : mat4x4<f32>,
    // xy = where the ray touches, in the panel's uv; z = 1 when it does; w = the dot's radius in uv.
    pointer : vec4<f32>,
    // x = the panel's width over its height, so the dot stays round.
    shape : vec4<f32>,
};

@group(0) @binding(0) var<uniform> panel : PanelUniform;
@group(0) @binding(1) var panel_sampler : sampler;
@group(0) @binding(2) var panel_texture : texture_2d<f32>;

struct VertexOutput {
    @builtin(position) position : vec4<f32>,
    @location(0) uv : vec2<f32>,
};

@vertex
fn vs_main(@builtin(vertex_index) vertex_index : u32) -> VertexOutput {
    var corners = array<vec2<f32>, 6>(
        vec2<f32>(0.0, 0.0), vec2<f32>(1.0, 1.0), vec2<f32>(1.0, 0.0),
        vec2<f32>(0.0, 0.0), vec2<f32>(0.0, 1.0), vec2<f32>(1.0, 1.0));
    let corner = corners[vertex_index];
    var output : VertexOutput;
    output.position = panel.clip_from_panel * vec4<f32>(corner.x - 0.5, 0.5 - corner.y, 0.0, 1.0);
    output.uv = corner;
    return output;
}

@fragment
fn fs_main(input : VertexOutput) -> @location(0) vec4<f32> {
    var colour = textureSample(panel_texture, panel_sampler, input.uv);
    // A faint backing, so the UI reads against a bright sky.
    colour = colour + vec4<f32>(0.02, 0.025, 0.035, 0.35) * (1.0 - colour.a);
    if (panel.pointer.z > 0.5) {
        let offset = (input.uv - panel.pointer.xy) * vec2<f32>(panel.shape.x, 1.0);
        let distance = length(offset);
        let ring = 1.0 - smoothstep(panel.pointer.w * 0.7, panel.pointer.w, distance);
        let dot = vec4<f32>(0.45, 0.8, 1.0, 1.0) * ring;
        colour = dot + colour * (1.0 - dot.a);
    }
    return colour;
}
