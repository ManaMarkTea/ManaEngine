using ManaCore.Diagnostics;

namespace ManaCore.Loading
{
    public enum ManaLoadingStage
    {
        NotStarted,
        BackgroundWork,
        /// <summary>The background work, where it is done in steps on the frame's thread (<see cref="ManaLoadingCoordinator.WorkInSteps"/>).</summary>
        Steps,
        InitializeRenderer,
        WaitingForDependencies,
        /// <summary>What is loaded is being started: a game builds its world here.</summary>
        Starting,
        Completed,
        Failed
    }

    public sealed class ManaLoadingCoordinator
    {
        private readonly Action _initializeRenderer;
        private readonly Action _finalizeGpuUploads;
        private readonly Func<bool> _canComplete;
        private readonly Func<IEnumerable<ManaLoadingProgress>> _start;
        private IEnumerator<ManaLoadingProgress>? _steps;
        private volatile ManaLoadingStage _stage = ManaLoadingStage.NotStarted;

        public ManaLoadingCoordinator(
            Action initializeRenderer,
            Action finalizeGpuUploads,
            Func<bool> canComplete,
            Func<IEnumerable<ManaLoadingProgress>> start)
        {
            _initializeRenderer = initializeRenderer;
            _finalizeGpuUploads = finalizeGpuUploads;
            _canComplete = canComplete;
            _start = start;
        }

        public ManaLoadingViewModel Progress { get; } = new();

        /// <summary>How full the bar is when the loaded world starts; a game that builds much of it then leaves room here.</summary>
        public float StartsAt { get; init; } = 0.95f;

        /// <summary>How full it is when the graphics are waited for, before that.</summary>
        public float PreparesAt { get; init; } = 0.95f;

        public ManaLoadingStage Stage => _stage;
        public bool IsLoading => Progress.IsActive;

        public void Begin(string status = "Starting background load")
        {
            _stage = ManaLoadingStage.BackgroundWork;
            Progress.Start(status, 0.0f);

            // IsLoading is true from this line on, which is what the loading overlay's visibility binding
            // watches -- so this is the earliest moment the screen could legitimately be on screen. Compared
            // against the frame-loop and first-present markers elsewhere, the gap after this one is time the
            // screen was ready to show and nothing had rendered a frame yet.
            ManaLog.WriteDiagnosticElapsed("Loading began; the loading screen can show from here.");
        }

        /// <summary>The background work done on the frame's thread, a frame drawn between its steps.</summary>
        public void WorkInSteps(IEnumerable<ManaLoadingProgress> steps)
        {
            _steps = steps.GetEnumerator();
            _stage = ManaLoadingStage.Steps;
        }

        public void CompleteBackgroundWork()
        {
            if (_stage == ManaLoadingStage.BackgroundWork)
            {
                _stage = ManaLoadingStage.InitializeRenderer;
            }
        }

        public void Fail(Exception exception)
        {
            Fail(exception.Message);
        }

        public void Fail(string message)
        {
            _stage = ManaLoadingStage.Failed;
            Progress.HasFailed = true;
            Progress.Report(new ManaLoadingProgress($"Loading failed: {message}", Progress.Progress));
        }

        public void Update()
        {
            if (!IsLoading)
            {
                return;
            }

            try
            {
                switch (_stage)
                {
                    case ManaLoadingStage.Steps:
                        if (_steps!.Advance(Progress))
                        {
                            break;
                        }
                        _steps = null;
                        _stage = ManaLoadingStage.InitializeRenderer;
                        break;

                    case ManaLoadingStage.InitializeRenderer:
                        Progress.Report(new ManaLoadingProgress("Initializing graphics renderer", PreparesAt - 0.1f));
                        _initializeRenderer();
                        Progress.Report(new ManaLoadingProgress("Finalizing GPU uploads", PreparesAt));
                        _stage = ManaLoadingStage.WaitingForDependencies;
                        break;

                    case ManaLoadingStage.WaitingForDependencies:
                        if (!_canComplete())
                        {
                            break;
                        }

                        _finalizeGpuUploads();
                        _steps = _start().Within(StartsAt, 1.0f).GetEnumerator();
                        _stage = ManaLoadingStage.Starting;
                        break;

                    case ManaLoadingStage.Starting:
                        if (_steps!.Advance(Progress))
                        {
                            break;
                        }
                        _steps = null;
                        _stage = ManaLoadingStage.Completed;
                        Progress.Complete();
                        break;
                }
            }
            catch (Exception exception)
            {
                Fail(exception);
            }
        }
    }
}
