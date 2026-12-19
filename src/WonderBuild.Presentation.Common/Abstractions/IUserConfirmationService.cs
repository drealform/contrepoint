using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace WonderBuild.Presentation.Abstractions;

/// <summary>
/// Platform-agnostic abstraction for prompting the user with a binary confirmation dialog.
/// Implemented by WPF (MessageBox/Window), Godot (ConfirmationDialog), and headless/test harnesses.
/// </summary>
public interface IUserConfirmationService
{
    Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default);

    /// <summary>
    /// A modal dialog with one button per choice, in order. Returns the index of the button pressed; closing the dialog
    /// without a button picks the last choice, so the last choice must be the safe way out.
    /// </summary>
    Task<int> ChooseAsync(string title, string message, IReadOnlyList<string> choices, CancellationToken ct = default);

    /// <summary>
    /// <see cref="ChooseAsync"/> with a checkbox under the message (such as "Don't ask again for this workspace"),
    /// unticked at first. Returns the button pressed and whether the box was ticked. A service without checkboxes asks
    /// without it (never ticked).
    /// </summary>
    async Task<(int Choice, bool Checked)> ChooseWithCheckAsync(
        string title, string message, IReadOnlyList<string> choices, string checkLabel, CancellationToken ct = default) =>
        (await ChooseAsync(title, message, choices, ct).ConfigureAwait(false), false);
}
