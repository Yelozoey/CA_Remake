#if UNITY_EDITOR || DEBUG
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;

namespace AuthorityFishNet
{
    // Fixed memory budget. A frame belongs to exactly one queue at a time:
    // free -> GPU (ordered) -> encoder -> free. Never wait on the render thread during play.
    internal sealed class BloodstrikeFrameRecorder : IDisposable
    {
        private const int Capacity = 5;
        private const int Frequency = 30;
        private const int Quality = 92;
        private const GraphicsFormat Format = GraphicsFormat.R8G8B8A8_UNorm;
        private sealed class Frame
        {
            internal byte[] Pixels;
            internal double Captured;
            internal int UnityFrame;
            internal AsyncGPUReadbackRequest Request;
        }

        private readonly int width, height;
        private readonly string directory;
        private readonly bool flipRows;
        private readonly ConcurrentQueue<Frame> free = new();
        private readonly Queue<Frame> pending = new(Capacity);
        private readonly BlockingCollection<Frame> encoding = new(Capacity);
        private readonly RenderTexture surface;
        private readonly Thread encoder;
        private volatile Exception failure;
        private bool closed;
        private double nextAt;
        private int count, missed, backlog, peak;
        private long copyTime;
        private int copied;

        internal BloodstrikeFrameRecorder(string path)
        {
            directory = path;
            flipRows = SystemInfo.graphicsUVStartsAtTop;
            width = Screen.width;
            height = Screen.height;
            if (width <= 0 || height <= 0 || (long)width * height > 3840L * 2160)
                throw new InvalidOperationException("Unsupported recording size.");
            for (int i = 0; i < Capacity; i++) free.Enqueue(new Frame { Pixels = new byte[width * height * 4] });
            surface = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default);
            if (!surface.Create())
            {
                UnityEngine.Object.Destroy(surface);
                throw new InvalidOperationException("Failed to allocate recording surface.");
            }
            encoder = new Thread(Encode) { Name = "Bloodstrike JPEG", IsBackground = true };
            encoder.Start();
        }

        internal void Capture(double now)
        {
            if (failure != null) throw new IOException("Recorder worker failed.", failure);
            if (Screen.width != width || Screen.height != height)
                throw new InvalidOperationException("Do not resize the player while recording.");
            Drain(false);
            if (now < nextAt) return;
            if (nextAt == 0) nextAt = now;
            int skipped = (int)((now - nextAt) * Frequency);
            nextAt += (skipped + 1.0) / Frequency;
            missed += skipped;
            if (!free.TryDequeue(out var frame))
            {
                backlog++;
                return;
            }
            frame.Captured = now;
            frame.UnityFrame = Time.frameCount;
            ScreenCapture.CaptureScreenshotIntoRenderTexture(surface);
            frame.Request = AsyncGPUReadback.Request(surface, 0, Format);
            pending.Enqueue(frame);
            peak = Math.Max(peak, Capacity - free.Count);
        }

        private void Drain(bool final)
        {
            while (pending.Count > 0)
            {
                var frame = pending.Peek();
                if (final && !frame.Request.done) frame.Request.WaitForCompletion();
                if (!frame.Request.done) break;
                pending.Dequeue();
                if (frame.Request.hasError) throw new IOException("GPU readback failed.");
                long stamp = Stopwatch.GetTimestamp();
                frame.Request.GetData<byte>().CopyTo(frame.Pixels);
                copyTime += Stopwatch.GetTimestamp() - stamp;
                copied++;
                if (!encoding.TryAdd(frame)) throw new InvalidOperationException("Frame ownership mismatch.");
            }
        }

        // The Unity 6 EncodeArrayToJPG binding is thread-safe. No Unity objects leave the main thread.
        private void Encode()
        {
            try
            {
                using var log = new StreamWriter(Path.Combine(directory, "timing.txt"));
                using var index = new StreamWriter(Path.Combine(directory, "frame-index.csv"));
                index.WriteLine("image,unityFrame,elapsedMs");
                int stride = width * 4;
                var row = flipRows ? new byte[stride] : null;
                foreach (var frame in encoding.GetConsumingEnumerable())
                {
                    // D3D readback starts at the top, while Unity's JPEG encoder expects bottom first.
                    if (flipRows)
                    {
                        var data = frame.Pixels;
                        for (int y = 0, z = height - 1; y < z; y++, z--)
                        {
                            Buffer.BlockCopy(data, y * stride, row, 0, stride);
                            Buffer.BlockCopy(data, z * stride, data, y * stride, stride);
                            Buffer.BlockCopy(row, 0, data, z * stride, stride);
                        }
                    }
                    var jpg = ImageConversion.EncodeArrayToJPG(frame.Pixels, Format, (uint)width, (uint)height, 0, Quality);
                    if (jpg == null || jpg.Length == 0) throw new IOException("Empty JPEG.");
                    File.WriteAllBytes(Path.Combine(directory, $"{count:D4}.jpg"), jpg);
                    log.WriteLine(frame.Captured.ToString("F6", CultureInfo.InvariantCulture));
                    index.WriteLine(FormattableString.Invariant($"{count},{frame.UnityFrame},{frame.Captured * 1000:F3}"));
                    count++;
                    free.Enqueue(frame);
                }
            }
            catch (Exception error) { failure = error; }
        }

        public void Dispose()
        {
            if (closed) return;
            closed = true;
            try { Drain(true); }
            finally
            {
                encoding.CompleteAdding();
                surface.Release();
                UnityEngine.Object.Destroy(surface);
                if (!encoder.Join(5000)) throw new TimeoutException("Recorder failed to drain.");
                encoding.Dispose();
            }
            if (failure != null) throw new IOException("Recorder worker failed.", failure);
            if (count == 0 || copied != count) throw new InvalidOperationException("Incomplete recording.");
            double copyUs = 1e6 * copyTime / Stopwatch.Frequency / count;
            Debug.Log($"[CA Capture] frames={count} targetHz={Frequency} missed={missed} backpressure={backlog} peak={peak}/{Capacity} copyMeanUs={copyUs:F1}");
        }
    }
}
#endif
