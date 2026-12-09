using Xunit;

namespace BlackLightProgrammer.Core.Tests;

public class ScaffoldSanityTests
{
    [Fact]
    public void HostProcess_Is64Bit()
    {
        Assert.True(Environment.Is64BitProcess);
    }
}
