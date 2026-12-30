namespace BazaarPlusPlus.Android.Host;

internal sealed class AndroidInteractionLifecycle
{
    private readonly AndroidInteractionOperations _operations;
    private bool _stopped;

    public AndroidInteractionLifecycle(AndroidInteractionOperations operations) =>
        _operations = operations;

    public void Start(Action construct, Action rollback, Action<Exception> report)
    {
        try
        {
            construct();
        }
        catch (Exception exception)
        {
            rollback();
            report(exception);
        }
    }

    public void StartHistory(Action construct, Action rollback, Action<Exception> report) =>
        Start(construct, rollback, report);

    public void Frame()
    {
        _operations.BindMainThread();
        _operations.Pump();
        _operations.DevLogin();
        _operations.Guarded("power", _operations.Power);
        _operations.Record();
        _operations.Replay();
        _operations.Panels();
        _operations.MountTouch();
        _operations.Guarded("touch_ui", _operations.Touch);
        _operations.Guarded("quest_preview", _operations.Quest);
        _operations.Guarded("encounter_preview", _operations.Encounter);
        _operations.Guarded("hero_portraits", _operations.HeroPortraits);
        if (_operations.RankDisplay != null)
            _operations.Guarded("rank_display", _operations.RankDisplay);
        _operations.Guarded("end_of_run_capture", _operations.EndOfRun);
        _operations.Guarded("frame_rate", _operations.FrameRate);
        _operations.Guarded("render_scale", _operations.RenderScale);
        _operations.Font();
        _operations.Settings();
        _operations.Rental();
        _operations.Version();
        _operations.Guarded("update_prompt", _operations.Prompt);
        _operations.RefreshLabel();
        _operations.Guarded("jit_warmup", _operations.Warmup);
    }

    public void LateFrame()
    {
        _operations.Guarded("collection_ownership", _operations.LateCollectionOwnership);
        _operations.LateTooltip();
        _operations.Guarded("hero_portraits_late", _operations.LateHeroPortraits);
        if (_operations.LatePower != null)
            _operations.Guarded("power_late", _operations.LatePower);
    }

    public void SceneLoaded(bool mainMenu)
    {
        _operations.Guarded("scene_loaded:power", _operations.Wake);
        _operations.Guarded("scene_loaded:upgrade_preview", _operations.ReleaseUpgrade);
        _operations.Guarded("scene_loaded:combat_status", _operations.ResetCombat);
        _operations.Guarded("scene_loaded:hero_portraits", _operations.SceneHeroPortraits);
        _operations.Guarded("scene_loaded:overlay_panels", _operations.ScenePanels);
        if (mainMenu)
            _operations.Guarded("scene_loaded:version_check", _operations.BeginVersion);
    }

    public void PauseChanged(bool paused) =>
        _operations.Guarded(
            paused ? "app_lifecycle:pause" : "app_lifecycle:resume",
            () =>
            {
                if (paused)
                {
                    _operations.PauseTouch();
                    _operations.PauseRecord();
                }
                else
                {
                    _operations.Guarded("resume:power", _operations.Wake);
                    _operations.ResumeRecord();
                }
            }
        );

    public void Stop()
    {
        if (_stopped)
            return;
        _operations.RetireFeatures();
        _operations.StopTouch();
        _operations.StopHistory();
        _operations.StopReplay();
        _operations.StopPanels();
        _operations.StopFont();
        _operations.StopPump();
        _operations.StopRecord();
        _stopped = true;
    }
}

internal sealed record AndroidInteractionOperations
{
    public required Action BindMainThread { get; init; }
    public required Action Pump { get; init; }
    public required Action DevLogin { get; init; }
    public required Action Record { get; init; }
    public required Action Replay { get; init; }
    public required Action Panels { get; init; }
    public required Action Power { get; init; }
    public required Action Wake { get; init; }
    public required Action MountTouch { get; init; }
    public required Action Touch { get; init; }
    public required Action Quest { get; init; }
    public required Action Encounter { get; init; }
    public required Action HeroPortraits { get; init; }
    public Action? RankDisplay { get; init; }
    public required Action LateCollectionOwnership { get; init; }
    public required Action LateTooltip { get; init; }
    public required Action LateHeroPortraits { get; init; }
    public Action? LatePower { get; init; }
    public required Action SceneHeroPortraits { get; init; }
    public required Action EndOfRun { get; init; }
    public required Action FrameRate { get; init; }
    public required Action RenderScale { get; init; }
    public required Action Font { get; init; }
    public required Action Settings { get; init; }
    public required Action Rental { get; init; }
    public required Action Version { get; init; }
    public required Action Prompt { get; init; }
    public required Action RefreshLabel { get; init; }
    public required Action Warmup { get; init; }
    public required Action ReleaseUpgrade { get; init; }
    public required Action ResetCombat { get; init; }
    public required Action ScenePanels { get; init; }
    public required Action BeginVersion { get; init; }
    public required Action PauseTouch { get; init; }
    public required Action PauseRecord { get; init; }
    public required Action ResumeRecord { get; init; }
    public required Action RetireFeatures { get; init; }
    public required Action StopTouch { get; init; }
    public required Action StopHistory { get; init; }
    public required Action StopReplay { get; init; }
    public required Action StopPanels { get; init; }
    public required Action StopFont { get; init; }
    public required Action StopPump { get; init; }
    public required Action StopRecord { get; init; }
    public required Action<string, Action> Guarded { get; init; }
}
