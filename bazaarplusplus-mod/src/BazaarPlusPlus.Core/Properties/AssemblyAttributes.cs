using System.Runtime.CompilerServices;

// Test assemblies only (ADR-0012 §4): a host reaches Core through its public types.
[assembly: InternalsVisibleTo("AndroidHost.Tests")]
[assembly: InternalsVisibleTo("BundlePipeline.Tests")]
[assembly: InternalsVisibleTo("CombatImpact.Corpus")]
[assembly: InternalsVisibleTo("Core.Tests")]
[assembly: InternalsVisibleTo("RuntimeIntegration.Tests")]
