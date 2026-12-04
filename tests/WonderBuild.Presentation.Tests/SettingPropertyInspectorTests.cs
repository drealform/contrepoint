using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.ViewModels.Settings;
using Xunit;

namespace WonderBuild.Presentation.Tests;

public class SettingPropertyInspectorTests
{
    private enum TestMode
    {
        Standard,
        HyperDrive,
        Sovereign
    }

    private class SampleSettingsTarget : ViewModelBase
    {
        private bool _active;
        private string _title = "Initial";
        private int _limit = 42;
        private double _factor = 1.5;
        private TestMode _mode = TestMode.Standard;
        private string _selectedFruit = "Apple";

        [SettingProperty("Is Active", Description = "Enables processing", Category = "General", Order = 1)]
        public bool Active
        {
            get => _active;
            set => SetProperty(ref _active, value);
        }

        [SettingProperty("Title Text", Category = "General", Order = 2)]
        public string Title
        {
            get => _title;
            set => SetProperty(ref _title, value);
        }

        [SettingProperty("Limit Count", Min = 1, Max = 100, Step = 1, Category = "Limits", Order = 3)]
        public int Limit
        {
            get => _limit;
            set => SetProperty(ref _limit, value);
        }

        [SettingProperty(Min = 0.0, Max = 5.0, Step = 0.5, Order = 4)]
        public double Factor
        {
            get => _factor;
            set => SetProperty(ref _factor, value);
        }

        [SettingProperty("Engine Mode", Order = 5)]
        public TestMode Mode
        {
            get => _mode;
            set => SetProperty(ref _mode, value);
        }

        public IReadOnlyList<string> AvailableFruits { get; } = new[] { "Apple", "Banana", "Cherry" };

        [SettingProperty("Fruit Selection", OptionsSource = nameof(AvailableFruits), Order = 6)]
        public string SelectedFruit
        {
            get => _selectedFruit;
            set => SetProperty(ref _selectedFruit, value);
        }
    }

    [Fact]
    public void DiscoverProperties_DiscoversAllSupportedTypesInOrder()
    {
        var target = new SampleSettingsTarget();
        var items = SettingPropertyInspector.Discover(target);

        Assert.Equal(6, items.Count);

        var boolItem = Assert.IsType<BoolSettingPropertyViewModel>(items[0]);
        Assert.Equal("Active", boolItem.PropertyName);
        Assert.Equal("Is Active", boolItem.DisplayName);
        Assert.Equal("Enables processing", boolItem.Description);
        Assert.False(boolItem.Value);

        var stringItem = Assert.IsType<StringSettingPropertyViewModel>(items[1]);
        Assert.Equal("Title", stringItem.PropertyName);
        Assert.Equal("Title Text", stringItem.DisplayName);
        Assert.Equal("Initial", stringItem.Value);
        Assert.False(stringItem.HasOptions);

        var intItem = Assert.IsType<NumberSettingPropertyViewModel>(items[2]);
        Assert.Equal("Limit", intItem.PropertyName);
        Assert.Equal(42.0, intItem.Value);
        Assert.True(intItem.IsInteger);
        Assert.Equal(1.0, intItem.Min);
        Assert.Equal(100.0, intItem.Max);
        Assert.True(intItem.HasRange);

        var doubleItem = Assert.IsType<NumberSettingPropertyViewModel>(items[3]);
        Assert.Equal("Factor", doubleItem.PropertyName);
        Assert.Equal("Factor", doubleItem.DisplayName); // Auto-humanized
        Assert.Equal(1.5, doubleItem.Value);
        Assert.False(doubleItem.IsInteger);
        Assert.Equal(0.0, doubleItem.Min);
        Assert.Equal(5.0, doubleItem.Max);

        var enumItem = Assert.IsType<EnumSettingPropertyViewModel>(items[4]);
        Assert.Equal("Mode", enumItem.PropertyName);
        Assert.Equal("Engine Mode", enumItem.DisplayName);
        Assert.Equal(3, enumItem.AvailableOptions.Count);
        Assert.Equal("Standard", enumItem.SelectedOption?.DisplayName);

        var fruitItem = Assert.IsType<StringSettingPropertyViewModel>(items[5]);
        Assert.Equal("SelectedFruit", fruitItem.PropertyName);
        Assert.True(fruitItem.HasOptions);
        Assert.Equal(3, fruitItem.Options?.Count);
        Assert.Equal("Apple", fruitItem.Value);
    }

    [Fact]
    public void PropertyItem_TwoWayBinding_UpdatesUnderlyingInstance()
    {
        var target = new SampleSettingsTarget();
        var items = SettingPropertyInspector.Discover(target);

        var boolItem = items.OfType<BoolSettingPropertyViewModel>().First();
        boolItem.Value = true;
        Assert.True(target.Active);

        var stringItem = items.OfType<StringSettingPropertyViewModel>().First(i => i.PropertyName == "Title");
        stringItem.Value = "Updated Title";
        Assert.Equal("Updated Title", target.Title);

        var intItem = items.OfType<NumberSettingPropertyViewModel>().First(i => i.PropertyName == "Limit");
        intItem.Value = 99;
        Assert.Equal(99, target.Limit);

        var enumItem = items.OfType<EnumSettingPropertyViewModel>().First();
        var hyperOption = enumItem.AvailableOptions.First(o => (TestMode)o.Value == TestMode.HyperDrive);
        enumItem.SelectedOption = hyperOption;
        Assert.Equal(TestMode.HyperDrive, target.Mode);
    }

    [Fact]
    public void PropertyItem_WhenTargetChanges_SynchronizesBack()
    {
        var target = new SampleSettingsTarget();
        var items = SettingPropertyInspector.Discover(target);

        var boolItem = items.OfType<BoolSettingPropertyViewModel>().First();
        target.Active = true;
        Assert.True(boolItem.Value);

        var stringItem = items.OfType<StringSettingPropertyViewModel>().First(i => i.PropertyName == "Title");
        target.Title = "Target Changed";
        Assert.Equal("Target Changed", stringItem.Value);

        var intItem = items.OfType<NumberSettingPropertyViewModel>().First(i => i.PropertyName == "Limit");
        target.Limit = 77;
        Assert.Equal(77.0, intItem.Value);
    }

    [Fact]
    public void NumberSettingPropertyViewModel_RoundsToTwoDecimals_AndFormatsCorrectly()
    {
        double storedDouble = 20.03240058910;
        var doubleProp = new NumberSettingPropertyViewModel(
            "FontSize", "Font Size", null, null, 1,
            () => storedDouble,
            v => storedDouble = v,
            min: 8, max: 32, step: 1, isInteger: false);

        Assert.Equal(20.03, doubleProp.Value);
        Assert.Equal("20.03", doubleProp.FormattedValue);

        var changedProps = new List<string?>();
        doubleProp.PropertyChanged += (_, e) => changedProps.Add(e.PropertyName);

        doubleProp.Value = 0.3000000000;
        Assert.Equal(0.3, doubleProp.Value);
        Assert.Equal("0.30", doubleProp.FormattedValue);
        Assert.Contains(nameof(NumberSettingPropertyViewModel.Value), changedProps);
        Assert.Contains(nameof(NumberSettingPropertyViewModel.FormattedValue), changedProps);

        int storedInt = 1000;
        var intProp = new NumberSettingPropertyViewModel(
            "SampleWidth", "Sample Width", null, null, 2,
            () => storedInt,
            v => storedInt = (int)v,
            min: 200, max: 1000, step: 10, isInteger: true);

        Assert.Equal(1000.0, intProp.Value);
        Assert.Equal("1000", intProp.FormattedValue);

        intProp.Value = 450.7;
        Assert.Equal(451.0, intProp.Value);
        Assert.Equal("451", intProp.FormattedValue);
    }

    [Fact]
    public void SectionViewModels_AutoPopulatePropertyItems()
    {
        var general = new GeneralSettingsSectionViewModel();
        Assert.NotEmpty(general.PropertyItems);
        Assert.Contains(general.PropertyItems, p => p.PropertyName == nameof(GeneralSettingsSectionViewModel.SelectedGraphTheme));
        Assert.Contains(general.PropertyItems, p => p.PropertyName == nameof(GeneralSettingsSectionViewModel.DisableVisualEffects));

        var appearance = new AppearanceSettingsSectionViewModel();
        Assert.Equal(
            new[]
            {
                nameof(AppearanceSettingsSectionViewModel.SelectedDecorator), nameof(AppearanceSettingsSectionViewModel.EnableTelemetryCorona),
                nameof(AppearanceSettingsSectionViewModel.SpinnerIntensity), nameof(AppearanceSettingsSectionViewModel.FontFamily)
            },
            appearance.PropertyItems.Select(p => p.PropertyName));

        var pipeline = new PipelineSettingsSectionViewModel();
        Assert.NotEmpty(pipeline.PropertyItems);
        Assert.Contains(pipeline.PropertyItems, p => p.PropertyName == nameof(PipelineSettingsSectionViewModel.SynthesisMode));
        Assert.Contains(pipeline.PropertyItems, p => p.PropertyName == nameof(PipelineSettingsSectionViewModel.CollapseSeverity));

        var audio = new AudioSettingsSectionViewModel();
        Assert.NotEmpty(audio.PropertyItems);
        Assert.Contains(audio.PropertyItems, p => p.PropertyName == nameof(AudioSettingsSectionViewModel.SelectedNarrator));
        Assert.Contains(audio.PropertyItems, p => p.PropertyName == nameof(AudioSettingsSectionViewModel.EdgeVoiceName));
    }
}
