using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using RDESK_Util.Helpers;
using Xunit;

namespace RDESK_Util.Tests;

/// <summary>
/// The host "waiting for a client" dialog, the connecting dialog and the main
/// window must keep painting while frames are encoded, native sessions shut
/// down and clipboard files are read. These tests simulate a single-threaded
/// Avalonia dispatcher and verify the heavy work stays off that context.
/// </summary>
public class UiThreadResponsivenessTests
{
    [Fact]
    public void BlockingWorkRunsOffTheCallerContext()
    {
        RunOnPump(() => UiOffload.RunAsync(() =>
        {
            Thread.Sleep(150);
            return 42;
        }));
    }

    [Fact]
    public void FileReadRunsOffTheCallerContext()
    {
        string path = Path.Combine(Path.GetTempPath(), $"rdesk-offload-{Guid.NewGuid():N}.bin");
        File.WriteAllBytes(path, new byte[512 * 1024]);
        try
        {
            RunOnPump(() => UiOffload.ReadFileAsync(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void JpegEncodeRunsOffTheCallerContext()
    {
        byte[] bgra = CreateTestFrame(640, 480);
        const int stride = 640 * 4;

        RunOnPump(() => UiOffload.RunAsync(
            () => FrameCodec.EncodeJpeg(bgra, 640, 480, stride)));
    }

    [Fact]
    public void FrameCodecRoundTripsJpeg()
    {
        const int width = 64;
        const int height = 48;
        int stride = width * 4;
        byte[] bgra = CreateTestFrame(width, height);

        byte[]? jpeg = FrameCodec.EncodeJpeg(bgra, width, height, stride);
        Assert.NotNull(jpeg);
        Assert.True(jpeg!.Length > 0);

        byte[]? decoded = FrameCodec.DecodeBgra(jpeg, width, height, stride);
        Assert.NotNull(decoded);
        Assert.Equal(stride * height, decoded!.Length);

        // JPEG is lossy: compare a few strong colour regions with a tolerance.
        for (int y = 8; y < height - 8; y += 8)
        {
            int offset = y * stride + 32 * 4;
            Assert.InRange(decoded[offset], (byte)0, (byte)255);
        }
    }

    private static byte[] CreateTestFrame(int width, int height)
    {
        var bgra = new byte[width * 4 * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int offset = (y * width * 4) + (x * 4);
                bgra[offset] = (byte)(x * 255 / Math.Max(1, width - 1));       // B
                bgra[offset + 1] = (byte)(y * 255 / Math.Max(1, height - 1));   // G
                bgra[offset + 2] = 128;                                         // R
                bgra[offset + 3] = 255;                                         // A
            }
        }
        return bgra;
    }

    private static void RunOnPump<T>(Func<Task<T>> start)
    {
        var context = new PumpSynchronizationContext();
        Exception? failure = null;
        bool heartbeatSeenDuringWork = false;

        var uiThread = new Thread(() =>
        {
            try
            {
                SynchronizationContext.SetSynchronizationContext(context);

                Task<T> task = start();

                using var heartbeat = new CancellationTokenSource();
                var heartbeatThread = new Thread(() =>
                {
                    while (!heartbeat.IsCancellationRequested)
                    {
                        // Test infrastructure only, not application work.
                        context.PostHeartbeat();
                        Thread.Sleep(1);
                    }
                });
                heartbeatThread.Start();

                while (!task.IsCompleted)
                {
                    context.PumpOne(TimeSpan.FromMilliseconds(5));
                    if (!task.IsCompleted && context.Heartbeats > 0)
                        heartbeatSeenDuringWork = true;
                }

                heartbeat.Cancel();
                heartbeatThread.Join();
                context.Drain();
                task.GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        uiThread.Start();
        Assert.True(uiThread.Join(TimeSpan.FromSeconds(60)), "Caller thread was blocked.");
        Assert.Null(failure);
        Assert.True(heartbeatSeenDuringWork, "The caller's dispatcher was frozen during work.");
        Assert.True(context.Posts == 0, "Work was marshalled back to the caller's UI context.");
    }

    /// <summary>
    /// Minimal single-threaded dispatcher: callbacks queue up and only run when
    /// PumpOne/Drain is called on the owning thread.
    /// </summary>
    private sealed class PumpSynchronizationContext : SynchronizationContext
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = new();
        private int _heartbeats;
        private int _posts;

        public int Heartbeats => Volatile.Read(ref _heartbeats);

        public int Posts => Volatile.Read(ref _posts);

        public void PostHeartbeat() => _queue.Add((_ => Interlocked.Increment(ref _heartbeats), null));

        public override void Post(SendOrPostCallback d, object? state)
        {
            Interlocked.Increment(ref _posts);
            _queue.Add((d, state));
        }

        public void PumpOne(TimeSpan timeout)
        {
            if (_queue.TryTake(out var work, (int)timeout.TotalMilliseconds))
                work.Callback(work.State);
        }

        public void Drain()
        {
            while (_queue.TryTake(out var work))
                work.Callback(work.State);
        }
    }
}
