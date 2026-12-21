using System;
using System.IO;
using System.Threading.Tasks;

namespace RDESK_Util.Helpers;

/// <summary>
/// Single place where UI handlers send blocking work to a worker thread.
///
/// Keeping these wrappers centralised makes the intent explicit at each call
/// site and lets the regression tests simulate a frozen dispatcher: no work
/// may run on the caller's SynchronizationContext.
/// </summary>
internal static class UiOffload
{
    internal static Task<T> RunAsync<T>(Func<T> work) => Task.Run(work);

    internal static Task RunAsync(Action work) => Task.Run(work);

    /// <summary>Clipboard content can be up to 64 MiB; never read it on the UI thread.</summary>
    internal static Task<byte[]> ReadFileAsync(string path) =>
        Task.Run(() => File.ReadAllBytes(path));

    internal static Task WriteFileAsync(string path, byte[] content) =>
        Task.Run(() => File.WriteAllBytes(path, content));
}
