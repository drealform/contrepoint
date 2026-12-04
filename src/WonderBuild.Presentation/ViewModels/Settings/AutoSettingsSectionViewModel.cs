using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.ViewModels.Settings;

/// <summary>
/// Base class for settings section ViewModels that automatically discovers and manages
/// generic settings properties (bool, string, number, enum) without requiring hand-coded UI.
/// </summary>
public abstract class AutoSettingsSectionViewModel : ViewModelBase, ISettingsSectionViewModel
{
    public abstract string SectionTitle { get; }

    public ObservableCollection<SettingPropertyItemViewModel> PropertyItems { get; }

    IReadOnlyList<SettingPropertyItemViewModel> ISettingsSectionViewModel.PropertyItems => PropertyItems;

    protected AutoSettingsSectionViewModel()
    {
        PropertyItems = SettingPropertyInspector.Discover(this, this);
    }

    public abstract void LoadFrom(UserSettings settings);

    public abstract void SaveTo(UserSettings settings);

    public virtual Task SaveSecretsOrSideEffectsAsync() => Task.CompletedTask;

    public virtual void ResetToDefaults()
    {
        LoadFrom(new UserSettings());
    }
}
