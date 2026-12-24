using System.Text.Json;
using System.Text.Json.Nodes;

namespace ManaCore.Assets;

/// <summary>Reusable character details shared by the editor and story producers. Dialogue belongs to shots.</summary>
public sealed class ManaCharacterProfile
{
    public string Path { get; }
    public string Id { get; }
    public string Name { get; }
    public string Role { get; }
    public string Prefab { get; }
    public double Height { get; }
    public string Backstory { get; }
    /// <summary>A voice in OpenAI's VoiceCaster library, or empty for a character voiced only on this machine.</summary>
    public string OpenAiVoiceCasterId { get; }
    public string Direction { get; }
    /// <summary>The local voice's sample to speak like (Tools/Voices), relative to the game's Content; empty for its default.</summary>
    public string VoiceReference { get; }
    /// <summary>Chatterbox's emotion: 0.25 flat, 0.5 natural, 0.8+ theatrical.</summary>
    public double VoiceExaggeration { get; }
    public JsonObject Config { get; }

    private ManaCharacterProfile(string path, JsonObject config)
    {
        Path = path;
        Config = config;
        string Required(JsonObject obj, string key)
        {
            if (obj[key] is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text))
            {
                return text;
            }
            throw new InvalidDataException($"Missing or invalid '{key}' in {path}.");
        }

        Id = Required(config, "id");
        Name = Required(config, "name");
        Role = Required(config, "role");
        Prefab = Required(config, "prefab");
        Backstory = Required(config, "backstory");
        if (config["height"] is not JsonValue size || !size.TryGetValue<double>(out var height) || !double.IsFinite(height) || height <= 0)
        {
            throw new InvalidDataException($"Expected a positive height in metres in {path}.");
        }
        Height = height;
        var voice = config["voice"] as JsonObject ?? throw new InvalidDataException($"Missing voice in {path}.");
        OpenAiVoiceCasterId = voice["openAiVoiceCasterId"]?.GetValue<string>() ?? "";
        Direction = Required(voice, "direction");
        VoiceReference = voice["reference"]?.GetValue<string>() ?? "";
        VoiceExaggeration = 0.5;
        if (voice["exaggeration"] is JsonValue lively && lively.TryGetValue<double>(out var exaggeration))
        {
            VoiceExaggeration = exaggeration;
        }
    }

    public static IEnumerable<ManaCharacterProfile> ReadAll(string contentRoot, Action<string>? report = null)
    {
        var directory = System.IO.Path.Combine(contentRoot, "Characters");
        if (!Directory.Exists(directory))
        {
            yield break;
        }
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in Directory.EnumerateFiles(directory, "*.json").Order(StringComparer.OrdinalIgnoreCase))
        {
            ManaCharacterProfile profile;
            try
            {
                var config = JsonNode.Parse(File.ReadAllText(path)) as JsonObject
                    ?? throw new InvalidDataException("Expected a character object.");
                profile = new ManaCharacterProfile(path, config);
                if (!ids.Add(profile.Id))
                {
                    throw new InvalidDataException($"Duplicate character ID '{profile.Id}'.");
                }
            }
            catch (Exception ex) when (report != null && ex is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
            {
                report($"{System.IO.Path.GetFileName(path)} - {ex.Message}");
                continue;
            }
            yield return profile;
        }
    }
}
