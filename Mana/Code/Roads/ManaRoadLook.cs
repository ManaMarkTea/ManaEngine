namespace Mana.Code.Roads
{
    /// <summary>What a road is made of.</summary>
    public enum ManaRoadStyle
    {
        Dirt,
        Sand,
        CityAsphalt,
        CountryAsphalt,
        Rainbow
    }

    /// <summary>How a road's sides end.</summary>
    public enum ManaRoadEdge
    {
        /// <summary>Runs out over the ground, thinning in patches.</summary>
        Fade,
        /// <summary>A kerb and a pavement.</summary>
        Kerb,
        /// <summary>Stops clean, with a side to it.</summary>
        Crisp,
        /// <summary>Rolls down a solid shoulder.</summary>
        Shoulder
    }

    public enum ManaRoadLines
    {
        None,
        /// <summary>White dashes between lanes.</summary>
        Lanes,
        /// <summary>Those, a yellow line between the two directions, and white edges.</summary>
        Full,
        /// <summary>Dashes that grow in from nothing where a lane is added on the right (a rally stage's).</summary>
        Chalk
    }

    /// <summary>Everything a style decides. Colours are as seen; the surface picture only adds its grain to them.</summary>
    public sealed record ManaRoadLook
    {
        /// <summary>The style it was made from (its colours may be a level's own).</summary>
        public ManaRoadStyle Style { get; init; }
        public required Vector3 Surface { get; init; }

        /// <summary>Hard-edged bands across the road, left to right, in place of <see cref="Surface"/>.</summary>
        public Vector3[]? Bands { get; init; }

        /// <summary>One colour for the whole of it: the bands' mean if it has any.</summary>
        public Vector3 Plain
        {
            get
            {
                if (Bands is { Length: > 0 })
                {
                    return Bands.Aggregate(Vector3.Zero, (sum, band) => sum + band) / Bands.Length;
                }
                return Surface;
            }
        }

        /// <summary>Where the bands part, from -1 at the left edge to 1 at the right (one more than the bands); null shares the width equally.</summary>
        public float[]? BandEdges { get; init; }

        /// <summary>The bands run into each other instead of stopping where the next starts.</summary>
        public bool BandsBlend { get; init; }

        /// <summary>How far each row's shade differs from the next's.</summary>
        public float Streaks { get; init; }

        /// <summary>How much darker the wheel tracks in each lane are.</summary>
        public float Ruts { get; init; }

        /// <summary>How far the colour wanders in patches.</summary>
        public float Mottle { get; init; }

        /// <summary>A repaired square of asphalt here and there.</summary>
        public float Repairs { get; init; }

        public float Glow { get; init; }
        public float Roughness { get; init; } = 0.9f;

        /// <summary>A material pack in Assets/Materials, the average colour of its picture, and the metres one copy covers.</summary>
        public string? Material { get; init; }
        public Vector3 MaterialMean { get; init; } = Vector3.One;
        public float MaterialMetres { get; init; } = 2.5f;

        public ManaRoadLines Lines { get; init; }
        public Vector3 LineColor { get; init; } = new(0.86f, 0.86f, 0.83f);
        public float LineWidth { get; init; } = 0.13f;
        public float DashOn { get; init; } = 3.0f;
        public float DashEvery { get; init; } = 9.0f;

        public ManaRoadEdge Edge { get; init; }

        /// <summary>The colour that fades out (<see cref="ManaRoadEdge.Fade"/>) or the pavement's.</summary>
        public Vector3 EdgeColor { get; init; }
        public string? EdgeMaterial { get; init; }
        public Vector3 EdgeMaterialMean { get; init; } = Vector3.One;

        /// <summary>Metres the fade reaches past the road at its narrowest and widest, and past its two ends.</summary>
        public float FadeNear { get; init; } = 1.4f;
        public float FadeFar { get; init; } = 3.6f;
        public float FadeEnd { get; init; } = 14.0f;

        /// <summary>Metres the fade's colour creeps in over the road's own edge, in patches.</summary>
        public float Creep { get; init; }

        /// <summary>The shoulder's width and colour (<see cref="ManaRoadEdge.Shoulder"/>).</summary>
        public float Shoulder { get; init; } = 1.0f;
        public Vector3 ShoulderColor { get; init; }

        /// <summary>The pavement's width, metres.</summary>
        public float Pavement { get; init; }

        private const string Sand = "Assets/Materials/Ground/sand.zip";
        // Named concrete, but it is a picture of asphalt.
        private const string Asphalt = "Assets/Materials/concrete.zip";
        private static readonly Vector3 SandMean = new(0.64f, 0.57f, 0.40f);
        private static readonly Vector3 AsphaltMean = new(0.47f, 0.49f, 0.47f);

        public static ManaRoadLook Of(ManaRoadStyle style) => Make(style) with { Style = style };

        private static ManaRoadLook Make(ManaRoadStyle style) => style switch
        {
            ManaRoadStyle.Sand => new ManaRoadLook
            {
                Surface = new Vector3(0.80f, 0.70f, 0.49f), Ruts = 0.09f, Mottle = 0.07f,
                Material = Sand, MaterialMean = SandMean, MaterialMetres = 3.0f,
                EdgeColor = new Vector3(0.82f, 0.72f, 0.51f), EdgeMaterial = Sand, EdgeMaterialMean = SandMean,
                FadeNear = 3.0f, FadeFar = 7.5f, FadeEnd = 20.0f
            },
            ManaRoadStyle.CityAsphalt => new ManaRoadLook
            {
                Surface = new Vector3(0.255f, 0.26f, 0.275f), Ruts = 0.08f, Mottle = 0.05f, Repairs = 0.12f, Roughness = 0.85f,
                Material = Asphalt, MaterialMean = AsphaltMean,
                Lines = ManaRoadLines.Full,
                Edge = ManaRoadEdge.Kerb, EdgeColor = new Vector3(0.60f, 0.59f, 0.57f), Pavement = 2.2f
            },
            ManaRoadStyle.CountryAsphalt => new ManaRoadLook
            {
                Surface = new Vector3(0.36f, 0.355f, 0.35f), Ruts = -0.05f, Mottle = 0.12f, Repairs = 0.3f,
                Material = Asphalt, MaterialMean = AsphaltMean,
                Lines = ManaRoadLines.Full,
                EdgeColor = new Vector3(0.55f, 0.48f, 0.37f), EdgeMaterial = Sand, EdgeMaterialMean = SandMean,
                FadeNear = 1.0f, FadeFar = 2.6f, FadeEnd = 8.0f, Creep = 0.5f
            },
            ManaRoadStyle.Rainbow => new ManaRoadLook
            {
                Surface = Vector3.One, Glow = 0.45f, Roughness = 0.35f, Lines = ManaRoadLines.Lanes,
                Bands =
                [
                    new Vector3(1.00f, 0.26f, 0.42f), new Vector3(1.00f, 0.59f, 0.22f), new Vector3(0.99f, 0.89f, 0.29f),
                    new Vector3(0.32f, 0.93f, 0.73f), new Vector3(0.29f, 0.75f, 1.00f), new Vector3(0.45f, 0.39f, 0.98f),
                    new Vector3(0.86f, 0.44f, 0.96f)
                ],
                Edge = ManaRoadEdge.Crisp, EdgeColor = new Vector3(0.93f, 0.93f, 1.0f)
            },
            _ => new ManaRoadLook
            {
                Surface = new Vector3(0.66f, 0.54f, 0.40f), Ruts = 0.16f, Mottle = 0.10f,
                Material = Sand, MaterialMean = SandMean, MaterialMetres = 2.2f,
                EdgeColor = new Vector3(0.62f, 0.50f, 0.36f), EdgeMaterial = Sand, EdgeMaterialMean = SandMean
            }
        };
    }
}
