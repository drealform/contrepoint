using System;
using System.Threading.Tasks;
using System.Windows.Input;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.ViewModels.Settings;

/// <summary>A settings row with a button that acts at once, not on Save (such as an install); its note shows the state.</summary>
public sealed class ActionSettingPropertyViewModel : SettingPropertyItemViewModel
{
    private readonly Func<string> _buttonText;
    private readonly Func<bool> _isEnabled;

    public ActionSettingPropertyViewModel(
        string propertyName, string displayName, string? description, int order, Func<string> buttonText, Func<bool> isEnabled, Func<Task> press)
        : base(propertyName, displayName, description, category: null, order)
    {
        _buttonText = buttonText ?? throw new ArgumentNullException(nameof(buttonText));
        _isEnabled = isEnabled ?? throw new ArgumentNullException(nameof(isEnabled));
        ArgumentNullException.ThrowIfNull(press);
        // Not an AsyncRelayCommand: that one is disabled while it runs, and here the button then cancels.
        PressCommand = new RelayCommand(() => _ = press());
    }

    public override Type PropertyType => typeof(ICommand);

    public ICommand PressCommand { get; }
    public string ButtonText => _buttonText();
    public bool IsEnabled => _isEnabled();

    public override void RefreshFromSource()
    {
        OnPropertyChanged(nameof(ButtonText));
        OnPropertyChanged(nameof(IsEnabled));
        RefreshNote();
    }
}
