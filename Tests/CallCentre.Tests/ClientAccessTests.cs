using ProjectTracker.API.Authorization;
using ProjectTracker.API.Services.CallCentre;
using Xunit;

namespace CallCentre.Tests;

public class ClientAccessTests
{
    private static CompanyScope Pmt() => new() { Tokens = new(StringComparer.OrdinalIgnoreCase) { "PMT", "PROMED" } };

    private static CallCentreViewer Agent(int id) => new(id, IsSupervisor: false, IsAdmin: false, Pmt(), null);
    private static CallCentreViewer Supervisor() => new(99, IsSupervisor: true, IsAdmin: false, Pmt(), null);
    private static CallCentreViewer Admin() => new(1, IsSupervisor: true, IsAdmin: true, CompanyScope.Everything, null);

    [Fact] public void Agent_sees_own_client() => Assert.True(ClientAccess.CanSee(Agent(5), 5, "PMT"));
    [Fact] public void Agent_cannot_see_other_agents_client() => Assert.False(ClientAccess.CanSee(Agent(5), 6, "PMT"));
    [Fact] public void Supervisor_sees_in_scope_company() => Assert.True(ClientAccess.CanSee(Supervisor(), 6, "PMT"));
    [Fact] public void Supervisor_cannot_see_out_of_scope_company() => Assert.False(ClientAccess.CanSee(Supervisor(), 6, "ACM"));
    [Fact] public void Admin_sees_everything() => Assert.True(ClientAccess.CanSee(Admin(), 6, "SBT"));
}
