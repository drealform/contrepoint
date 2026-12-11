using WonderBuild.Core.Attributes;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.Staging.ViewModels.Graph;

[GenViewModel]
public abstract partial class StagingVertexBase : ViewModelBase, IStagingVertex
{
    public abstract string DisplayTitle { get; }

    [GenProp]
    private bool _isRead;
}
