using System;
using System.Collections.Generic;
using WonderBuild.Core.Llm;

namespace WonderBuild.Presentation.Abstractions;

public interface IBenchmarkDialogService
{
    void ShowDialog(string? initialProfileName = null, IReadOnlyList<ModelProviderConfig>? draftProfiles = null);
}

public sealed class NoOpBenchmarkDialogService : IBenchmarkDialogService
{
    public void ShowDialog(string? initialProfileName = null, IReadOnlyList<ModelProviderConfig>? draftProfiles = null)
    {
    }
}
