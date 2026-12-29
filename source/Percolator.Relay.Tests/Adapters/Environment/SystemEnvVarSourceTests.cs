using Percolator.Relay.Adapters.Environment;

namespace Percolator.Relay.Tests.Adapters.Environment;

[TestFixture]
public class SystemEnvVarSourceTests
{
    private readonly SystemEnvVarSource _source = new();

    [Test]
    public void Get_WhenVariableUnset_ReturnsAbsent()
    {
        var result = _source.Get($"PERCOLATOR_TEST_ABSENT_{Guid.NewGuid():N}");

        result.Should().BeOfType<EnvVarAbsent>();
    }

    [Test]
    public void Get_WhenVariableSet_ReturnsPresentWithRawValue()
    {
        var name = $"PERCOLATOR_TEST_PRESENT_{Guid.NewGuid():N}";
        global::System.Environment.SetEnvironmentVariable(name, " raw value ");
        try
        {
            var result = _source.Get(name);

            result.Should().Be(new EnvVarPresent(" raw value "));
        }
        finally
        {
            global::System.Environment.SetEnvironmentVariable(name, null);
        }
    }
}
