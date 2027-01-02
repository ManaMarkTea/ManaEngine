using Mana;
using Mana.Code.Materials;
using Mana.Code.Nodes;

namespace ManaGeoTools.Code.Planet
{
    /// <summary>
    /// Paints the planet in colours of one's own instead of a satellite picture: land by its height, sea by its depth, both
    /// in relief. Beside a <see cref="PlanetImageryComponent"/>, which then makes pictures of facts (<see cref="PlanetFacts"/>)
    /// for painted_earth.wgsl to colour as it draws, so every setting here shows at once and nothing is painted ahead.
    /// </summary>
    public sealed class PlanetPaintComponent : ManaComponent
    {
        public const string ScriptType = "PlanetPaint";

        public bool Enabled { get; set; } = true;

        /// <summary>Land near the sea's level.</summary>
        public Vector4 Lowland { get; set; } = Colour(0x2f5171);

        /// <summary>Land at 700 m.</summary>
        public Vector4 Hills { get; set; } = Colour(0x3d5f7c);

        /// <summary>Land at 1500 m.</summary>
        public Vector4 Highland { get; set; } = Colour(0x56738b);

        /// <summary>Land at 2600 m.</summary>
        public Vector4 Mountains { get; set; } = Colour(0x7f95a6);

        /// <summary>Land at 4200 m and over.</summary>
        public Vector4 Peaks { get; set; } = Colour(0xb9c6d0);

        /// <summary>Mixed into the land toward the poles.</summary>
        public Vector4 Ice { get; set; } = Colour(0xa9bccb);

        /// <summary>Sea at the shore.</summary>
        public Vector4 Shallows { get; set; } = Colour(0x1d4f74);

        /// <summary>Sea 200 m deep.</summary>
        public Vector4 Shelf { get; set; } = Colour(0x11344f);

        /// <summary>Sea 3500 m deep.</summary>
        public Vector4 Deep { get; set; } = Colour(0x081a31);

        /// <summary>Sea 8000 m deep.</summary>
        public Vector4 Abyss { get; set; } = Colour(0x040d1c);

        /// <summary>How strongly slopes are shaded: 0 flat colour, 1 as drawn on a relief map.</summary>
        public float Relief { get; set; } = 1.0f;

        /// <summary>The way the relief's light comes from, degrees clockwise from north.</summary>
        public float ReliefLightFrom { get; set; } = 315.0f;

        public PlanetPaintComponent(ManaSceneNode owner) : base(owner)
        {
            Name = "Planet Paint";
        }

        public override void UpdateComponent()
        {
            base.UpdateComponent();
            if (!Enabled || Owner is not PlanetNode planet || planet.TryGetLeafMeshes() is not { } meshes)
            {
                return;
            }
            // Every frame: patches come and go, and each has a material of its own.
            var settings = Settings(planet);
            foreach (var mesh in meshes)
            {
                if (!PlanetFacts.IsFacts(mesh.ImageryPath) || mesh.Materials.Length == 0)
                {
                    continue;
                }
                var material = mesh.Materials[0];
                foreach (var (name, value) in settings)
                {
                    if (!material.ShaderUniforms.TryGetValue(name, out var current) || !Holds(current, value))
                    {
                        Set(material, name, value);
                    }
                }
            }
        }

        private List<(string Name, object Value)> Settings(PlanetNode planet)
        {
            var from = ReliefLightFrom * MathF.PI / 180.0f;
            return
            [
                ("lowland", Rgb(Lowland)), ("hills", Rgb(Hills)), ("highland", Rgb(Highland)), ("mountains", Rgb(Mountains)), ("peaks", Rgb(Peaks)),
                ("ice", Rgb(Ice)), ("shallows", Rgb(Shallows)), ("shelf", Rgb(Shelf)), ("deep", Rgb(Deep)), ("abyss", Rgb(Abyss)),
                ("relief", Relief),
                // Ground that rises away from the light faces it: a slope up to the east is lit from the west.
                ("light", new Vector2(-MathF.Sin(from), MathF.Cos(from))),
                ("centre", planet.WorldTransform.Translation),
                ("north", Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitY, planet.WorldTransform)))
            ];
        }

        private static bool Holds(ManaMaterialUniformValue current, object value) => value switch
        {
            float number => current.FloatValue == number,
            Vector2 pair => current.Vector2Value == pair,
            Vector3 triple => current.Vector3Value == triple,
            _ => false
        };

        private static void Set(ManaMaterial material, string name, object value)
        {
            switch (value)
            {
                case float number:
                    material.SetShaderUniform(name, number);
                    break;
                case Vector2 pair:
                    material.SetShaderUniform(name, pair);
                    break;
                case Vector3 triple:
                    material.SetShaderUniform(name, triple);
                    break;
            }
        }

        private static Vector3 Rgb(Vector4 colour) => new(colour.X, colour.Y, colour.Z);

        private static Vector4 Colour(int rgb) => new((rgb >> 16 & 255) / 255.0f, (rgb >> 8 & 255) / 255.0f, (rgb & 255) / 255.0f, 1.0f);
    }
}
