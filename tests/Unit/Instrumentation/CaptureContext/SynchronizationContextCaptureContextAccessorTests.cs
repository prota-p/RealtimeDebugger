using RealtimeDebugger.Instrumentation.Infrastructure.Execution;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.CaptureContext;

public sealed class SynchronizationContextCaptureContextAccessorTests
{
    [Fact]
    public void CaptureCurrent_ShouldReturnNone_WhenNoSynchronizationContext()
    {
        var accessor = new SynchronizationContextCaptureContextAccessor();
        var original = SynchronizationContext.Current;
        try
        {
            SynchronizationContext.SetSynchronizationContext(null);

            var token = accessor.CaptureCurrent();

            Assert.False(token.HasContext);
            Assert.Null(token.Handle);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(original);
        }
    }

    [Fact]
    public void CaptureCurrent_ShouldWrapAmbientSynchronizationContext()
    {
        var accessor = new SynchronizationContextCaptureContextAccessor();
        var original = SynchronizationContext.Current;
        var context = new SynchronizationContext();
        try
        {
            SynchronizationContext.SetSynchronizationContext(context);

            var token = accessor.CaptureCurrent();

            Assert.True(token.HasContext);
            Assert.Same(context, token.Handle);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(original);
        }
    }
}
