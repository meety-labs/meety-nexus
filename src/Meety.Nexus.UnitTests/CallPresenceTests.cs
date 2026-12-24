using Meety.Nexus.Server.Calls;

namespace Meety.Nexus.UnitTests;

public sealed class CallPresenceTests
{
    private static readonly DateTimeOffset Ready = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly CallOptions Times = new() { JoinAllowanceSeconds = 120, AbsenceSeconds = 60 };
    private static readonly PartyPresence Here = new(true, null);

    [Fact]
    public void OnlyOneComes_TheOtherHasTheAllowance_FromReady()
    {
        Assert.False(Observe(PartyPresence.NotYet, PartyPresence.NotYet, true, false, 119).Absent);
        (PartyPresence caller, PartyPresence recipient, bool absent) = Observe(PartyPresence.NotYet, PartyPresence.NotYet, true, false, 120);
        Assert.Equal((Here, PartyPresence.NotYet, true), (caller, recipient, absent));
        Assert.Equal(Ready.AddSeconds(120), CallPresence.NextDecision(Here, PartyPresence.NotYet, Ready, Times));
    }

    [Fact]
    public void NobodyComes_IsMeetysToEnd()
    {
        Assert.False(Observe(PartyPresence.NotYet, PartyPresence.NotYet, false, false, 600).Absent);
        Assert.Null(CallPresence.NextDecision(PartyPresence.NotYet, PartyPresence.NotYet, Ready, Times));
    }

    [Fact]
    public void Absence_CountsFromWhenItWasSeen_AndEndsWhenTheOtherIsThere()
    {
        (PartyPresence caller, PartyPresence recipient, bool absent) = Observe(Here, Here, true, false, 300);
        Assert.Equal((Here, new PartyPresence(true, Ready.AddSeconds(300)), false), (caller, recipient, absent));
        Assert.Equal(Ready.AddSeconds(360), CallPresence.NextDecision(caller, recipient, Ready, Times));
        Assert.False(Observe(caller, recipient, true, false, 359).Absent);
        Assert.True(Observe(caller, recipient, true, false, 360).Absent);
    }

    [Fact]
    public void ComingBack_CancelsTheAbsence()
    {
        PartyPresence away = new(true, Ready.AddSeconds(300));
        (_, PartyPresence recipient, bool absent) = Observe(Here, away, true, true, 330);
        Assert.Equal((Here, false), (recipient, absent));
        Assert.Null(CallPresence.NextDecision(Here, recipient, Ready, Times));
    }

    [Fact]
    public void BothGone_IsMeetysToEnd_ByItsDepartureGrace()
    {
        (PartyPresence caller, PartyPresence recipient, bool absent) = Observe(Here, Here, false, false, 300);
        Assert.False(absent);
        Assert.False(Observe(caller, recipient, false, false, 1000).Absent);
        Assert.Null(CallPresence.NextDecision(caller, recipient, Ready, Times));
    }

    [Fact]
    public void ALaterReading_KeepsTheFirstMomentOfAbsence()
    {
        PartyPresence away = new(true, Ready.AddSeconds(300));
        Assert.Equal(away, Observe(Here, away, true, false, 320).Recipient);
    }

    private static (PartyPresence Caller, PartyPresence Recipient, bool Absent) Observe(
        PartyPresence caller, PartyPresence recipient, bool callerHere, bool recipientHere, int seconds) =>
        CallPresence.Observe(caller, recipient, callerHere, recipientHere, Ready, Ready.AddSeconds(seconds), Times);
}
