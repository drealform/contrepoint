using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.ViewModels.Settings;

/// <summary>
/// Base class for dynamically discovered and rendered settings properties.
/// </summary>
public abstract class SettingPropertyItemViewModel : ViewModelBase
{
    public string PropertyName { get; }
    public string DisplayName { get; }
    public string? Description { get; }
    public string? Category { get; }

    /// <summary>The category, on the first setting of its group: shown as a heading above the card.</summary>
    public string? Heading { get; internal set; }
    public int Order { get; }
    public abstract Type PropertyType { get; }

    private Func<string?>? _noteGetter;
    private string? _note;

    /// <summary>The section property the note comes from (<see cref="SettingPropertyAttribute.NoteSource"/>), if any.</summary>
    public string? NoteSourceName { get; private set; }

    /// <summary>A line shown under the control while it has text, such as a warning about the chosen value.</summary>
    public string? Note
    {
        get => _note;
        private set
        {
            if (SetProperty(ref _note, value)) OnPropertyChanged(nameof(HasNote));
        }
    }

    public bool HasNote => !string.IsNullOrWhiteSpace(_note);

    internal void AttachNote(string sourceName, Func<string?> getter)
    {
        NoteSourceName = sourceName;
        _noteGetter = getter;
        _note = getter();
    }

    public void RefreshNote()
    {
        if (_noteGetter != null) Note = _noteGetter();
    }

    protected SettingPropertyItemViewModel(
        string propertyName,
        string displayName,
        string? description,
        string? category,
        int order)
    {
        PropertyName = propertyName;
        DisplayName = displayName;
        Description = description;
        Category = category;
        Order = order;
    }

    public abstract void RefreshFromSource();
}

public sealed class BoolSettingPropertyViewModel : SettingPropertyItemViewModel
{
    private bool _value;
    private readonly Func<bool> _getter;
    private readonly Action<bool> _setter;

    public override Type PropertyType => typeof(bool);

    public bool Value
    {
        get => _value;
        set
        {
            if (SetProperty(ref _value, value))
            {
                _setter(value);
            }
        }
    }

    public BoolSettingPropertyViewModel(
        string propertyName,
        string displayName,
        string? description,
        string? category,
        int order,
        Func<bool> getter,
        Action<bool> setter)
        : base(propertyName, displayName, description, category, order)
    {
        _getter = getter;
        _setter = setter;
        _value = getter();
    }

    public override void RefreshFromSource()
    {
        Value = _getter();
    }
}

public sealed class StringSettingPropertyViewModel : SettingPropertyItemViewModel
{
    private string _value;
    private readonly Func<string> _getter;
    private readonly Action<string> _setter;

    public override Type PropertyType => typeof(string);
    public IReadOnlyList<string>? Options { get; }
    public bool HasOptions => Options != null && Options.Count > 0;

    public string Value
    {
        get => _value;
        set
        {
            if (SetProperty(ref _value, value))
            {
                _setter(value);
            }
        }
    }

    public StringSettingPropertyViewModel(
        string propertyName,
        string displayName,
        string? description,
        string? category,
        int order,
        Func<string> getter,
        Action<string> setter,
        IReadOnlyList<string>? options = null)
        : base(propertyName, displayName, description, category, order)
    {
        _getter = getter;
        _setter = setter;
        Options = options;
        _value = getter() ?? string.Empty;
    }

    public override void RefreshFromSource()
    {
        Value = _getter() ?? string.Empty;
    }
}

public sealed class NumberSettingPropertyViewModel : SettingPropertyItemViewModel
{
    private double _value;
    private readonly Func<double> _getter;
    private readonly Action<double> _setter;

    public override Type PropertyType => typeof(double);
    public double Min { get; }
    public double Max { get; }
    public double Step { get; }
    public bool IsInteger { get; }
    public bool HasRange => Max > Min;

    public string FormattedValue => IsInteger
        ? _value.ToString("0", System.Globalization.CultureInfo.InvariantCulture)
        : _value.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);

    public double Value
    {
        get => _value;
        set
        {
            double cleanValue = IsInteger ? Math.Round(value) : Math.Round(value, 2);
            if (SetProperty(ref _value, cleanValue))
            {
                _setter(cleanValue);
                OnPropertyChanged(nameof(FormattedValue));
            }
        }
    }

    public NumberSettingPropertyViewModel(
        string propertyName,
        string displayName,
        string? description,
        string? category,
        int order,
        Func<double> getter,
        Action<double> setter,
        double min,
        double max,
        double step,
        bool isInteger)
        : base(propertyName, displayName, description, category, order)
    {
        _getter = getter;
        _setter = setter;
        Min = min;
        Max = max;
        Step = step;
        IsInteger = isInteger;
        double raw = getter();
        _value = isInteger ? Math.Round(raw) : Math.Round(raw, 2);
    }

    public override void RefreshFromSource()
    {
        Value = _getter();
    }
}

public sealed record EnumOptionItem(object Value, string DisplayName);

public sealed class EnumSettingPropertyViewModel : SettingPropertyItemViewModel
{
    private EnumOptionItem? _selectedOption;
    private readonly Func<object> _getter;
    private readonly Action<object> _setter;

    public override Type PropertyType => EnumType;
    public Type EnumType { get; }
    public IReadOnlyList<EnumOptionItem> AvailableOptions { get; }

    public EnumOptionItem? SelectedOption
    {
        get => _selectedOption;
        set
        {
            if (SetProperty(ref _selectedOption, value) && value != null)
            {
                _setter(value.Value);
            }
        }
    }

    public EnumSettingPropertyViewModel(
        string propertyName,
        string displayName,
        string? description,
        string? category,
        int order,
        Type enumType,
        Func<object> getter,
        Action<object> setter,
        IReadOnlyList<EnumOptionItem> availableOptions)
        : base(propertyName, displayName, description, category, order)
    {
        EnumType = enumType;
        _getter = getter;
        _setter = setter;
        AvailableOptions = availableOptions;

        var currentVal = getter();
        _selectedOption = availableOptions.FirstOrDefault(o => Equals(o.Value, currentVal))
            ?? availableOptions.FirstOrDefault();
    }

    public override void RefreshFromSource()
    {
        var currentVal = _getter();
        SelectedOption = AvailableOptions.FirstOrDefault(o => Equals(o.Value, currentVal))
            ?? AvailableOptions.FirstOrDefault();
    }
}
