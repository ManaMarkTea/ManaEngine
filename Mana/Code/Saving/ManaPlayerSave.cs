using System.Text.Json;
using System.Text.Json.Nodes;
using ManaCore.Diagnostics;
using ManaCore.Graphics;

namespace Mana.Code.Saving
{
    /// <summary>
    /// A game's saved progress for this player: one JSON object, kept in a file on a computer or phone and in the browser's
    /// own storage on the web. Change <see cref="Data"/>, then <see cref="Save"/>.
    /// </summary>
    public sealed class ManaPlayerSave
    {
        private const string PlayerKey = "player";
        private static readonly Dictionary<string, string> Unkept = new(StringComparer.Ordinal);

        private readonly string _game;
        private readonly bool _keep;
        private readonly string? _folder;

        /// <param name="game">Letters, digits and hyphens.</param>
        /// <param name="keep">
        /// False for scripted runs and tests: it starts empty, lasts only while the app runs, and never touches the player's own.
        /// </param>
        /// <param name="folder">Where to keep it instead of the app's own folder.</param>
        public ManaPlayerSave(string game, bool keep = true, string? folder = null)
        {
            if (game.Length == 0 || !game.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
            {
                throw new ArgumentException($"'{game}' cannot name a save.", nameof(game));
            }
            _game = game;
            _keep = keep;
            _folder = folder;
            Data = Load();
            if (Text(PlayerKey) is not { Length: >= 16 })
            {
                Data[PlayerKey] = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
                Save();
            }
        }

        public JsonObject Data { get; }

        public string Game => _game;

        /// <summary>How often <see cref="Save"/> was called: whether anything may have changed since.</summary>
        public int Changes { get; private set; }

        /// <summary>This player's secret, made with the save. Never shown: others see <see cref="Recording.ManaRun.PlayerKey"/> of it.</summary>
        public string Player => Text(PlayerKey)!;

        /// <summary>Where runs are kept, or null when nothing is (a script, or the browser).</summary>
        public string? RunsFolder
        {
            get
            {
                if (!_keep || OperatingSystem.IsBrowser())
                {
                    return null;
                }
                return Path.Combine(Folder, "Runs", _game);
            }
        }

        private string Folder => _folder ?? ManaUiSettingsStorage.SettingsDirectory;

        private string FilePath => Path.Combine(Folder, "Saves", _game + ".json");

        public string? Text(string key)
        {
            if (Data[key] is JsonValue value && value.TryGetValue<string>(out var text))
            {
                return text;
            }
            return null;
        }

        public float? Number(string key)
        {
            if (Data[key] is JsonValue value && value.TryGetValue<double>(out var number) && double.IsFinite(number))
            {
                return (float)number;
            }
            return null;
        }

        /// <summary>The object under a key, made if it is not there.</summary>
        public JsonObject Section(string key)
        {
            if (Data[key] is JsonObject found)
            {
                return found;
            }
            var made = new JsonObject();
            Data[key] = made;
            return made;
        }

        public void Save()
        {
            Changes++;
            var text = Data.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
            if (!_keep)
            {
                lock (Unkept)
                {
                    Unkept[_game] = text;
                }
                return;
            }
            try
            {
#if MANA_BROWSER
                ManaCore.Browser.ManaBrowserSettingsBridge.Set("save-" + _game, text);
#else
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                // Whole or not at all: closing the game part way must not lose the old save.
                File.WriteAllText(FilePath + ".tmp", text);
                File.Move(FilePath + ".tmp", FilePath, overwrite: true);
#endif
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                ManaLog.WriteDiagnostic($"[Save] Cannot save {_game}: {error.Message}");
            }
        }

        private JsonObject Load()
        {
            var text = ReadText();
            if (string.IsNullOrWhiteSpace(text))
            {
                return new JsonObject();
            }
            try
            {
                if (JsonNode.Parse(text) is JsonObject data)
                {
                    return data;
                }
            }
            catch (JsonException error)
            {
                ManaLog.WriteDiagnostic($"[Save] {_game} is damaged and starts again: {error.Message}");
            }
#if !MANA_BROWSER
            // Kept beside the new one, in case it can be repaired.
            if (_keep)
            {
                try
                {
                    File.Copy(FilePath, FilePath + ".damaged", overwrite: true);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    ManaLog.WriteDiagnostic($"[Save] Cannot keep the damaged save: {error.Message}");
                }
            }
#endif
            return new JsonObject();
        }

        private string? ReadText()
        {
            if (!_keep)
            {
                lock (Unkept)
                {
                    return Unkept.GetValueOrDefault(_game);
                }
            }
#if MANA_BROWSER
            return ManaCore.Browser.ManaBrowserSettingsBridge.TryGet("save-" + _game);
#else
            try
            {
                if (File.Exists(FilePath))
                {
                    return File.ReadAllText(FilePath);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                ManaLog.WriteDiagnostic($"[Save] Cannot read {_game}: {error.Message}");
            }
            return null;
#endif
        }
    }
}
