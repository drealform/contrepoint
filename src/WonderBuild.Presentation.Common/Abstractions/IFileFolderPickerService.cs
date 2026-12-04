using System.Threading;
using System.Threading.Tasks;

namespace WonderBuild.Presentation.Common.Abstractions;

public interface IFileFolderPickerService
{
    Task<string?> PickFileAsync(string? initialDirectory = null, string? title = null, CancellationToken ct = default);
    Task<string?> PickFolderAsync(string? initialDirectory = null, string? title = null, CancellationToken ct = default);
}
