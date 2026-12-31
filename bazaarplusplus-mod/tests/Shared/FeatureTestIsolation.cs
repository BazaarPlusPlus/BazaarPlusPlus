using System.Reflection;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Tests;
using Xunit;
using Xunit.Sdk;

[assembly: CollectionBehavior(DisableTestParallelization = true)]
[assembly: FeatureTestIsolation]

namespace BazaarPlusPlus.Tests;

// Features share process-wide localization and logging. A new sink receives the previous
// pipeline's pending storm warnings on install, so flush while the old sink is still active.
internal sealed class FeatureTestIsolationAttribute : BeforeAfterTestAttribute
{
    public override void After(MethodInfo methodUnderTest)
    {
        BppLog.Flush();
        LocalizationTestBootstrap.Install();
    }
}
