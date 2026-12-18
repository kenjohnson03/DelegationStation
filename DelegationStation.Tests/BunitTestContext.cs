using DelegationStation.Interfaces;
using DelegationStation.Tests;
using Microsoft.Extensions.DependencyInjection;

public abstract class BunitTestContext : BunitContext
{
    protected BunitTestContext()
    {
        Services.AddSingleton<IUserMembershipService>(new TestMembershipService());
    }

    [TestCleanup]
    public void TearDown() => Dispose();
}