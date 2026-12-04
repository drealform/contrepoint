using WonderBuild.Presentation.Staging.Services;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Tests.Services;

public sealed class IpcPayloadMapperTests
{
    [Fact]
    public void ToLocatePayload_MapsPropertiesAccurately_AndUnwrapsTheScopedIdOfAnItemState()
    {
        var sessionToken = Guid.NewGuid();
        var vertex = new MutationVertex { Id = "mut-vertex-123", Action = MutationAction.ReplaceSymbol };
        var itemState = new MutationItemState
        {
            Id = new ScopedMutationId("alt-scope-1", "mut-domain-456"),
            FilePath = "src/Domain/Order.cs",
            Action = MutationAction.InsertBefore,
            TargetSymbol = "SubmitOrder",
            Anchor = "void Submit()"
        };

        var fromVertex = IpcPayloadMapper.ToLocatePayload(
            vertex,
            filePath: "src/Services/AuthService.cs",
            action: MutationAction.ReplaceSymbol,
            anchor: "bool ValidateUser()",
            expectedReplacement: "bool ValidateUser() => true;",
            armSessionToken: sessionToken);
        var fromItemState = IpcPayloadMapper.ToLocatePayload(
            itemState,
            filePath: "src/Domain/Order.cs",
            action: MutationAction.InsertBefore,
            anchor: "void Submit()",
            expectedReplacement: "// new logic",
            armSessionToken: sessionToken);

        Assert.NotNull(fromVertex);
        Assert.Equal("mut-vertex-123", fromVertex.MutationId);
        Assert.Equal("src/Services/AuthService.cs", fromVertex.FilePath);
        Assert.Equal(MutationAction.ReplaceSymbol, fromVertex.Action);
        Assert.Equal("bool ValidateUser()", fromVertex.Anchor);
        Assert.Equal("bool ValidateUser() => true;", fromVertex.ExpectedReplacement);
        Assert.Equal(sessionToken, fromVertex.ArmSessionToken);

        Assert.NotNull(fromItemState);
        Assert.Equal("mut-domain-456", fromItemState.MutationId); // scoped id unwrapped to the domain id
        Assert.Equal("src/Domain/Order.cs", fromItemState.FilePath);
        Assert.Equal(MutationAction.InsertBefore, fromItemState.Action);
        Assert.Equal("void Submit()", fromItemState.Anchor);
        Assert.Equal("// new logic", fromItemState.ExpectedReplacement);
        Assert.Equal(sessionToken, fromItemState.ArmSessionToken);
    }
}
