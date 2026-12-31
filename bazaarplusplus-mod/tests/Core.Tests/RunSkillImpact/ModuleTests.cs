using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Core.Events;
using BazaarPlusPlus.Core.RunContext;
using BazaarPlusPlus.Localization;
using BazaarPlusPlus.Storage.Paths;
using Xunit;

namespace RunSkillImpact.Tests;

public sealed class ModuleTests : Fixture, IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory();
    private readonly InMemoryBppEventBus _bus = new();
    private readonly RunContextStore _context = new() { IsInGameRun = true };
    private readonly BppSettings _settings;

    public ModuleTests() =>
        _settings = new(IniSettingsStore.Open(Path.Combine(_root.FullName, "settings.cfg")));

    public void Dispose() => _root.Delete(true);

    private string DirectoryPath => PathConstants.RunSkillImpact(_root.FullName);

    private RunSkillImpactModule Start(string? id = null)
    {
        _context.CurrentServerRunId = id;
        _context.IsInGameRun = true;
        var module = new RunSkillImpactModule(_bus, _settings, _context, this, DirectoryPath);
        module.Start();
        return module;
    }

    [Fact]
    public void Reinitialization_after_completion_does_not_restore_the_deleted_ledger()
    {
        using var module = Start("run");
        module.ObserveGameStateSync(new([Skill("s", Gain())], Attr("Gold", 0)));
        module.ObserveGameSim(new([Execute("s")]));
        module.Flush();
        var store = new RunSkillImpactStateStore(DirectoryPath);
        Assert.True(store.TryLoad("run", out var saved));
        Assert.Single(saved!.Ledger["s"]);
        Exit(RunExitKind.Completed);
        _context.IsInGameRun = true;
        _bus.Publish(new RunInitializedObserved { RunId = "run" });
        Assert.Null(module.TryGetRecord("s"));
        Assert.False(store.TryLoad("run", out _));
    }

    [Fact]
    public void Trailing_debounce_detaches_mutable_state_and_dispose_drains_the_last_revision()
    {
        long time = 0;
        _context.CurrentServerRunId = "run";
        var store = new RunSkillImpactStateStore(DirectoryPath);
        var module = new RunSkillImpactModule(
            _bus,
            _settings,
            _context,
            this,
            DirectoryPath,
            () => time
        );
        module.Start();
        module.ObserveGameStateSync(new([Skill("s", Gain())], Attr("Gold", 0), "sync"));
        time += 2 * System.Diagnostics.Stopwatch.Frequency;
        module.ObserveGameSim(new([Execute("s")], "one"));
        time += 2 * System.Diagnostics.Stopwatch.Frequency;
        module.Tick();
        Assert.False(store.TryLoad("run", out _));
        time += System.Diagnostics.Stopwatch.Frequency;
        module.Tick();
        module.ObserveGameSim(new([Execute("s")], "two"));
        Assert.True(SpinWait.SpinUntil(() => store.TryLoad("run", out _), 3000));
        Assert.True(store.TryLoad("run", out var first));
        Assert.Single(first!.Ledger["s"]);
        Assert.Equal(["sync:sync", "sim:one"], first.MessageIds);
        module.Dispose();
        Assert.True(store.TryLoad("run", out var last));
        Assert.Equal(2, last!.Ledger["s"].Count);
        Assert.Equal("sim:two", last.MessageIds.Last());
    }

    [Fact]
    public void Completion_delete_follows_already_queued_snapshot()
    {
        long now = 0;
        _context.CurrentServerRunId = "run";
        using var module = new RunSkillImpactModule(
            _bus,
            _settings,
            _context,
            this,
            DirectoryPath,
            () => now
        );
        module.Start();
        module.ObserveGameSim(new([], "one"));
        now = 3 * System.Diagnostics.Stopwatch.Frequency;
        module.Tick();
        Exit(RunExitKind.Completed);
        module.Flush();
        Assert.False(new RunSkillImpactStateStore(DirectoryPath).TryLoad("run", out _));
    }

    private void Exit(RunExitKind kind)
    {
        _context.IsInGameRun = false;
        _bus.Publish(new RunLifecycleChanged { LastRunExitKind = kind });
    }

    [Fact]
    public void Early_frames_replay_after_id_then_interruption_restores_and_completion_deletes()
    {
        var module = Start();
        var skill = Skill("s", Gain("Gold"), new Aura.IncomeAura(new Value.Fixed(3), true));
        var sync = new RunSkillGameStateSyncInput(
            [skill],
            Attr("Gold", 0),
            ActiveAuras: [Cover("s")]
        );
        var income = new RunSkillGameSimInput([new RunSkillPlayerIncomeGainedEvent(5)], "income");
        module.ObserveGameStateSync(sync);
        module.ObserveGameSim(income);
        module.ObserveGameSim(income);
        Assert.Null(module.TryGetRecord("s"));
        _bus.Publish(new RunInitializedObserved { RunId = "../run:/bad*" });
        Assert.Equal(3, module.TryGetRecord("s")!.Total(RunSkillImpactKind.Income));
        module.ObserveCombatSim(
            new([new([new("Gold", 1, 4)], [Execute("s")])], true, true, "combat")
        );
        Assert.False(Directory.Exists(DirectoryPath));
        Exit(RunExitKind.Interrupted);
        module.Stop();
        Assert.Single(Directory.GetFiles(DirectoryPath));
        module = Start("../run:/bad*");
        Assert.Equal(3, module.TryGetRecord("s")!.Total(Kind.PermanentAttribute));
        module.ObserveGameSim(income);
        Assert.Equal(3, module.TryGetRecord("s")!.Total(RunSkillImpactKind.Income));
        module.ObserveGameSim(income with { MessageId = "next" });
        Assert.Equal(6, module.TryGetRecord("s")!.Total(RunSkillImpactKind.Income));
        module.ObserveGameStateSync(sync);
        module.ObserveGameStateSync(sync);
        module.ObserveGameSim(income with { MessageId = "final" });
        Assert.Equal(9, module.TryGetRecord("s")!.Total(RunSkillImpactKind.Income));
        Exit(RunExitKind.Completed);
        module.Flush();
        Assert.False(
            Directory.Exists(DirectoryPath) && Directory.GetFiles(DirectoryPath).Length > 0
        );
        Assert.Null(module.TryGetRecord("s"));
        module.Stop();
    }

    [Fact]
    public void New_run_prunes_stale_files_and_resets_message_ids()
    {
        var module = Start("old");
        var sync = new RunSkillGameStateSyncInput([Skill("s", Gain())], Attr("Gold", 0), "sync");
        module.ObserveGameStateSync(sync);
        module.ObserveGameSim(new([Execute("s")], "gain"));
        _bus.Publish(new RunInitializedObserved { RunId = "new" });
        module.Flush();
        Assert.False(
            Directory.Exists(DirectoryPath) && Directory.GetFiles(DirectoryPath).Length > 0
        );
        Assert.Null(module.TryGetRecord("s"));
        module.ObserveGameStateSync(sync);
        module.ObserveGameSim(new([Execute("s")], "gain"));
        Assert.NotNull(module.TryGetRecord("s"));
        module.DeletePersistedRun("new");
        module.Flush();
        Assert.False(
            Directory.Exists(DirectoryPath) && Directory.GetFiles(DirectoryPath).Length > 0
        );
        module.Stop();
    }

    [Fact]
    public void Buffer_and_message_history_are_bounded()
    {
        var module = Start();
        module.ObserveGameStateSync(new([Skill("discarded", Gain())], Attr("Gold", 0)));
        module.ObserveGameStateSync(new([Skill("s", Gain())], Attr("Gold", 0)));
        for (int i = 0; i < 255; i++)
            module.ObserveGameSim(new([Execute("s")], i.ToString()));
        _bus.Publish(new RunInitializedObserved { RunId = "run" });
        module.ObserveGameSim(new([Execute("s")], "254"));
        module.ObserveGameSim(new([Execute("s")], "0"));
        Assert.Equal(256, module.TryGetRecord("s")!.Entries.Count);
        module.Flush();
        Assert.True(new RunSkillImpactStateStore(DirectoryPath).TryLoad("run", out var state));
        Assert.Equal(64, state!.MessageIds.Count);
        module.Stop();
    }

    [Fact]
    public void Dock_toggle_hides_tooltips_without_discarding_the_ledger()
    {
        var module = Start("id");
        bool? changed = null;
        var dock = RunSkillImpactSettingsDockEntry.Create(value => changed = value);
        Assert.Equal(30, dock.Order);
        var entry = dock.Build(_settings);
        Assert.Equal("RunSkillImpact", entry.Key);
        Assert.Equal("Run Skill Impact", entry.ResolveLabel("en"));
        Assert.Equal("技能本局收益", entry.ResolveLabel("zh-CN"));
        Assert.True(entry.ReadToggle!());
        string? Tooltip() => module.TryFormatSkillTooltip("s", "en", BppChineseLocaleMode.Mainland);
        module.ObserveGameStateSync(new([Skill("s", Gain())], Attr("HealthMax", 10)));
        Assert.Null(Tooltip());
        module.ObserveGameSim(new([Execute("s")]));
        Assert.Equal("This run: +3 Max Health", Tooltip());
        entry.WriteToggle!(false);
        Assert.False(changed);
        Assert.Null(Tooltip());
        entry.WriteToggle(true);
        Assert.NotNull(Tooltip());
        _context.IsInGameRun = false;
        Assert.Null(Tooltip());
        module.Stop();
    }

    [Theory]
    [InlineData(
        "en",
        BppChineseLocaleMode.Mainland,
        "This run: +4 Max Health (2x) · Spawned 2 Potions, 1 Cocoa · Upgraded 2 times · Saved 4 Gold (1 bought)"
    )]
    [InlineData(
        "zh-CN",
        BppChineseLocaleMode.Mainland,
        "本局累计：+4 最大生命值（2 次） · 生成 2 个药水、1 个可可 · 升级 2 次 · 省下 4 金币（1 件）"
    )]
    [InlineData(
        "zh-TW",
        BppChineseLocaleMode.Taiwan,
        "本局累計：+4 最大生命值（2 次） · 生成 2 個藥水、1 個可可 · 升級 2 次 · 省下 4 金幣（1 件）"
    )]
    public void Localized_summary_omits_empty_records(
        string language,
        BppChineseLocaleMode mode,
        string expected
    )
    {
        Assert.Null(RunSkillImpactFormatter.Format(new([]), language, mode));
        var id = Guid.NewGuid();
        var health = new RunSkillImpactEntry(
            Kind.PermanentAttribute,
            2,
            "s",
            "a",
            null,
            "HealthMax"
        );
        RunSkillImpactRecord record = new([
            health,
            health,
            new(Kind.Spawn, 2, "s", "b", null, Category: RunSkillSpawnCategory.Potion),
            new(
                Kind.Spawn,
                1,
                "s",
                "c",
                null,
                Category: RunSkillSpawnCategory.FixedTemplate,
                TemplateId: id,
                EnglishTitle: "Cocoa"
            ),
            new(Kind.Upgrade, 2, "s", "d", null),
            new(Kind.Purchase, 4, "s", "e", null),
        ]);
        Assert.Equal(
            expected,
            RunSkillImpactFormatter.Format(
                record,
                language,
                mode,
                g => g == id && language != "en" ? "可可" : null
            )
        );
    }

    [Fact]
    public void Failed_save_keeps_the_ledger_dirty_for_a_later_flush()
    {
        File.WriteAllText(DirectoryPath, "blocked");
        var module = Start("run");
        module.ObserveGameStateSync(new([Skill("s", Gain())], Attr("Gold", 0)));
        module.ObserveGameSim(new([Execute("s")]));
        Assert.NotNull(module.TryGetRecord("s"));
        module.Flush();
        File.Delete(DirectoryPath);
        module.Flush();
        Assert.True(new RunSkillImpactStateStore(DirectoryPath).TryLoad("run", out var restored));
        Assert.Single(restored!.Ledger["s"]);
        module.Stop();
    }
}
