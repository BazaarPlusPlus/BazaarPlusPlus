#nullable enable
using BazaarPlusPlus.TestSupport;
using Xunit;

namespace Architecture.Tests;

// Test discovery is opt-in. A project absent from the solutions and runner registries is silently skipped.
public sealed class TestProjectRegistryTests
{
    private const string DesktopSolution = "tests/BazaarPlusPlus.Tests.slnx";
    private const string CoreSolution = "tests/BazaarPlusPlus.CoreTests.slnx";

    private static readonly Dictionary<string, string> Unregistered = new(StringComparer.Ordinal)
    {
        ["CombatImpact.CorpusExport"] =
            "A command-line exporter, not a test: `just mod::test-corpus` runs it with arguments, "
            + "and ScenarioRunner.Tests builds it for its corpus export test.",
    };

    private static readonly Dictionary<string, string> CoreLaneOnly = new(StringComparer.Ordinal)
    {
        ["AndroidHost.Tests"] =
            "It builds against the Interop Snapshot (`just mod::fetch android publisher`), "
            + "not a Managed snapshot, so only the Core lane runs it.",
    };

    [Fact]
    public void Every_test_project_is_in_a_solution_or_the_scenario_runner()
    {
        var registered = DesktopProjects()
            .Concat(CoreProjects())
            .Concat(ScenarioRunnerProjects())
            .ToHashSet(StringComparer.Ordinal);

        var missing = TestProjects()
            .Select(project => project.Name)
            .Where(name => !registered.Contains(name) && !Unregistered.ContainsKey(name))
            .ToArray();

        Assert.True(
            missing.Length == 0,
            "These test projects run nowhere. Add each to "
                + DesktopSolution
                + ", "
                + CoreSolution
                + " or BppScenarioRunnerProjects:\n  "
                + string.Join("\n  ", missing)
        );
    }

    [Fact]
    public void Exceptions_name_existing_unregistered_projects()
    {
        var registered = DesktopProjects()
            .Concat(CoreProjects())
            .Concat(ScenarioRunnerProjects())
            .ToHashSet(StringComparer.Ordinal);
        var existing = TestProjects().Select(project => project.Name).ToHashSet();

        var stale = Unregistered
            .Keys.Where(name => !existing.Contains(name) || registered.Contains(name))
            .ToArray();

        Assert.True(
            stale.Length == 0,
            "Remove these from TestProjectRegistryTests.Unregistered; they are gone or registered:\n  "
                + string.Join("\n  ", stale)
        );
    }

    [Fact]
    public void Managed_free_test_projects_run_in_the_core_lane()
    {
        var coreLane = CoreProjects().Concat(TestCoreProjects()).ToHashSet(StringComparer.Ordinal);

        var missing = TestProjects()
            .Where(project => project.ManagedFree && !coreLane.Contains(project.Name))
            .Select(project => project.Name)
            .ToArray();

        Assert.True(
            missing.Length == 0,
            "These test projects set BppRequiresManagedPath=false but `just mod::test-core` "
                + "skips them. Add each to "
                + CoreSolution
                + " or BppTestCoreProjects:\n  "
                + string.Join("\n  ", missing)
        );
    }

    // Without this, a project in both solutions can leave the desktop one and still satisfy every
    // other rule here, while `just mod::test` stops running it.
    [Fact]
    public void Core_solution_projects_also_run_in_the_desktop_lane()
    {
        var desktop = DesktopProjects().ToHashSet(StringComparer.Ordinal);
        var core = CoreProjects().ToHashSet(StringComparer.Ordinal);

        var missing = core.Where(name => !desktop.Contains(name) && !CoreLaneOnly.ContainsKey(name))
            .Order(StringComparer.Ordinal)
            .ToArray();
        var stale = CoreLaneOnly
            .Keys.Where(name => !core.Contains(name) || desktop.Contains(name))
            .ToArray();

        Assert.True(
            missing.Length == 0,
            "These projects are in "
                + CoreSolution
                + " only, so `just mod::test` skips them. Add each to "
                + DesktopSolution
                + ":\n  "
                + string.Join("\n  ", missing)
        );
        Assert.True(
            stale.Length == 0,
            "Remove these from TestProjectRegistryTests.CoreLaneOnly; they are gone or in "
                + DesktopSolution
                + ":\n  "
                + string.Join("\n  ", stale)
        );
    }

    [Fact]
    public void Core_lane_capsules_are_scenario_runner_capsules()
    {
        var scenarioRunner = ScenarioRunnerProjects().ToHashSet(StringComparer.Ordinal);

        var missing = TestCoreProjects().Where(name => !scenarioRunner.Contains(name)).ToArray();

        Assert.True(
            missing.Length == 0,
            "These BppTestCoreProjects capsules are missing from BppScenarioRunnerProjects, "
                + "so `just mod::test` skips them:\n  "
                + string.Join("\n  ", missing)
        );
    }

    [Fact]
    public void Every_registered_name_has_a_test_project()
    {
        var missing = new List<string>();
        foreach (var (registry, names) in Registries())
        {
            foreach (var name in names)
            {
                var project = Path.Combine(TestInputs.RepoRoot, "tests", name, name + ".csproj");
                if (!File.Exists(project))
                    missing.Add($"{registry}: {name} (no tests/{name}/{name}.csproj)");
            }
        }

        Assert.True(
            missing.Count == 0,
            "These registry entries name no test project:\n  " + string.Join("\n  ", missing)
        );
    }

    // A wildcard Compile Include that matches nothing is not a build error.
    [Fact]
    public void Test_folders_without_a_project_are_compiled_by_one()
    {
        var folders = Directory
            .EnumerateDirectories(Path.Combine(TestInputs.RepoRoot, "tests"))
            .ToArray();
        var includes = folders
            .SelectMany(folder => Directory.EnumerateFiles(folder, "*.csproj"))
            .SelectMany(project =>
                TestInputs.MsBuild(TestInputs.RepoRelative(project)).Descendants("Compile")
            )
            .Select(compile => ((string?)compile.Attribute("Include") ?? "").Replace('\\', '/'))
            .ToArray();

        var orphaned = folders
            .Where(folder =>
                !Directory.EnumerateFiles(folder, "*.csproj").Any()
                && Directory.EnumerateFiles(folder, "*.cs").Any()
            )
            .Select(folder => Path.GetFileName(folder))
            .Where(name =>
                !includes.Any(include =>
                    include.StartsWith("../" + name + "/", StringComparison.Ordinal)
                )
            )
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.True(
            orphaned.Length == 0,
            "These test folders have sources but no project, and no project compiles them:\n  "
                + string.Join("\n  ", orphaned)
        );
    }

    private static IEnumerable<(string Registry, IReadOnlyList<string> Names)> Registries()
    {
        yield return (DesktopSolution, DesktopProjects());
        yield return (CoreSolution, CoreProjects());
        yield return ("BppScenarioRunnerProjects", ScenarioRunnerProjects());
        yield return ("BppTestCoreProjects", TestCoreProjects());
        yield return ("TestProjectRegistryTests.Unregistered", Unregistered.Keys.ToArray());
    }

    private static IReadOnlyList<string> DesktopProjects() => SolutionProjects(DesktopSolution);

    private static IReadOnlyList<string> CoreProjects() => SolutionProjects(CoreSolution);

    private static IReadOnlyList<string> ScenarioRunnerProjects() =>
        PropertyList("BppScenarioRunnerProjects");

    private static IReadOnlyList<string> TestCoreProjects() => PropertyList("BppTestCoreProjects");

    private static IReadOnlyList<string> SolutionProjects(string solution) =>
        TestInputs
            .MsBuild(solution)
            .Descendants("Project")
            .Select(project => (string?)project.Attribute("Path"))
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => Path.GetFileNameWithoutExtension(path!.Replace('\\', '/')))
            .ToArray();

    private static IReadOnlyList<string> PropertyList(string property) =>
        TestInputs
            .MsBuild("Directory.Build.props")
            .Descendants(property)
            .Single()
            .Value.Split(
                ';',
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
            );

    private static IReadOnlyList<TestProject> TestProjects() =>
        Directory
            .EnumerateDirectories(Path.Combine(TestInputs.RepoRoot, "tests"))
            .SelectMany(directory => Directory.EnumerateFiles(directory, "*.csproj"))
            .Select(path =>
            {
                var relative = TestInputs.RepoRelative(path);
                var managedFree = TestInputs
                    .MsBuild(relative)
                    .Descendants("BppRequiresManagedPath")
                    .Any(element =>
                        string.Equals(
                            element.Value.Trim(),
                            "false",
                            StringComparison.OrdinalIgnoreCase
                        )
                    );
                return new TestProject(Path.GetFileNameWithoutExtension(path), managedFree);
            })
            .OrderBy(project => project.Name, StringComparer.Ordinal)
            .ToArray();

    private sealed record TestProject(string Name, bool ManagedFree);
}
