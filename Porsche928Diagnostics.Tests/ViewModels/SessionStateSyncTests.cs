using FluentAssertions;
using NSubstitute;
using Porsche928Diagnostics.Modules;
using Porsche928Diagnostics.Protocol;
using Porsche928Diagnostics.ViewModels;

namespace Porsche928Diagnostics.Tests.ViewModels;

/// <summary>
/// The bus carries one session, so at most one tab may show "session active".
/// Tab ViewModels must track the session state instead of latching it at
/// connect time — initialising another tab (or losing the session) has to
/// clear the previous tab's indicator.
/// </summary>
public class SessionStateSyncTests
{
    private readonly IDiagnosticSession _session = Substitute.For<IDiagnosticSession>();

    private void RaiseStateChanged()
        => _session.SessionStateChanged += Raise.Event();

    [Fact]
    public void TabViewModel_TracksOwnSession()
    {
        var vm = new LhViewModel(new LhModule(_session), _session);

        _session.IsConnected.Returns(true);
        _session.EcuAddress.Returns((byte)0x11);
        RaiseStateChanged();

        vm.IsSessionActive.Should().BeTrue();
    }

    [Fact]
    public void TabViewModel_ClearedWhenAnotherEcuTakesTheBus()
    {
        var vm = new LhViewModel(new LhModule(_session), _session);
        _session.IsConnected.Returns(true);
        _session.EcuAddress.Returns((byte)0x11);
        RaiseStateChanged();
        vm.IsSessionActive.Should().BeTrue();

        _session.EcuAddress.Returns((byte)0x12); // EZK tab initialised
        RaiseStateChanged();

        vm.IsSessionActive.Should().BeFalse();
    }

    [Fact]
    public void TabViewModel_ClearedWhenSessionDrops()
    {
        var vm = new PsdViewModel(new PsdModule(_session), _session);
        _session.IsConnected.Returns(true);
        _session.EcuAddress.Returns((byte)0x28);
        RaiseStateChanged();
        vm.IsSessionActive.Should().BeTrue();

        _session.IsConnected.Returns(false); // keepalive died / disconnected
        RaiseStateChanged();

        vm.IsSessionActive.Should().BeFalse();
    }
}
