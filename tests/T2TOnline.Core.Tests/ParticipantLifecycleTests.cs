using T2TOnline.Core.Session;

namespace T2TOnline.Core.Tests;

public sealed class ParticipantLifecycleTests
{
    [Fact]
    public void LobbyStartConfirmsInitialAssignmentButNeverReconnect()
    {
        var participant = new ParticipantLifecycle();
        participant.Connected();
        participant.LobbyAssigned();
        Assert.False(participant.InputAllowed);
        participant.Observe(true, false, true);
        Assert.True(participant.InputAllowed);
        participant.Disconnected();
        participant.Connected();
        participant.LobbyAssigned();
        participant.Observe(true, false, true);
        Assert.False(participant.InputAllowed);
    }
    [Fact]
    public void ClosingAssignmentWithoutJoiningKeepsInputDisabled()
    {
        var participant = new ParticipantLifecycle();
        participant.Connected();
        participant.Observe(true, true, false);
        participant.Observe(true, false, false);
        Assert.Equal(ParticipationState.Unassigned, participant.State);
        Assert.False(participant.InputAllowed);
    }

    [Fact]
    public void ExistingGamePlayerCannotBypassConfirmationAfterReconnect()
    {
        var participant = new ParticipantLifecycle();
        participant.Connected();
        participant.Observe(true, false, true);
        Assert.False(participant.InputAllowed);
        participant.Observe(false, true, true);
        Assert.False(participant.InputAllowed);
    }

    [Fact]
    public void ReconnectRequiresRestorationAndAssignment()
    {
        var participant = new ParticipantLifecycle();
        participant.Connected();
        participant.Observe(false, true, true);
        Assert.False(participant.InputAllowed);
        participant.Observe(true, false, false);
        Assert.Equal(ParticipationState.Unassigned, participant.State);
        participant.Observe(true, true, false);
        Assert.True(participant.InputAllowed);
        participant.Observe(true, false, true);
        Assert.Equal(ParticipationState.Active, participant.State);
        participant.Disconnected();
        Assert.False(participant.InputAllowed);
        participant.Connected();
        participant.Observe(true, false, true);
        Assert.Equal(ParticipationState.Unassigned, participant.State);
        Assert.Equal(2u, participant.Generation);
    }

    [Fact]
    public void ScreenTransitionSuspendsInputWithoutLosingConfirmedSeat()
    {
        var participant = new ParticipantLifecycle();
        participant.Connected();
        participant.Observe(true, true, false);
        participant.Observe(true, false, true);
        participant.Observe(false, false, true);
        Assert.False(participant.InputAllowed);
        participant.Observe(true, false, true);
        Assert.Equal(ParticipationState.Active, participant.State);
        participant.Observe(true, false, false);
        Assert.False(participant.InputAllowed);
    }

    [Fact]
    public void DisconnectDoesNotChangeAnotherParticipantsState()
    {
        var first = new ParticipantLifecycle();
        var second = new ParticipantLifecycle();
        foreach (var participant in new[] { first, second })
        {
            participant.Connected();
            participant.Observe(true, true, false);
            participant.Observe(true, false, true);
        }

        first.Disconnected();
        first.Observe(true, true, true);
        Assert.False(first.InputAllowed);
        Assert.Equal(ParticipationState.Active, second.State);
    }
}
