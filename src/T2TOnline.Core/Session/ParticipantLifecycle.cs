namespace T2TOnline.Core.Session;

/// <summary>Host-owned participation; a network seat is independent of a joined game player.</summary>
public enum ParticipationState
{
    /// <summary>No live session.</summary>
    Disconnected,
    /// <summary>Waiting for the current host presentation.</summary>
    Restoring,
    /// <summary>Restored, without a game player.</summary>
    Unassigned,
    /// <summary>The host's assignment screen accepts confirmation.</summary>
    Assigning,
    /// <summary>Confirmed game participation.</summary>
    Active,
}

/// <summary>Pure lifecycle shared by the native integration and its transition tests.</summary>
public sealed class ParticipantLifecycle
{
    private ParticipationState _resume = ParticipationState.Unassigned;
    /// <summary>Current host-owned phase.</summary>
    public ParticipationState State { get; private set; } = ParticipationState.Disconnected;
    /// <summary>Incremented on each accepted connection.</summary>
    public uint Generation { get; private set; }
    /// <summary>Whether native input may be fed.</summary>
    public bool InputAllowed => State is ParticipationState.Assigning or ParticipationState.Active;

    /// <summary>A new link always starts without gameplay participation.</summary>
    public void Connected()
    {
        Generation = checked(Generation + 1);
        State = ParticipationState.Restoring;
        _resume = ParticipationState.Unassigned;
    }

    /// <summary>Revokes input immediately.</summary>
    public void Disconnected() => State = ParticipationState.Disconnected;

    /// <summary>A first connection seated by the explicit lobby Start is confirmed;
    /// reconnect generations must still confirm on the controller screen.</summary>
    public void LobbyAssigned()
    {
        if (Generation != 1 || State == ParticipationState.Disconnected) return;
        _resume = ParticipationState.Active;
        if (State != ParticipationState.Restoring) State = ParticipationState.Active;
    }

    /// <summary>Observes restoration and native controller assignment.</summary>
    public void Observe(bool restored, bool assignmentOpen, bool joined)
    {
        if (State == ParticipationState.Disconnected)
        {
            return;
        }

        if (!restored)
        {
            if (State != ParticipationState.Restoring)
            {
                _resume = State;
            }
            State = ParticipationState.Restoring;
            return;
        }

        if (State == ParticipationState.Restoring)
        {
            State = _resume;
        }

        if (assignmentOpen)
        {
            State = ParticipationState.Assigning;
        }
        else if (State == ParticipationState.Assigning)
        {
            State = joined ? ParticipationState.Active : ParticipationState.Unassigned;
        }
        else if (State == ParticipationState.Active && !joined)
        {
            State = ParticipationState.Unassigned;
        }
    }
}
