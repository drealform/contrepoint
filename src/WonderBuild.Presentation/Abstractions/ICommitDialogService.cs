using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Presentation.Abstractions;

/// <summary>Shows the commit dialog; returns true when the user pressed Commit.</summary>
public interface ICommitDialogService
{
    Task<bool> ShowAsync(CommitDialogViewModel dialog, CancellationToken ct = default);
}
