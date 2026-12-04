namespace WonderBuild.Presentation.ViewModels.Settings;

public sealed record ThirdPartyLibraryInfo(
    string Name,
    string Version,
    string License,
    string Description,
    string Url);
