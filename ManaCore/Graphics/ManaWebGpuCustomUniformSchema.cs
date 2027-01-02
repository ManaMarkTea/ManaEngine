using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;

namespace ManaCore.Graphics
{
    public enum ManaCustomUniformElementKind
    {
        Float,
        SignedInt,
        UnsignedInt,
        Bool
    }

    public readonly record struct ManaCustomUniformFieldDefinition(
        string Name,
        string TypeText,
        int Offset,
        int ComponentCount,
        ManaCustomUniformElementKind ElementKind,
        int DeclarationIndex,
        float? DefaultScalar,
        Vector4? DefaultVector,
        float? SoftMin,
        float? SoftMax);

    public sealed class ManaWebGpuCustomUniformSchema
    {
        public static readonly ManaWebGpuCustomUniformSchema Empty = new(Array.Empty<ManaCustomUniformFieldDefinition>(), 16);

        public ManaWebGpuCustomUniformSchema(IReadOnlyList<ManaCustomUniformFieldDefinition> fields, int bufferSize)
        {
            Fields = fields;
            BufferSize = Math.Max(bufferSize, 16);
            FieldNames = fields
                .Select(field => field.Name)
                .ToHashSet(StringComparer.Ordinal);
            FieldMap = fields.ToDictionary(field => field.Name, field => field, StringComparer.Ordinal);
        }

        public IReadOnlyList<ManaCustomUniformFieldDefinition> Fields { get; }

        public HashSet<string> FieldNames { get; }

        public IReadOnlyDictionary<string, ManaCustomUniformFieldDefinition> FieldMap { get; }

        public int BufferSize { get; }
    }

    public static class ManaWebGpuCustomUniformSchemaCache
    {
        private const string DefaultShaderFileName = "pbr_irradiance.wgsl";

        /// <summary>The PBR shader with a planet's ground painted from a picture of facts: lit, and drawn solid, as PBR is.</summary>
        public const string PaintedEarthShader = "ManaPaintedEarthShader";

        /// <summary>Whether a mesh is lit by pbr_irradiance.wgsl, under its own name or another's that includes it.</summary>
        public static bool IsPbr(string? shaderName) => shaderName is null or "ManaPbrShader" or PaintedEarthShader;

        private static readonly Regex CustomUniformStructRegex = new(
            @"struct\s+CustomMaterialUniform\s*\{(?<body>.*?)\}\s*;",
            RegexOptions.Singleline | RegexOptions.Compiled);

        private static readonly Regex CustomUniformFieldRegex = new(
            @"^\s*(?<name>\w+)\s*:\s*(?<type>[^,\r\n/]+)\s*,?\s*$",
            RegexOptions.Multiline | RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex PropertyAnnotationRegex = new(
            @"^\s*//\s*PROPERTY\s*\((?<args>.*)\)\s*$",
            RegexOptions.Multiline | RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex PropertyMinRegex = new(
            @"\bmin\s*=\s*(?<value>[-+]?\d*\.?\d+(?:[eE][-+]?\d+)?)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex PropertyMaxRegex = new(
            @"\bmax\s*=\s*(?<value>[-+]?\d*\.?\d+(?:[eE][-+]?\d+)?)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex PropertyDefaultRegex = new(
            @"\bdefault\s*=\s*(?<value>[-+]?\d*\.?\d+(?:[eE][-+]?\d+)?)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex PropertyDefaultArrayRegex = new(
            @"\bdefault\s*=\s*\[(?<values>[^\]]+)\]",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly IReadOnlyDictionary<string, string> ExplicitShaderFileNames =
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["ManaLightningBallShader"] = "lightning_ball.wgsl",
                ["ManaLiquidBallShader"] = "liquid_ball.wgsl",
                ["ManaNearOceanShader"] = "near_ocean.wgsl",
                ["ManaDrapedLineShader"] = "draped_line.wgsl",
                ["ManaOceanShader"] = "ocean.wgsl",
                ["ManaPlanetWaterShader"] = "planet_water.wgsl",
                ["ManaPlanetRoadShader"] = "planet_road.wgsl",
                ["ManaPbrShader"] = DefaultShaderFileName,
                [PaintedEarthShader] = "painted_earth.wgsl",
                ["ManaWaterShader"] = "water.wgsl",
            };

        private static readonly Dictionary<string, ManaWebGpuCustomUniformSchema> Schemas = new(StringComparer.Ordinal);

        private static readonly Dictionary<string, long> FailedAt = new(StringComparer.Ordinal);

        private static readonly object SchemaLock = new();

        public static ManaWebGpuCustomUniformSchema GetSchema(string? shaderName)
        {
            shaderName ??= "ManaPbrShader";
            lock (SchemaLock)
            {
                if (Schemas.TryGetValue(shaderName, out var cached))
                {
                    return cached;
                }

                // Asked every draw: a file that could not be read is tried again a second later, not each time.
                if (FailedAt.TryGetValue(shaderName, out var failedAt) && Environment.TickCount64 - failedAt < 1000)
                {
                    return ManaWebGpuCustomUniformSchema.Empty;
                }

                var schema = LoadSchema(shaderName, out var readFailed);
                if (readFailed)
                {
                    FailedAt[shaderName] = Environment.TickCount64;
                }
                else
                {
                    Schemas[shaderName] = schema;
                    FailedAt.Remove(shaderName);
                }
                return schema;
            }
        }

        public static string? GetSchemaDiagnostic(string? shaderName)
        {
            if (string.IsNullOrWhiteSpace(shaderName))
            {
                return "No shader assigned.";
            }

            if (!TryResolveShaderFileName(shaderName, out var shaderFileName))
            {
                return $"No WGSL shader file resolved for '{shaderName}'.";
            }

            var shaderPath = ResolveWebGpuShaderPath(shaderFileName);
            if (shaderPath == null)
            {
                return $"Resolved '{shaderName}' to '{shaderFileName}', but the file was not found.";
            }

            string source;
            try
            {
                source = File.ReadAllText(shaderPath);
            }
            catch (Exception ex)
            {
                return $"Could not read '{shaderFileName}': {ex.Message}";
            }

            var hasPropertyAnnotations = PropertyAnnotationRegex.IsMatch(source);
            var hasCustomUniformStruct = CustomUniformStructRegex.IsMatch(source);
            if (!hasPropertyAnnotations && !hasCustomUniformStruct)
            {
                return null;
            }

            var schema = ParseSchema(source);
            if (schema.Fields.Count > 0)
            {
                return null;
            }

            if (!hasCustomUniformStruct)
            {
                return $"'{shaderFileName}' has PROPERTY annotations but no CustomMaterialUniform struct.";
            }

            return hasPropertyAnnotations
                ? $"'{shaderFileName}' has PROPERTY annotations, but no editable fields were parsed."
                : $"'{shaderFileName}' declares CustomMaterialUniform, but no editable fields were parsed.";
        }

        private static ManaWebGpuCustomUniformSchema LoadSchema(string shaderName, out bool readFailed)
        {
            readFailed = false;
            if (!TryResolveShaderFileName(shaderName, out var shaderFileName))
            {
                return ManaWebGpuCustomUniformSchema.Empty;
            }

            var shaderPath = ResolveWebGpuShaderPath(shaderFileName);
            if (shaderPath == null)
            {
                return ManaWebGpuCustomUniformSchema.Empty;
            }

            // A file held for a moment (a build copying it, a virus scan) is read again rather than taken as having no
            // uniforms: an empty layout binds 16 bytes where the shader wants more, and every frame that draws it fails.
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    return ParseSchema(File.ReadAllText(shaderPath));
                }
                catch (IOException) when (attempt < 10 && !OperatingSystem.IsBrowser())
                {
                    Thread.Sleep(50);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Console.WriteLine($"[WebGPU] Could not read '{shaderFileName}' for its material uniforms: {ex.Message}");
                    readFailed = true;
                    return ManaWebGpuCustomUniformSchema.Empty;
                }
            }
        }

        private static ManaWebGpuCustomUniformSchema ParseSchema(string wgslSource)
        {
            var structMatch = CustomUniformStructRegex.Match(wgslSource);
            if (!structMatch.Success)
            {
                return ManaWebGpuCustomUniformSchema.Empty;
            }

            var fields = new List<ManaCustomUniformFieldDefinition>();
            var declarationIndex = 0;
            var offset = 0;
            var structAlignment = 1;
            string? pendingPropertyArgs = null;

            foreach (var line in structMatch.Groups["body"].Value.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                var propertyMatch = PropertyAnnotationRegex.Match(line);
                if (propertyMatch.Success)
                {
                    pendingPropertyArgs = propertyMatch.Groups["args"].Value;
                    continue;
                }

                var fieldMatch = CustomUniformFieldRegex.Match(line);
                if (!fieldMatch.Success)
                {
                    continue;
                }

                var name = fieldMatch.Groups["name"].Value;
                var typeText = fieldMatch.Groups["type"].Value.Trim();
                if (!TryParseFieldType(typeText, out var componentCount, out var elementKind, out var alignment, out var size))
                {
                    declarationIndex++;
                    continue;
                }

                offset = Align(offset, alignment);
                TryParseDefaultScalar(pendingPropertyArgs, out var defaultScalar);
                TryParseDefaultVector(pendingPropertyArgs, out var defaultVector);
                TryParseSoftRange(pendingPropertyArgs, out var softMin, out var softMax);
                pendingPropertyArgs = null;

                fields.Add(new ManaCustomUniformFieldDefinition(
                    name,
                    typeText,
                    offset,
                    componentCount,
                    elementKind,
                    declarationIndex,
                    defaultScalar,
                    defaultVector,
                    softMin,
                    softMax));
                offset += size;
                structAlignment = Math.Max(structAlignment, alignment);
                declarationIndex++;
            }

            if (fields.Count == 0)
            {
                return ManaWebGpuCustomUniformSchema.Empty;
            }

            var bufferSize = Align(offset, structAlignment);
            return new ManaWebGpuCustomUniformSchema(fields, bufferSize);
        }

        private static bool TryParseFieldType(
            string typeText,
            out int componentCount,
            out ManaCustomUniformElementKind elementKind,
            out int alignment,
            out int size)
        {
            componentCount = 0;
            elementKind = ManaCustomUniformElementKind.Float;
            alignment = 0;
            size = 0;

            if (TryParseScalarType(typeText, out elementKind))
            {
                componentCount = 1;
                alignment = sizeof(float);
                size = sizeof(float);
                return true;
            }

            var vectorMatch = Regex.Match(typeText, @"^vec(?<components>[2-4])\s*<\s*(?<element>f32|i32|u32|bool)\s*>$", RegexOptions.IgnoreCase);
            if (!vectorMatch.Success)
            {
                return false;
            }

            componentCount = int.Parse(vectorMatch.Groups["components"].Value);
            if (!TryParseScalarType(vectorMatch.Groups["element"].Value, out elementKind))
            {
                return false;
            }

            size = componentCount * sizeof(float);
            alignment = componentCount switch
            {
                2 => 2 * sizeof(float),
                3 => 4 * sizeof(float),
                4 => 4 * sizeof(float),
                _ => sizeof(float)
            };

            return true;
        }

        private static bool TryParseScalarType(string typeText, out ManaCustomUniformElementKind elementKind)
        {
            switch (typeText.Trim())
            {
                case "f32":
                    elementKind = ManaCustomUniformElementKind.Float;
                    return true;
                case "i32":
                    elementKind = ManaCustomUniformElementKind.SignedInt;
                    return true;
                case "u32":
                    elementKind = ManaCustomUniformElementKind.UnsignedInt;
                    return true;
                case "bool":
                    elementKind = ManaCustomUniformElementKind.Bool;
                    return true;
                default:
                    elementKind = ManaCustomUniformElementKind.Float;
                    return false;
            }
        }

        private static int Align(int value, int alignment)
        {
            if (alignment <= 1)
            {
                return value;
            }

            var remainder = value % alignment;
            return remainder == 0 ? value : value + (alignment - remainder);
        }

        private static void TryParseSoftRange(string? propertyArgs, out float? softMin, out float? softMax)
        {
            softMin = null;
            softMax = null;

            if (string.IsNullOrWhiteSpace(propertyArgs))
            {
                return;
            }

            var minMatch = PropertyMinRegex.Match(propertyArgs);
            if (minMatch.Success &&
                float.TryParse(minMatch.Groups["value"].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsedMin))
            {
                softMin = parsedMin;
            }

            var maxMatch = PropertyMaxRegex.Match(propertyArgs);
            if (maxMatch.Success &&
                float.TryParse(maxMatch.Groups["value"].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsedMax))
            {
                softMax = parsedMax;
            }
        }

        private static void TryParseDefaultScalar(string? propertyArgs, out float? defaultScalar)
        {
            defaultScalar = null;
            if (string.IsNullOrWhiteSpace(propertyArgs))
            {
                return;
            }

            var defaultMatch = PropertyDefaultRegex.Match(propertyArgs);
            if (defaultMatch.Success &&
                float.TryParse(defaultMatch.Groups["value"].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsedDefault))
            {
                defaultScalar = parsedDefault;
            }
        }

        private static void TryParseDefaultVector(string? propertyArgs, out Vector4? defaultVector)
        {
            defaultVector = null;
            if (string.IsNullOrWhiteSpace(propertyArgs))
            {
                return;
            }

            var arrayMatch = PropertyDefaultArrayRegex.Match(propertyArgs);
            if (!arrayMatch.Success)
            {
                return;
            }

            var parts = arrayMatch.Groups["values"].Value
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length == 0)
            {
                return;
            }

            Span<float> values = stackalloc float[4];
            for (var i = 0; i < Math.Min(parts.Length, 4); i++)
            {
                if (!float.TryParse(parts[i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out values[i]))
                {
                    return;
                }
            }

            defaultVector = new Vector4(values[0], values[1], values[2], values[3]);
        }

        public static string ResolveShaderFileNameOrDefault(string? shaderName)
        {
            return TryResolveShaderFileName(shaderName, out var shaderFileName)
                ? shaderFileName
                : DefaultShaderFileName;
        }

        public static bool TryResolveShaderFileName(string? shaderName, out string shaderFileName)
        {
            shaderFileName = string.Empty;
            if (string.IsNullOrWhiteSpace(shaderName))
            {
                return false;
            }

            if (ExplicitShaderFileNames.TryGetValue(shaderName, out var explicitShaderFileName) &&
                !string.IsNullOrWhiteSpace(explicitShaderFileName))
            {
                shaderFileName = explicitShaderFileName;
                return true;
            }

            var inferredFileName = InferShaderFileName(shaderName);
            if (string.IsNullOrWhiteSpace(inferredFileName) ||
                ResolveWebGpuShaderPath(inferredFileName) == null)
            {
                return false;
            }

            shaderFileName = inferredFileName;
            return true;
        }

        private static string InferShaderFileName(string shaderName)
        {
            var name = shaderName.Trim();
            if (name.StartsWith("Mana", StringComparison.Ordinal))
            {
                name = name["Mana".Length..];
            }

            if (name.EndsWith("Shader", StringComparison.Ordinal))
            {
                name = name[..^"Shader".Length];
            }

            return name.Length == 0 ? string.Empty : $"{ToSnakeCase(name)}.wgsl";
        }

        private static string ToSnakeCase(string value)
        {
            var builder = new StringBuilder(value.Length + 4);
            for (var i = 0; i < value.Length; i++)
            {
                var current = value[i];
                if (current == '_' || current == '-' || char.IsWhiteSpace(current))
                {
                    AppendSeparator(builder);
                    continue;
                }

                if (char.IsUpper(current) && i > 0)
                {
                    var previous = value[i - 1];
                    var nextIsLower = i + 1 < value.Length && char.IsLower(value[i + 1]);
                    if (char.IsLower(previous) || char.IsDigit(previous) || nextIsLower)
                    {
                        AppendSeparator(builder);
                    }
                }

                builder.Append(char.ToLowerInvariant(current));
            }

            return builder.ToString();
        }

        private static void AppendSeparator(StringBuilder builder)
        {
            if (builder.Length > 0 && builder[^1] != '_')
            {
                builder.Append('_');
            }
        }

        private static string? ResolveWebGpuShaderPath(string shaderFileName)
        {
            string[] candidates =
            {
                Path.Combine(Environment.CurrentDirectory, "Assets", "Shaders", "WebGpu", shaderFileName),
                Path.Combine(Environment.CurrentDirectory, "ManaGraphics", "Assets", "Shaders", "WebGpu", shaderFileName),
                Path.Combine(Environment.CurrentDirectory, "..", "ManaGraphics", "Assets", "Shaders", "WebGpu", shaderFileName),
                Path.Combine(AppContext.BaseDirectory, "Assets", "Shaders", "WebGpu", shaderFileName),
                Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "ManaGraphics", "Assets", "Shaders", "WebGpu", shaderFileName),
            };

            foreach (var candidate in candidates)
            {
                var fullPath = Path.GetFullPath(candidate);
                if (File.Exists(fullPath))
                {
                    return fullPath;
                }
            }

            return null;
        }
    }
}
