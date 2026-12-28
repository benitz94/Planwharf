using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

public sealed class BackgroundFailureTests
{
    // The window has no console: an error of the automatic work was written where nobody could read it (28 December 2026).
    [Fact]
    public void An_error_of_the_background_work_is_written_to_the_diary_once_until_it_changes()
    {
        var kind = "Test " + Guid.NewGuid().ToString("N") + " failed: ";
        Assert.True(CSharpEngineConnection.BackgroundFailed(kind, new InvalidOperationException("one")));
        Assert.False(CSharpEngineConnection.BackgroundFailed(kind, new InvalidOperationException("one")));
        Assert.True(CSharpEngineConnection.BackgroundFailed(kind, new InvalidOperationException("two")));
    }
}
