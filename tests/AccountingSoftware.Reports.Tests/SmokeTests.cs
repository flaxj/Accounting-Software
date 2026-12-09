namespace AccountingSoftware.Reports.Tests;

public class SmokeTests
{
    [Fact]
    public void ModuleAssemblyLoads() => Assert.NotNull(typeof(AccountingSoftware.Core.Book));
}
