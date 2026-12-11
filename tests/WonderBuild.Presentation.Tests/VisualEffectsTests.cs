using WonderBuild.Presentation.Common;
using Xunit;

namespace WonderBuild.Presentation.Tests;

public sealed class VisualEffectsTests
{
    [Theory]
    [InlineData("llvmpipe (LLVM 20.1.2, 256 bits)", true)]
    [InlineData("softpipe", true)]
    [InlineData("Google SwiftShader", true)]
    [InlineData("NVIDIA GeForce RTX 4070/PCIe/SSE2", false)]
    [InlineData("AMD Radeon Graphics (radeonsi, renoir, LLVM 20.1.2)", false)]
    [InlineData("Mesa Intel(R) UHD Graphics 620 (KBL GT2)", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsSoftwareRenderer_NamesOnlyTheRenderersWithoutAGraphicsDriver(string? adapter, bool expected)
    {
        Assert.Equal(expected, VisualEffects.IsSoftwareRenderer(adapter));
    }
}
