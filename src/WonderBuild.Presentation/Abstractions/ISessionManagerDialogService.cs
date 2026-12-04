using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Presentation.Abstractions;

/// <summary>Shows the session manager; completes when it is closed.</summary>
public interface ISessionManagerDialogService
{
    Task ShowAsync(SessionManagerViewModel dialog, CancellationToken ct = default);
}
