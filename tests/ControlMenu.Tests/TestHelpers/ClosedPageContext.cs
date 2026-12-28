using Bunit;
using Xunit;

namespace ControlMenu.Tests.TestHelpers;

/// <summary>
/// For tests of pages that delete a file when they are closed. <see cref="BunitContext.Dispose()"/> closes
/// them too, but does not wait for it: a page that is still at work closes later, while the test already
/// deletes the folder, and Windows refuses one of the two. xUnit calls this before the test's own Dispose.
/// </summary>
public abstract class ClosedPageContext : BunitContext, IAsyncLifetime
{
    Task IAsyncLifetime.InitializeAsync() => Task.CompletedTask;

    Task IAsyncLifetime.DisposeAsync() => DisposeComponentsAsync();
}
