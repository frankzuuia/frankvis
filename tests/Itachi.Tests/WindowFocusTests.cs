using Itachi.Hands;

namespace Itachi.Tests;

public class WindowFocusTests
{
    [Fact]
    public async Task Missing_window_is_never_confirmed()
    {
        Assert.False(await Desk.Focus(0));
    }

    [Fact]
    public async Task Cancellation_precedes_any_window_operation()
    {
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Desk.Focus(0, new CancellationToken(true)));
    }
}
