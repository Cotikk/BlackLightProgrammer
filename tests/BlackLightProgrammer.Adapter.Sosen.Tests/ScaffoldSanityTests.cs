using Xunit;

namespace BlackLightProgrammer.Adapter.Sosen.Tests;

public class ScaffoldSanityTests
{
    [Fact]
    public void SosenTestHost_Is32Bit()
    {
        Assert.False(Environment.Is64BitProcess);
    }
}
