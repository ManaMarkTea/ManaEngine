// Shared uniform layouts, included rather than copy-pasted. These MUST stay field-for-field in step with
// ManaWebGpuFrameUniform / ManaWebGpuObjectUniform in ManaWebGpuContext.Uniforms.cs -- WGSL derives
// offsets from declared order.
//
// Shaders used to declare only the prefix they read, which meant any new field had to be added to every
// file that declared enough of the struct to reach it. Declaring the whole thing everywhere costs
// nothing (the buffers are sized for the full structs regardless) and removes that trap.

struct FrameUniform {
    view_projection : mat4x4<f32>,
    camera_position : vec4<f32>,
    irradiance_factors : vec4<f32>,
    light_positions : array<vec4<f32>, 4>,
    light_colors : array<vec4<f32>, 4>,
    time : f32,
    webgpu_debug_mode : f32,
    vertex_normal_length : f32,
    _padding2 : f32,
    // Cascaded shadow maps for the scene's single directional "sun" light (ManaRenderScene.HasSun).
    // See ManaWebGpuContext.Shadows.cs for how these are computed.
    cascade_view_projections : array<mat4x4<f32>, 3>,
    // xyz = view-space far distance of cascades 0..2 (the split scheme), w unused.
    cascade_split_far : vec4<f32>,
    // xyz = normalized direction the light travels (surface-to-light is -sun_direction), w = 1 when a
    // shadow-casting sun exists this frame, 0 otherwise.
    sun_direction : vec4<f32>,
    // rgb = color, a = intensity.
    sun_color : vec4<f32>,
    // Clustered placed lights (ManaLightClusters; the lights themselves are storage buffers, include/point_lights.wgsl):
    // grid xyz = tiles across, tiles down, depth slices (x 0 = no lights), w = light count;
    // depth x = the first slice's start, y = slices per log-unit of depth, zw = viewport in pixels;
    // forward xyz = the camera's look direction.
    cluster_grid : vec4<f32>,
    cluster_depth : vec4<f32>,
    camera_forward : vec4<f32>,
    // ManaWind: xy = unit direction it blows toward (world XZ), z = speed now in m/s, w = gustiness 0..1.
    wind : vec4<f32>,
    // xy = how far the air has carried things (world XZ metres), z = that path's length, w = gust now 0..1.
    wind_motion : vec4<f32>,
    // The probe volume (ManaWebGpuProbeVolume, include/probe_volume.wgsl): xyz its low corner, w 1 when baked;
    // xyz the probes' extent (count times spacing), w the spacing.
    probe_volume_min : vec4<f32>,
    probe_volume_extent : vec4<f32>,
    // Screen-space ambient occlusion (include/probe_volume.wgsl's mana_ambient_occlusion): x 1 when drawn, zw the viewport.
    ambient_occlusion : vec4<f32>,
    // view_projection split in two. Scene geometry goes through these one after the other (projection * (view * world)):
    // the combined matrix on a true-size planet's coordinates rounded clip z and w apart, and far ground drew through near.
    view : mat4x4<f32>,
    projection : mat4x4<f32>,
    // A planet's haze (include/haze.wgsl): colour rgb, w the density a world unit at sea level (0 off); planet centre xyz,
    // w radius; toward the sun xyz, w the air's scale height in world units.
    haze_color : vec4<f32>,
    haze_planet : vec4<f32>,
    haze_sun : vec4<f32>,
    camera_position_remainder : vec4<f32>,
    // A level's Fog (include/haze.wgsl's mana_fog): colour rgb (a tint over the sky's when fog_sun.w is 1), w the density a
    // metre at its base (0 off); x the base's height, y how fast it thins a metre up, z clear metres from the camera, w its
    // most; the sun's glow colour rgb, w 1 to take the sky's colour.
    fog_color : vec4<f32>,
    fog_shape : vec4<f32>,
    fog_sun : vec4<f32>,
};

struct ObjectUniform {
    model : mat4x4<f32>,
    normal_matrix : mat4x4<f32>,
    material_albedo : vec4<f32>,
    material_factors : vec4<f32>,
    material_emission : vec4<f32>,
    outline_color : vec4<f32>,
    outline_parameters : vec4<f32>,
    debug_mode_override : f32,
    flat_shading : f32,
    normal_strength : f32,
    // Matches ManaOpacityMode: 1 opaque, 2 cutout, 3 blend. Auto is resolved before it reaches here.
    opacity_mode : f32,
    // Texture coordinate scale in xy, offset in zw. Applies to every map on the material.
    uv_transform : vec4<f32>,
    parallax : vec4<f32>, // x: inset depth in world metres, y: two-sided lighting, z: share dithered away (a fade), w: sway
    relative_model_origin : vec4<f32>,
    fade_from : vec4<f32>, // x: the world height a fade starts at, when y is 1, else it is all over, and y -1 draws only up to that height; z: how much it stands out
};
