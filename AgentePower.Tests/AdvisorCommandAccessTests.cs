using AgentePower.Services;
using Xunit;

namespace AgentePower.Tests;

public class AdvisorCommandAccessTests
{
    private static ConversationState MakeState(string assignedAdvisor, int? assignedAdvisorId = null) =>
        new(
            CustomerNumber: "593999000700",
            BotActive: false,
            Priority: "high",
            Stage: "quote_requested",
            Name: "Cliente Demo",
            InternalNotes: null,
            HandoffReason: null,
            LastNotifiedAt: null,
            AssignedAdvisor: assignedAdvisor,
            AssignedAdvisorId: assignedAdvisorId);

    [Fact(DisplayName = "CU-006-EE-1-CMD-1: Supervisor siempre accede a proformas asignadas, de otros asesores o sin asignar")]
    public void CanAccessContactQuotation_SupervisorAlwaysAllowed()
    {
        var supervisor = new AdvisorProfile("593999000200", "Supervisora Demo", "supervisor", 50.0, true);
        Assert.True(AdvisorCommandService.CanAccessContactQuotation(supervisor, isSupervisor: true, MakeState("")));
        Assert.True(AdvisorCommandService.CanAccessContactQuotation(supervisor, isSupervisor: true, MakeState("Asesor Uno", 10)));
        Assert.True(AdvisorCommandService.CanAccessContactQuotation(supervisor, isSupervisor: true, MakeState("Asesor Dos", 20)));
    }

    [Fact(DisplayName = "CU-006-EE-1-CMD-2: Reasignacion A -> B revoca acceso por comando WhatsApp a A y habilita a B")]
    public void CanAccessContactQuotation_ReassignmentRevokesPreviousAdvisor()
    {
        var advisorA = new AdvisorProfile("593999000301", "Asesor Uno", "advisor", 20.0, true);
        var advisorB = new AdvisorProfile("593999000302", "Asesor Dos", "advisor", 20.0, true);

        // Asignado originalmente a A
        var stateA = MakeState("Asesor Uno", 10);
        Assert.True(AdvisorCommandService.CanAccessContactQuotation(advisorA, isSupervisor: false, stateA));
        Assert.False(AdvisorCommandService.CanAccessContactQuotation(advisorB, isSupervisor: false, stateA));

        // Reasignado a B -> A pierde acceso aunque la proforma histórica tuviera su nombre
        var stateB = MakeState("Asesor Dos", 20);
        Assert.False(AdvisorCommandService.CanAccessContactQuotation(advisorA, isSupervisor: false, stateB));
        Assert.True(AdvisorCommandService.CanAccessContactQuotation(advisorB, isSupervisor: false, stateB));
    }

    [Fact(DisplayName = "CU-006-EE-1-CMD-3: Cliente sin asignar queda bloqueado para asesores comerciales")]
    public void CanAccessContactQuotation_UnassignedBlockedForAdvisors()
    {
        var advisor = new AdvisorProfile("593999000301", "Asesor Uno", "advisor", 20.0, true);
        Assert.False(AdvisorCommandService.CanAccessContactQuotation(advisor, isSupervisor: false, MakeState("", null)));
    }
}
