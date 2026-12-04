using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Staging.ViewModels.Manuscript;

/// <summary>
/// Container grouping an architectural alternative proposal alongside its associated file groups and mutations in linear view.
/// </summary>
public sealed class ManuscriptAlternativeSection : ViewModelBase, IDisposable
{
    public AlternativeVertex Alternative { get; }
    public ObservableCollection<ManuscriptFileGroup> FileGroups { get; } = new();

    public ManuscriptAlternativeSection(AlternativeVertex alternative, IEnumerable<ManuscriptFileGroup> fileGroups)
    {
        Alternative = alternative ?? throw new ArgumentNullException(nameof(alternative));
        ArgumentNullException.ThrowIfNull(fileGroups);

        foreach (var fg in fileGroups)
        {
            FileGroups.Add(fg);
        }
    }

    /// <summary>
    /// Releases the file groups' mutation subscriptions. The collection itself is left as it is: a disposed section
    /// is dropped by its owner, and at app exit clearing a still-bound collection off the UI thread throws.
    /// </summary>
    public void Dispose()
    {
        foreach (var fg in FileGroups)
        {
            fg.Dispose();
        }
    }
}
