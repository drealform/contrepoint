using WonderBuild.Core.Attributes;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.Staging.ViewModels.Graph;

[GenViewModel]
public abstract partial class StagingVertexBase : ViewModelBase, IStagingVertex
{
    public abstract string DisplayTitle { get; }

    [GenProp]
    private bool _isRead;

    // Centralized typography sourced directly from the settings singleton
    public virtual string DescriptionFontFamily
    {
        get
        {
            var family = UserSettingsManager.Instance.Current.GraphDescriptionFontFamily;
            return !string.IsNullOrWhiteSpace(family) ? family : "Segoe UI";
        }
    }
}
