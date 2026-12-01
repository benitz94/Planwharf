using Planwharf.Engine;
using Xunit;

namespace Planwharf.Engine.Tests;

// Port of the rename cases in engine/autonomy-crew.test.cjs.
public class AtomicRenameTests
{
    [Fact]
    public void A_locked_rename_is_retried_other_errors_are_not()
    {
        var calls = 0;
        void Busy(string from, string to) { calls++; if (calls < 3) throw new IOException("locked", unchecked((int)0x80070020)); }
        Assert.Equal(3, AtomicRename.RenameWithRetry("a", "b", rename: Busy));
        var gone = Assert.Throws<FileNotFoundException>(() => AtomicRename.RenameWithRetry("a", "b", rename: (_, _) => throw new FileNotFoundException("gone")));
        Assert.Equal("gone", gone.Message);
    }

    [Fact]
    public void A_real_rename_replaces_the_target_and_a_final_failure_removes_the_source()
    {
        var dir = Directory.CreateTempSubdirectory("pw-engine-rename-");
        try
        {
            var from = Path.Combine(dir.FullName, "next.tmp");
            var to = Path.Combine(dir.FullName, "plan.json");
            File.WriteAllText(to, "old");
            File.WriteAllText(from, "new");
            Assert.Equal(1, AtomicRename.RenameWithRetry(from, to));
            Assert.Equal("new", File.ReadAllText(to));
            Assert.False(File.Exists(from));

            File.WriteAllText(from, "again");
            Assert.Throws<UnauthorizedAccessException>(() => AtomicRename.RenameWithRetry(from, to, attempts: 2, rename: (_, _) => throw new UnauthorizedAccessException("held")));
            Assert.False(File.Exists(from), "the temporary file is not left behind");
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task ReplaceNotebookAsync_serializes_same_target_and_falls_back_to_copy_after_retries()
    {
        var dir = Directory.CreateTempSubdirectory("pw-engine-replace-");
        try
        {
            var target = Path.Combine(dir.FullName, "plan.json");
            var active = 0;
            var maxActive = 0;
            var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            var first = AtomicRename.ReplaceNotebookAsync("a.tmp", target, rename: async (_, _) =>
            {
                var current = Interlocked.Increment(ref active);
                maxActive = Math.Max(maxActive, current);
                firstEntered.TrySetResult();
                await releaseFirst.Task;
                Interlocked.Decrement(ref active);
            });

            await firstEntered.Task;
            var secondStarted = false;
            var second = AtomicRename.ReplaceNotebookAsync("b.tmp", target, rename: (_, _) =>
            {
                secondStarted = true;
                var current = Interlocked.Increment(ref active);
                maxActive = Math.Max(maxActive, current);
                Interlocked.Decrement(ref active);
                return Task.CompletedTask;
            });

            await Task.Delay(25);
            Assert.False(secondStarted);
            releaseFirst.SetResult();
            await Task.WhenAll(first, second);
            Assert.True(secondStarted);
            Assert.Equal(1, maxActive);

            // Retryable errors exhaust 20 attempts then fall back to copy.
            var renameCalls = 0;
            var copyCalls = 0;
            var from = Path.Combine(dir.FullName, "src.tmp");
            File.WriteAllText(from, "copied-content");
            await AtomicRename.ReplaceNotebookAsync(
                from,
                target,
                attempts: 20,
                rename: (_, _) =>
                {
                    renameCalls++;
                    throw new IOException("locked", unchecked((int)0x80070020));
                },
                copy: (s, t) =>
                {
                    copyCalls++;
                    File.Copy(s, t, overwrite: true);
                    return Task.CompletedTask;
                });

            Assert.Equal(20, renameCalls);
            Assert.Equal(1, copyCalls);
            Assert.Equal("copied-content", File.ReadAllText(target));

            // If copy also fails, the original rename error is rethrown.
            var rethrown = await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                AtomicRename.ReplaceNotebookAsync(
                    from,
                    target,
                    attempts: 2,
                    rename: (_, _) => throw new UnauthorizedAccessException("original-lock"),
                    copy: (_, _) => throw new IOException("copy-failed")));
            Assert.Equal("original-lock", rethrown.Message);

            // Non-retryable error does not retry or fall back to copy.
            var nonRetryableCopyCalls = 0;
            await Assert.ThrowsAsync<FileNotFoundException>(() =>
                AtomicRename.ReplaceNotebookAsync(
                    from,
                    target,
                    attempts: 3,
                    rename: (_, _) => throw new FileNotFoundException("missing"),
                    copy: (_, _) => { nonRetryableCopyCalls++; return Task.CompletedTask; }));
            Assert.Equal(0, nonRetryableCopyCalls);
        }
        finally { dir.Delete(true); }
    }
}
