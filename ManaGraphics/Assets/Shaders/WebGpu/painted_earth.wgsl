// A planet's ground in colours of one's own (PlanetPaintComponent): the PBR shader, built with MANA_PAINTED, whose albedo
// comes from a picture of facts (PlanetFacts): r the height, g and b the way the ground faces, a the share that is land.
struct CustomMaterialUniform {
    //PROPERTY(default=[0.1843,0.3176,0.4431])
    lowland : vec3<f32>,
    //PROPERTY(default=[0.2392,0.3725,0.4863])
    hills : vec3<f32>,
    //PROPERTY(default=[0.3373,0.4510,0.5451])
    highland : vec3<f32>,
    //PROPERTY(default=[0.4980,0.5843,0.6510])
    mountains : vec3<f32>,
    //PROPERTY(default=[0.7255,0.7765,0.8157])
    peaks : vec3<f32>,
    //PROPERTY(default=[0.6627,0.7373,0.7961])
    ice : vec3<f32>,
    //PROPERTY(default=[0.1137,0.3098,0.4549])
    shallows : vec3<f32>,
    //PROPERTY(default=[0.0667,0.2039,0.3098])
    shelf : vec3<f32>,
    //PROPERTY(default=[0.0314,0.1020,0.1922])
    deep : vec3<f32>,
    //PROPERTY(default=[0.0157,0.0510,0.1098])
    abyss : vec3<f32>,
    //PROPERTY(default=[0.0,0.0,0.0])
    centre : vec3<f32>,
    //PROPERTY(default=[0.0,1.0,0.0])
    north : vec3<f32>,
    //PROPERTY(default=[0.7071,0.7071])
    light : vec2<f32>,
    //PROPERTY(default=1.0, min=0.0, max=3.0)
    relief : f32,
};

@group(2) @binding(0) var<uniform> custom : CustomMaterialUniform;

// PlanetFacts.HeightRange.
const PaintedHeightRange : f32 = 11000.0;

fn mana_ramp(value : f32, low : f32, high : f32) -> f32 {
    return clamp((value - low) / (high - low), 0.0, 1.0);
}

fn mana_painted_ground(facts : vec4<f32>, world_position : vec3<f32>) -> vec3<f32> {
    let share = facts.r * 2.0 - 1.0;
    let height = share * abs(share) * PaintedHeightRange;

    // Lit from one side whatever the sun does, as a relief map is: 1 on the flat.
    let facing = facts.gb * 2.0 - vec2<f32>(1.0);
    let upright = sqrt(max(1.0 - dot(facing, facing), 0.0025));
    let slope = facing / upright * custom.relief;
    let lit = clamp((dot(slope, custom.light) * 0.7071 + 0.7071) / sqrt(1.0 + dot(slope, slope)) / 0.7071, 0.25, 1.9);

    var land = mix(custom.lowland, custom.hills, mana_ramp(height, 150.0, 700.0));
    land = mix(land, custom.highland, mana_ramp(height, 700.0, 1500.0));
    land = mix(land, custom.mountains, mana_ramp(height, 1500.0, 2600.0));
    land = mix(land, custom.peaks, mana_ramp(height, 2600.0, 4200.0));
    let latitude = degrees(asin(clamp(dot(normalize(world_position - custom.centre), custom.north), -1.0, 1.0)));
    let frozen = mana_ramp(abs(latitude), 66.0, 74.0) * 0.55 + 0.35 * (1.0 - smoothstep(-63.0, -61.0, latitude));
    land = mix(land, custom.ice, frozen) * (1.0 + 0.95 * (lit - 1.0));

    var sea = mix(custom.shallows, custom.shelf, mana_ramp(-height, 0.0, 200.0));
    sea = mix(sea, custom.deep, mana_ramp(-height, 200.0, 3500.0));
    sea = mix(sea, custom.abyss, mana_ramp(-height, 3500.0, 8000.0));
    sea = sea * (1.0 + 0.45 * (clamp(lit, 0.6, 1.5) - 1.0));

    // The colours are as picked, in sRGB; a picture's are linear by the time it is sampled.
    return mana_srgb_to_linear(clamp(mix(sea, land, facts.a), vec3<f32>(0.0), vec3<f32>(1.0)));
}

fn mana_srgb_to_linear(colour : vec3<f32>) -> vec3<f32> {
    return select(pow((colour + 0.055) / 1.055, vec3<f32>(2.4)), colour / 12.92, colour <= vec3<f32>(0.04045));
}

#include "pbr_irradiance.wgsl"
