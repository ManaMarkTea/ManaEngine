using System.Diagnostics;
using Mana.Code.UI;
using ManaCore.Imaging;
using ManaEditor.Code.UI.ManaUi;

namespace ManaEditor.Code.Levels
{
    /// <summary>
    /// Saves the editor view as a level's preview (<c>Pictures/&lt;level&gt;.jpg</c> beside it, what the Scenes panel and
    /// the web selector show): the scene across the whole window, without panels or gizmos, cut to 16:9 at 800 x 450.
    /// Takes three frames -- one to switch to the full-window view, one for the camera to fit it, then the capture.
    /// </summary>
    public sealed class LevelPreviewCapture
    {
        public const int Width = 800;
        public const int Height = 450;

        private readonly Func<string, bool, Task>? _captureFrame;
        private string? _levelPath;
        private string? _shotPath;
        private int _step;
        private Task? _capture;
        private bool _gizmosWere;

        public LevelPreviewCapture(Func<string, bool, Task>? captureFrame)
        {
            _captureFrame = captureFrame;
        }

        /// <summary>Said once the picture is written (or failed), for the status line.</summary>
        public Action<string>? Finished { get; set; }

        public bool Busy => _levelPath != null;

        /// <summary>Where a level's preview goes: its folder's Pictures, as a JPG.</summary>
        public static string PathFor(string levelPath) =>
            Path.Combine(Path.GetDirectoryName(Path.GetFullPath(levelPath)) ?? ".", "Pictures", Path.GetFileNameWithoutExtension(levelPath) + ".jpg");

        /// <summary>Starts saving the view as <paramref name="levelPath"/>'s preview; false without a GPU capture, or while one is under way.</summary>
        public bool Request(string levelPath)
        {
            if (_captureFrame == null || Busy)
            {
                return false;
            }
            _levelPath = levelPath;
            _step = 0;
            return true;
        }

        /// <summary>Called once a frame by the editor.</summary>
        public void Update()
        {
            if (_levelPath == null || _captureFrame == null)
            {
                return;
            }
            switch (_step)
            {
                case 0:
                    _gizmosWere = ManaEditorGizmos.Visible;
                    ManaEditorGizmos.Visible = false;
                    ManaEditorGizmos.FullWindowView = true;
                    _step = 1;
                    return;
                case 1:
                    _shotPath = Path.Combine(Path.GetTempPath(), "ManaRenderer", $"preview-{Environment.ProcessId}.png");
                    Directory.CreateDirectory(Path.GetDirectoryName(_shotPath)!);
                    _capture = _captureFrame(_shotPath, true);
                    _step = 2;
                    return;
            }
            if (_capture is not { IsCompleted: true } capture)
            {
                return;
            }

            ManaEditorGizmos.FullWindowView = false;
            ManaEditorGizmos.Visible = _gizmosWere;
            var level = _levelPath;
            _levelPath = null;
            _capture = null;
            try
            {
                if (capture.IsFaulted || _shotPath == null || !File.Exists(_shotPath))
                {
                    throw new IOException(capture.Exception?.GetBaseException().Message ?? "the frame was not captured");
                }
                var target = PathFor(level);
                ManaImageCodec.SavePng(Fit(ManaImageCodec.Load(_shotPath)), target, 92);
                File.Delete(_shotPath);
                ScenesManaView.PreviewChanged();
                Finished?.Invoke($"Saved the view as {Path.GetFileNameWithoutExtension(level)}'s preview.");
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                Trace.TraceWarning($"Could not save a preview for '{level}': {exception}");
                Finished?.Invoke($"Could not save the preview: {exception.Message}");
            }
        }

        /// <summary>The middle 16:9 of a shot, scaled to the preview size.</summary>
        public static ManaImage Fit(ManaImage shot)
        {
            var width = shot.Width;
            var height = shot.Height;
            if (width * Height > height * Width)
            {
                width = Math.Max(1, height * Width / Height);
            }
            else
            {
                height = Math.Max(1, width * Height / Width);
            }
            return shot.Cropped((shot.Width - width) / 2, (shot.Height - height) / 2, width, height).Resized(Width, Height);
        }
    }
}
