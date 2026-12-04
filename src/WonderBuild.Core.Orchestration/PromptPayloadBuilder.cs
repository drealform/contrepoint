using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Context;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Prompts;

namespace WonderBuild.Core.Orchestration;

public static class PromptPayloadBuilder
{
    /// <summary>
    /// Mode-independent, phase-neutral system instruction (L0). Mode deltas and phase roles live in the
    /// per-phase tail directives so switching modes never invalidates the cached session prefix.
    /// </summary>
    public static string BuildInvariantSystemInstruction(IPromptCatalog prompts)
    {
        ArgumentNullException.ThrowIfNull(prompts);
        return prompts.Get(PromptIds.SystemInstruction);
    }
}
