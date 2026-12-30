using System;

namespace WonderBuild.Presentation.ViewModels.Settings;

/// <summary>
/// Metadata attribute to declare a setting property that should be automatically
/// discovered and rendered across both WPF and Godot Settings UIs.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field, AllowMultiple = false, Inherited = true)]
public sealed class SettingPropertyAttribute : Attribute
{
    public string? DisplayName { get; }
    public string? Description { get; set; }

    /// <summary>The group the setting is in; settings of one group follow each other, under its heading.</summary>
    public string? Category { get; set; }
    public int Order { get; set; }
    public double Min { get; set; } = 0;
    public double Max { get; set; } = 1000;
    public double Step { get; set; } = 1;
    public string? OptionsSource { get; set; }

    /// <summary>
    /// A string property of the section whose text is shown under the control while it is not empty; the section raises
    /// PropertyChanged for it when it changes.
    /// </summary>
    public string? NoteSource { get; set; }

    /// <summary>
    /// A bool property of the section: the setting shows only while it is true (such as a voice of one narrator). The
    /// section raises PropertyChanged for it when it changes.
    /// </summary>
    public string? VisibleSource { get; set; }

    /// <summary>A secret, such as an API key: typed into a masked box and never read aloud.</summary>
    public bool IsSecret { get; set; }

    /// <summary>Shown only on Linux: a setting that changes nothing on Windows or macOS is left out there.</summary>
    public bool LinuxOnly { get; set; }

    public SettingPropertyAttribute(string? displayName = null)
    {
        DisplayName = displayName;
    }
}
