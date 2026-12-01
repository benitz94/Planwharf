using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;

namespace Planwharf.Engine;

// Port of engine/atomic-rename.cjs and server.cjs replaceNotebook.
// Windows refuses a rename while another process (an antivirus scan, an indexer, a reader
// in this app) briefly holds the target open. Retry for about a second before failing.
public static class AtomicRename
{
    // EPERM, EBUSY and EACCES in Node: access denied, sharing violation, lock violation.
    const int AccessDenied = 5, SharingViolation = 32, LockViolation = 33;

    static readonly ConcurrentDictionary<string, SemaphoreSlim> TargetQueues = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    public static bool IsRetryable(Exception error) => error switch
    {
        UnauthorizedAccessException => true,
        FileNotFoundException or DirectoryNotFoundException => false,
        IOException io => (io.HResult & 0xFFFF) is AccessDenied or SharingViolation or LockViolation,
        _ => false
    };

    // Returns the attempt that succeeded. On a final failure the source file is removed and the error rethrown.
    public static int RenameWithRetry(string from, string to, int attempts = 12, Action<string, string>? rename = null)
    {
        rename ??= (source, target) => File.Move(source, target, overwrite: true);
        for (var attempt = 1; ; attempt++)
        {
            try { rename(from, to); return attempt; }
            catch (Exception error) when (!IsRetryable(error) || attempt >= attempts)
            {
                try { File.Delete(from); } catch { /* the source may already be gone */ }
                throw;
            }
            catch (Exception)
            {
                Thread.Sleep(Math.Min(200, 10 * (1 << (attempt - 1))));
            }
        }
    }

    // One notebook is replaced at a time per target path. Retries up to 20 times on transient
    // lock errors, then falls back to copying bytes over the target if rename remains blocked.
    public static async Task ReplaceNotebookAsync(
        string from,
        string to,
        int attempts = 20,
        Func<string, string, Task>? rename = null,
        Func<string, string, Task>? copy = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        if (attempts < 1) throw new ArgumentOutOfRangeException(nameof(attempts));

        rename ??= static (source, target) =>
        {
            File.Move(source, target, overwrite: true);
            return Task.CompletedTask;
        };
        copy ??= static (source, target) =>
        {
            File.Copy(source, target, overwrite: true);
            return Task.CompletedTask;
        };

        var key = Path.GetFullPath(to);
        var queue = TargetQueues.GetOrAdd(key, static _ => new SemaphoreSlim(1, 1));
        await queue.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await ReplaceNotebookOnceAsync(from, to, attempts, rename, copy, ct).ConfigureAwait(false);
        }
        finally
        {
            queue.Release();
        }
    }

    static async Task ReplaceNotebookOnceAsync(
        string from,
        string to,
        int attempts,
        Func<string, string, Task> rename,
        Func<string, string, Task> copy,
        CancellationToken ct)
    {
        Exception? last = null;
        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await rename(from, to).ConfigureAwait(false);
                return;
            }
            catch (Exception error) when (IsRetryable(error))
            {
                last = error;
                await Task.Delay(Math.Min(250, 25 * attempt), ct).ConfigureAwait(false);
            }
        }

        // A scanner can block the replace and still allow the bytes to be written over the file.
        try
        {
            await copy(from, to).ConfigureAwait(false);
        }
        catch
        {
            if (last is not null) ExceptionDispatchInfo.Capture(last).Throw();
            throw;
        }
    }
}
