using NSubstitute;
using Porsche928Diagnostics.Protocol;

namespace Porsche928Diagnostics.Tests.Modules;

/// <summary>Shared helpers for module tests: a mocked KWP-71 session.</summary>
public abstract class ModuleTestBase
{
    protected readonly IDiagnosticSession Session;

    protected ModuleTestBase()
    {
        Session = Substitute.For<IDiagnosticSession>();
        Session.IsConnected.Returns(true);
        Session.IsPortOpen.Returns(true);
    }

    /// <summary>Makes the session answer a given request title with one response block.</summary>
    protected void OnRequest(byte requestTitle, byte responseTitle, byte[] responseData)
    {
        Session.RequestAsync(requestTitle, Arg.Any<byte[]>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Kwp71Block>>(
                [new Kwp71Block(1, responseTitle, responseData)]));
    }

    /// <summary>Makes the session answer a given request title with a bare acknowledge (no data).</summary>
    protected void OnRequestAckOnly(byte requestTitle)
    {
        Session.RequestAsync(requestTitle, Arg.Any<byte[]>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Kwp71Block>>([]));
    }

    /// <summary>
    /// An IProgress that invokes synchronously on the calling thread —
    /// Progress&lt;T&gt; posts to the thread pool in tests, which races with
    /// assertions.
    /// </summary>
    protected sealed class ImmediateProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
