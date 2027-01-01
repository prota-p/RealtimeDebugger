using RealtimeDebugger.Observation.Application.Registration;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using static RealtimeDebugger.Tests.Unit.Observation.Registration.ProcessRegistrationServiceHarness;

namespace RealtimeDebugger.Tests.Unit.Observation.Registration;

/// <summary>
/// The process id a registration declares is confirmed only when it is the process the debugger found holding the connection.
/// The confirmed id is what chooses the window a `Screenshot` captures, so a false id, or an id of another machine, must never be confirmed.
/// </summary>
[Trait("Threat", "screenshot-target")]
public sealed class ConnectionPeerTests
{
    private const int HolderProcessId = ProcessId;
    private const int OtherProcessId = 9999;

    private static readonly Guid SecondClientId = Guid.Parse("c1c1c1c1-0000-4000-8000-00000000000a");

    [Fact]
    public void Confirm_ShouldReturnTheDeclaredId_OnlyWhenItIsTheHolderOfTheConnection()
    {
        Assert.Equal(HolderProcessId, new ConnectionPeer(HolderProcessId).Confirm(HolderProcessId));
        Assert.Null(new ConnectionPeer(HolderProcessId).Confirm(OtherProcessId));
        Assert.Null(new ConnectionPeer(HolderProcessId).Confirm(null));
        Assert.Null(ConnectionPeer.Unknown().Confirm(HolderProcessId));
        Assert.Null(ConnectionPeer.Unknown().Confirm(null));
    }

    /// <summary>A connection whose first declaration was false is not confirmed later either. Otherwise a peer behind a relay could find the id of the relay process by declaring one id after another.</summary>
    [Fact]
    public void Confirm_ShouldNeverConfirm_AfterAFalseDeclarationOnTheSameConnection()
    {
        var peer = new ConnectionPeer(HolderProcessId);

        Assert.Null(peer.Confirm(OtherProcessId));
        Assert.Null(peer.Confirm(HolderProcessId));
    }

    /// <summary>A confirmed connection confirms only the same id again.</summary>
    [Fact]
    public void Confirm_ShouldNotConfirmAnotherId_AfterAConfirmation()
    {
        var peer = new ConnectionPeer(HolderProcessId);

        Assert.Equal(HolderProcessId, peer.Confirm(HolderProcessId));
        Assert.Null(peer.Confirm(OtherProcessId));
        Assert.Equal(HolderProcessId, peer.Confirm(HolderProcessId));
    }

    /// <summary>A registered run keeps the declared id for display, and holds the confirmed id only when the connection confirms it.</summary>
    [Fact]
    public void RegisterProcess_ShouldKeepTheConfirmedId_OnlyWhenTheConnectionConfirmsTheDeclaration()
    {
        var confirmed = RegisterProcess(CreateService(new ProcessRepository()), peer: new ConnectionPeer(HolderProcessId));
        var falseId = RegisterProcess(CreateService(new ProcessRepository()), peer: new ConnectionPeer(OtherProcessId));
        var unknownPeer = RegisterProcess(CreateService(new ProcessRepository()));

        Assert.Equal((ProcessId, ProcessId), (confirmed.ProcessId, confirmed.ConfirmedProcessId));
        Assert.Equal((ProcessId, null), (falseId.ProcessId, falseId.ConfirmedProcessId));
        Assert.Equal((ProcessId, null), (unknownPeer.ProcessId, unknownPeer.ConfirmedProcessId));
    }

    /// <summary>A reconnection is another connection, so what was confirmed for the old one does not carry over: it is decided again in both directions.</summary>
    [Fact]
    public void Reconnect_ShouldDecideAgain_ForTheNewConnection()
    {
        var service = CreateService(new ProcessRepository());
        var process = RegisterProcess(service, peer: new ConnectionPeer(HolderProcessId));
        Assert.Equal(ProcessId, process.ConfirmedProcessId);

        Assert.Same(process, RegisterProcess(service, SecondClientId, new ConnectionPeer(OtherProcessId)));
        Assert.Null(process.ConfirmedProcessId);

        Assert.Same(process, RegisterProcess(service, ClientId, new ConnectionPeer(HolderProcessId)));
        Assert.Equal(ProcessId, process.ConfirmedProcessId);
    }
}
