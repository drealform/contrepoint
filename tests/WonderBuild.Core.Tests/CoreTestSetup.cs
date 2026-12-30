using System.Globalization;
using System.Runtime.CompilerServices;

namespace WonderBuild.Core.Tests;

internal static class CoreTestSetup
{
    /// <summary>
    /// Formatted numbers ("4,000") follow the current culture, which is right for the UI; tests pin it so their expected
    /// text holds on any machine (as PresentationTestSetup does for the Presentation tests).
    /// </summary>
    [ModuleInitializer]
    internal static void PinCulture()
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
    }
}
