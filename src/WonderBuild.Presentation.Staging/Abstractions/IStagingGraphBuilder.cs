using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Abstractions;

public interface IStagingGraphBuilder
{
    (StagingGraph Graph, List<MutationVertex> Mutations) BuildGraph(
        ChangeSet plan,
        IMutationGraphActionHandler actionHandler);
}