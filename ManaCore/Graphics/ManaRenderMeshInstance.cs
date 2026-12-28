using System.Collections.Generic;
using System.Numerics;

namespace ManaCore.Graphics
{
    public sealed record ManaRenderMeshInstance
    {
        /// <summary>Optional render-only static batching scope; scene nodes remain independent.</summary>
        public string? StaticBatchKey { get; init; }

        public string? InstanceKey { get; init; }

        /// <summary>
        /// Meshes that replace one another (a terrain patch and the finer ones it splits into): one that goes away keeps
        /// drawing while a newcomer of its group still waits for its upload, so the swap leaves no hole for a frame.
        /// </summary>
        public string? HandoverGroup { get; init; }
        public string? MeshKey { get; init; }
        public ulong MeshVersion { get; init; }
        public required string Name { get; init; }
        public required ManaMeshCpuData MeshData { get; init; }
        public required Matrix4x4 WorldTransform { get; init; }
        public ManaPosition? PrecisePosition { get; init; }

        /// <summary>
        /// Many copies of this mesh, in place of the one at <see cref="WorldTransform"/>: a forest in one record. Only for
        /// opaque and cut-out meshes of the standard shader. Reflection captures and effect masks leave copies out.
        /// </summary>
        public ManaMeshCopies? Copies { get; init; }

        /// <summary>The box round the mesh where it stands, or round every copy of it.</summary>
        public (Vector3 Min, Vector3 Max) WorldBounds()
        {
            if (Copies != null)
            {
                return Copies.Bounds;
            }
            return MeshData.WorldBounds(WorldTransform);
        }

        /// <summary>The mesh, or each of its copies, as a plain record of its own.</summary>
        public IEnumerable<ManaRenderMeshInstance> Separate()
        {
            if (Copies == null)
            {
                return [this];
            }
            return Copies.Clusters.SelectMany(shown => shown.Cluster.Places).Select(place => this with { Copies = null, WorldTransform = place });
        }

        public Vector3 PositionRelativeTo(in ManaCameraData camera)
        {
            if (PrecisePosition == null && camera.PrecisePosition == null)
            {
                return WorldTransform.Translation - camera.Position;
            }
            return ((PrecisePosition ?? new ManaPosition(WorldTransform.Translation))
                - (camera.PrecisePosition ?? new ManaPosition(camera.Position))).ToVector3();
        }
        public string? ShaderName { get; init; }
        public Vector4 Albedo { get; init; } = Vector4.One;
        public float Metallic { get; init; }
        public float Roughness { get; init; } = 1.0f;
        public bool FlatShaded { get; init; }
        public bool Unlit { get; init; }
        public float AmbientOcclusion { get; init; } = 1.0f;
        public Vector4 Emission { get; init; } = Vector4.Zero;
        public float EmissionStrength { get; init; }
        public float? PbrDebugMode { get; init; }
        public bool IncludeInEnvironmentCapture { get; init; } = true;
        public bool IsTransparent { get; init; }
        public bool DisableDepthWrite { get; init; }

        /// <summary>Drawn after everything else, ignoring depth, so it can never be hidden behind scene geometry. Editor handles.</summary>
        public bool AlwaysOnTop { get; init; }

        public bool OutlineEnabled { get; init; }

        /// <summary>The post effects whose scope covers this mesh, a bit per slot (<see cref="ManaPostEffects"/>).</summary>
        public byte PostEffects { get; init; }
        public Vector4 OutlineColor { get; init; } = new(1.0f, 0.82f, 0.18f, 1.0f);
        public float OutlineWidth { get; init; } = 2.0f;

        /// <summary>Selected in the editor: its edges are drawn faintly over it.</summary>
        public bool SelectionWireframe { get; init; }

        /// <summary>Each side lit as the side facing the camera: a thin sheet seen from both sides.</summary>
        public bool TwoSidedLighting { get; init; }

        /// <summary>
        /// Light of its own for what must be seen against its surroundings (the player's car in a forest's shade): its edges and
        /// the faces turned to the sky are lifted, whatever its colour and however deep the shadow. 0 none, 1 plain to see.
        /// </summary>
        public float StandOut { get; init; }

        /// <summary>
        /// Drawn only up to this height in the world, with a glowing edge in <see cref="BuiltGlow"/> and its hollow inside showing:
        /// something being printed or raised from the ground. Null draws all of it. Shadows ignore it.
        /// </summary>
        public float? BuiltTo { get; init; }

        public Vector3 BuiltGlow { get; init; } = new(1.0f, 0.45f, 0.08f);

        /// <summary>The share of its pixels drawn, picked by an ordered dither: below 1 it dissolves in or out of view (scenery at the draw distance). Shadows ignore it.</summary>
        public float Fade { get; init; } = 1.0f;

        /// <summary>
        /// Above 0, each of its <see cref="Copies"/> between the camera and its subject is dithered from this many metres over
        /// its foot to its top (<see cref="ManaViewClearing"/>), so the subject shows and the foot still says something stands
        /// there. Needs clusters with <see cref="ManaMeshCluster.Stands"/>. Shadows ignore it.
        /// </summary>
        public float ClearsViewAbove { get; init; }

        /// <summary>Drawn into the shadow maps; off, the light passes through it.</summary>
        public bool CastsShadows { get; init; } = true;

        /// <summary>
        /// Bends in the world's wind (pbr_irradiance.wgsl's mana_sway): 1 a tree's usual sway, 0 still. Each vertex's colour
        /// alpha is then how much it bends (0 at the foot, 1 at the top), not opacity -- only for opaque meshes. Shadows ignore it.
        /// </summary>
        public float Sway { get; init; }

        /// <summary>A textured terrain: drawn by the PBR shader's MANA_TERRAIN build, its vertex colour four layer weights.</summary>
        public bool TerrainLayers { get; init; }

        /// <summary>
        /// Texture coordinate scale in XY and offset in ZW, applied to every map on this material.
        /// <para>
        /// A material property rather than mesh data: the same brick texture wants a different repeat on a
        /// wall than on a doorframe, and neither should mean editing the mesh.
        /// </para>
        /// </summary>
        public Vector4 UvTransform { get; init; } = new(1.0f, 1.0f, 0.0f, 0.0f);

        /// <summary>Apparent recess in world metres; zero disables parallax.</summary>
        public float InsetDepth { get; init; }

        /// <summary>How strongly the normal map perturbs the surface. 0 ignores it entirely.</summary>
        public float NormalStrength { get; init; } = 1.0f;

        /// <summary>What the renderer does with this material's alpha. Never Auto -- resolved before here.</summary>
        public ManaOpacityMode OpacityMode { get; init; } = ManaOpacityMode.Opaque;

        /// <summary>Alpha below this is discarded in <see cref="ManaOpacityMode.Cutout"/>.</summary>
        public float AlphaCutoff { get; init; } = 0.5f;

        /// <summary>
        /// How solid the material is before any opacity map. Multiplies the albedo's own alpha, so the two
        /// compose rather than one overriding the other.
        /// </summary>
        public float Opacity { get; init; } = 1.0f;

        // Per-material named uniform overrides (from ManaMaterial.ShaderUniforms), normalized to
        // Vector4 (float in .X, vec3 in .XYZ) so this stays backend-agnostic. Consumed by shaders
        // that declare a matching custom uniform block (see ManaWebGpuContext.Uniforms.cs).
        public IReadOnlyDictionary<string, Vector4>? CustomShaderUniforms { get; init; }
    }
}
