using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Text;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Licensing;

namespace WonderBuild.Presentation.ViewModels.Settings;

/// <summary>
/// Reflection inspector that dynamically discovers generic settings properties (bool, string, number, enum)
/// on ViewModels and generates observable item models for UI rendering.
/// </summary>
public static class SettingPropertyInspector
{
    private static readonly HashSet<string> IgnoredPropertyNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "SectionTitle",
        "EqualityContract",
        "PropertyItems",
        "IsEditingScope",
        "ScopeActionText",
        "IsEdgeVoiceSelectionVisible"
    };

    public static ObservableCollection<SettingPropertyItemViewModel> Discover(
        object target,
        INotifyPropertyChanged? notifier = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        notifier ??= target as INotifyPropertyChanged;

        var list = new List<SettingPropertyItemViewModel>();
        var type = target.GetType();
        var properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance);

        for (int i = 0; i < properties.Length; i++)
        {
            var prop = properties[i];
            if (!prop.CanRead || !prop.CanWrite) continue;
            if (prop.GetIndexParameters().Length > 0) continue;
            if (IgnoredPropertyNames.Contains(prop.Name)) continue;
            if (prop.Name.EndsWith("Command", StringComparison.OrdinalIgnoreCase)) continue;

            var attr = prop.GetCustomAttribute<SettingPropertyAttribute>()
                ?? FindFieldAttribute(type, prop.Name);
            if (attr is { LinuxOnly: true } && !OperatingSystem.IsLinux()) continue;

            var item = CreateItem(target, prop, attr, i);
            if (item != null)
            {
                AttachNote(target, item, attr);
                AttachVisibility(target, item, attr);
                list.Add(item);
            }
        }

        var sorted = list.OrderBy(x => x.Order).ToList();
        for (int i = 0; i < sorted.Count; i++)
        {
            if (i == 0 || sorted[i].Category != sorted[i - 1].Category) sorted[i].Heading = sorted[i].Category;
        }
        var collection = new ObservableCollection<SettingPropertyItemViewModel>(sorted);

        if (notifier != null)
        {
            notifier.PropertyChanged += (_, e) =>
            {
                if (string.IsNullOrEmpty(e.PropertyName))
                {
                    for (int j = 0; j < collection.Count; j++)
                    {
                        collection[j].RefreshFromSource();
                        collection[j].RefreshVisibility();
                    }
                    return;
                }

                var match = collection.FirstOrDefault(x => string.Equals(x.PropertyName, e.PropertyName, StringComparison.OrdinalIgnoreCase));
                match?.RefreshFromSource();

                for (int j = 0; j < collection.Count; j++)
                {
                    if (string.Equals(collection[j].NoteSourceName, e.PropertyName, StringComparison.Ordinal))
                    {
                        collection[j].RefreshNote();
                    }
                    if (string.Equals(collection[j].VisibleSourceName, e.PropertyName, StringComparison.Ordinal))
                    {
                        collection[j].RefreshVisibility();
                    }
                }
            };
        }

        return collection;
    }

    private static void AttachNote(object target, SettingPropertyItemViewModel item, SettingPropertyAttribute? attr)
    {
        if (string.IsNullOrEmpty(attr?.NoteSource)) return;
        var source = target.GetType().GetProperty(attr.NoteSource, BindingFlags.Public | BindingFlags.Instance);
        if (source?.PropertyType != typeof(string))
            throw new InvalidOperationException($"NoteSource '{attr.NoteSource}' of {item.PropertyName} is not a public string property.");
        item.AttachNote(attr.NoteSource, () => (string?)source.GetValue(target));
    }

    private static void AttachVisibility(object target, SettingPropertyItemViewModel item, SettingPropertyAttribute? attr)
    {
        if (string.IsNullOrEmpty(attr?.VisibleSource)) return;
        var source = target.GetType().GetProperty(attr.VisibleSource, BindingFlags.Public | BindingFlags.Instance);
        if (source?.PropertyType != typeof(bool))
            throw new InvalidOperationException($"VisibleSource '{attr.VisibleSource}' of {item.PropertyName} is not a public bool property.");
        item.AttachVisibility(attr.VisibleSource, () => (bool)source.GetValue(target)!);
    }

    private static SettingPropertyAttribute? FindFieldAttribute(Type type, string propName)
    {
        string fieldName = $"_{char.ToLowerInvariant(propName[0])}{propName[1..]}";
        var field = type.GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance);
        return field?.GetCustomAttribute<SettingPropertyAttribute>();
    }

    private static SettingPropertyItemViewModel? CreateItem(
        object target,
        PropertyInfo prop,
        SettingPropertyAttribute? attr,
        int defaultOrder)
    {
        var type = prop.PropertyType;
        string displayName = attr?.DisplayName ?? Humanize(prop.Name);
        string? description = attr?.Description;
        string? category = attr?.Category;
        int order = (attr != null && attr.Order != 0) ? attr.Order : (defaultOrder + 10);

        if (type == typeof(bool))
        {
            return new BoolSettingPropertyViewModel(
                prop.Name,
                displayName,
                description,
                category,
                order,
                () => (bool)(prop.GetValue(target) ?? false),
                val => prop.SetValue(target, val));
        }

        if (type.IsEnum)
        {
            // Key benefits are offered from day one, marked as such and listed last (KeyBenefits).
            var options = type == typeof(CelestialGraphTheme)
                ? KeyBenefits.PickerOrder(CelestialThemePalette.DisplayOrder)
                    .Select(theme => new EnumOptionItem(theme, WithKeyMark(CelestialThemePalette.Get(theme).DisplayName, KeyBenefits.IsKeyBenefit(theme))))
                    .ToArray()
                : type == typeof(WonderBuild.Core.Audio.CueSoundTheme)
                    ? KeyBenefits.PickerOrder(Enum.GetValues<WonderBuild.Core.Audio.CueSoundTheme>())
                        .Select(theme => new EnumOptionItem(theme, WithKeyMark(Humanize(theme.ToString()), KeyBenefits.IsKeyBenefit(theme))))
                        .ToArray()
                : type == typeof(WonderBuild.Core.Models.MutationExpandThreshold)
                    ? WonderBuild.Core.Models.MutationKinds.ThresholdDisplayOrder
                        .Select(t => new EnumOptionItem(t, WonderBuild.Core.Models.MutationKinds.ThresholdDisplayName(t)))
                        .ToArray()
                    : Enum.GetValues(type).Cast<object>()
                        .Select(value => new EnumOptionItem(value, Humanize(value.ToString()!)))
                        .ToArray();

            return new EnumSettingPropertyViewModel(
                prop.Name,
                displayName,
                description,
                category,
                order,
                type,
                () => prop.GetValue(target) ?? (options.Length > 0 ? options[0].Value : Activator.CreateInstance(type)!),
                val => prop.SetValue(target, val),
                options);
        }

        if (type == typeof(string))
        {
            var options = ResolveStringOptions(target, prop, attr);
            return new StringSettingPropertyViewModel(
                prop.Name,
                displayName,
                description,
                category,
                order,
                () => (string)(prop.GetValue(target) ?? string.Empty),
                val => prop.SetValue(target, val),
                options,
                attr?.IsSecret ?? false);
        }

        if (IsNumericType(type))
        {
            bool isInt = type == typeof(int) || type == typeof(long) || type == typeof(short) || type == typeof(byte);
            double min = attr?.Min ?? 0;
            double max = attr?.Max ?? 1000;
            double step = attr?.Step ?? (isInt ? 1 : 0.1);

            return new NumberSettingPropertyViewModel(
                prop.Name,
                displayName,
                description,
                category,
                order,
                () => Convert.ToDouble(prop.GetValue(target) ?? 0),
                val => prop.SetValue(target, Convert.ChangeType(val, type)),
                min,
                max,
                step,
                isInt);
        }

        return null;
    }

    private static IReadOnlyList<string>? ResolveStringOptions(object target, PropertyInfo prop, SettingPropertyAttribute? attr)
    {
        string? sourceName = attr?.OptionsSource;
        var targetType = target.GetType();

        if (string.IsNullOrEmpty(sourceName))
        {
            string candidateA = $"Available{prop.Name}s";
            string candidateB = $"Available{prop.Name}";
            if (targetType.GetProperty(candidateA) != null) sourceName = candidateA;
            else if (targetType.GetProperty(candidateB) != null) sourceName = candidateB;
        }

        if (!string.IsNullOrEmpty(sourceName))
        {
            var optionsProp = targetType.GetProperty(sourceName, BindingFlags.Public | BindingFlags.Instance);
            if (optionsProp?.GetValue(target) is IEnumerable enumerable)
            {
                var result = new List<string>();
                foreach (var item in enumerable)
                {
                    if (item != null)
                    {
                        result.Add(item.ToString()!);
                    }
                }
                return result;
            }
        }

        return null;
    }

    private static bool IsNumericType(Type type)
    {
        return type == typeof(int) ||
               type == typeof(double) ||
               type == typeof(float) ||
               type == typeof(long) ||
               type == typeof(short) ||
               type == typeof(byte) ||
               type == typeof(decimal);
    }

    private static string WithKeyMark(string name, bool isKeyBenefit) => isKeyBenefit ? $"{name} ({KeyBenefits.Marker})" : name;

    public static string Humanize(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return string.Empty;

        if (name.StartsWith("Selected", StringComparison.Ordinal) && name.Length > 8 && char.IsUpper(name[8]))
        {
            name = name[8..];
        }

        var sb = new StringBuilder(name.Length + 5);
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            if (i > 0 && char.IsUpper(c) && !char.IsUpper(name[i - 1]))
            {
                sb.Append(' ');
            }
            sb.Append(c);
        }
        return sb.ToString();
    }
}
