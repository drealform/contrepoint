using System.Threading.Tasks;

namespace WonderBuild.Presentation.Abstractions;

public interface IClipboardService
{
    Task SetTextAsync(string text);
    Task<string> GetTextAsync();
}