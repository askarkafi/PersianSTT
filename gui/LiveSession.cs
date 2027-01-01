using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

internal sealed class SessionResult
{
    internal string Error;
    internal string Recording;
    internal bool Completed;
    internal int Gaps;
}

// Every session owns its capture client, model process and optional recording.
// UI requests never wait for the decoder. Polling the latest preview prevents
// a growing queue of UI callbacks on slower systems.
internal sealed class LiveSession
{
    readonly string pack, wavePath;
    readonly int threads;
    readonly Func<IAudioSource> createSource;
    readonly object gate = new object();
    readonly StringBuilder committed = new StringBuilder();
    string preview = "";
    volatile bool stop, pause;
    volatile string failure;
    volatile int level;
    long samples;
    volatile bool recording, started, paused;
    volatile int gaps;
    readonly BlockingCollection<byte[]> packets = new BlockingCollection<byte[]>(500);

    internal LiveSession(Func<IAudioSource> source, string model, int count, string wav)
    {
        createSource = source;
        pack = model;
        threads = count;
        wavePath = wav;
    }

    volatile bool draining;
    internal bool Draining { get { return draining; } }
    internal bool IsPaused { get { return paused; } }
    internal bool IsRunning { get { return started; } }
    internal bool IsRecording { get { return recording; } }
    internal int Level { get { return level; } }
    internal int Gaps { get { return gaps; } }
    internal TimeSpan Duration { get { return TimeSpan.FromSeconds(Interlocked.Read(ref samples) / 16000.0); } }
    internal void SetPaused(bool value) { pause = value; }
    internal void Stop() { stop = true; }

    // Only copy the new portion of the stable transcript on each UI tick.
    internal string Read(ref int offset, out string partial)
    {
        lock (gate) {
            partial = preview;
            string text = committed.ToString(offset, committed.Length - offset);
            offset = committed.Length;
            return text;
        }
    }

    void Handle(string line)
    {
        lock (gate) {
            if (line.StartsWith("P\t")) preview = line.Substring(2);
            else if (line.StartsWith("C\t")) {
                preview = "";
                if (line.Length > 2) {
                    if (committed.Length != 0 && committed[committed.Length - 1] != '\n') committed.Append(' ');
                    committed.Append(line.Substring(2));
                }
            } else if (line == "BREAK") {
                preview = "";
                if (committed.Length != 0 && committed[committed.Length - 1] != '\n') committed.AppendLine();
            } else if (line == "DONE") preview = "";
        }
    }

    void Enqueue(byte[] block)
    {
        if (!packets.TryAdd(block))
            throw new IOException("سرعت تبدیل از دریافت صدا عقب افتاد. تعداد رشته‌ها و بار سیستم را بررسی کنید.");
    }

    void Capture(Process engine, SessionResult result)
    {
        using (var source = createSource())
        using (var wav = wavePath == null ? null : new Recording(wavePath)) {
            if (wav != null) result.Recording = wavePath;
            if (stop) return;
            source.Start();
            started = true;
            recording = wav != null;
            var noPacket = Stopwatch.StartNew();
            try {
                while (!stop) {
                    if (engine.HasExited) throw new IOException("موتور تشخیص از دسترس خارج شد.");
                    if (pause) {
                        source.Pause();
                        if (wav != null) wav.Checkpoint();
                        recording = false;
                        level = 0;
                        Enqueue(new byte[0]);
                        paused = true;
                        while (pause && !stop && !engine.HasExited) Thread.Sleep(15);
                        if (stop) break;
                        if (engine.HasExited) throw new IOException("ارتباط با موتور قطع شد.");
                        source.Start();
                        noPacket.Restart();
                        paused = false;
                        recording = wav != null;
                    }
                    byte[] data = source.Read();
                    if (stop || pause) continue;
                    if (data == null) {
                        if (noPacket.ElapsedMilliseconds > 4000) throw new IOException("بستهٔ صوتی دریافت نشد. دستگاه را بررسی کنید.");
                        Thread.Sleep(3);
                        continue;
                    }
                    noPacket.Restart();
                    gaps = source.Gaps;
                    int peak = 0;
                    for (int i = 0; i < data.Length; i += 2)
                        peak = Math.Max(peak, Math.Abs((int)BitConverter.ToInt16(data, i)));
                    level = Math.Min(100, peak * 100 / 32768);
                    if (wav != null) wav.Write(data);
                    Interlocked.Add(ref samples, data.Length / 2);
                    Enqueue(data);
                }
            } finally {
                started = recording = false;
                level = 0;
                source.Pause();
            }
        }
    }

    void Send(Stream input)
    {
        try {
            using (var writer = new BinaryWriter(input)) {
                foreach (var audio in packets.GetConsumingEnumerable()) {
                    if (audio.Length == 0) writer.Write((ushort)0);
                    for (int i = 0; i < audio.Length; i += 3200) {
                        int bytes = Math.Min(3200, audio.Length - i);
                        writer.Write((ushort)(bytes / 2));
                        writer.Write(audio, i, bytes);
                    }
                }
            }
        } catch (Exception ex) { failure = ex.Message; stop = true; }
    }

    internal SessionResult Run()
    {
        var result = new SessionResult();
        var root = AppDomain.CurrentDomain.BaseDirectory;
        var info = new ProcessStartInfo(Path.Combine(root, "persianstt.exe"),
            "--live " + pack + " " + threads) {
            WorkingDirectory = root, CreateNoWindow = true, UseShellExecute = false,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false)
        };
        using (var child = new Process { StartInfo = info })
        using (var ready = new ManualResetEventSlim()) {
            bool launched = false, done = false;
            Task sender = null;
            string error = "";
            child.OutputDataReceived += delegate(object source, DataReceivedEventArgs args) {
                if (args.Data == "READY") ready.Set();
                else if (args.Data != null) {
                    Handle(args.Data);
                    if (args.Data == "DONE") done = true;
                }
            };
            child.ErrorDataReceived += delegate(object source, DataReceivedEventArgs args) {
                if (args.Data != null) error = args.Data;
            };
            try {
                launched = child.Start();
                child.BeginOutputReadLine();
                child.BeginErrorReadLine();
                var waiting = Stopwatch.StartNew();
                while (!ready.Wait(50)) {
                    if (stop) return result;
                    if (child.HasExited || waiting.ElapsedMilliseconds > 45000)
                        throw new IOException("بارگیری مدل انجام نشد. پوشهٔ models را بررسی کنید.");
                }
                if (stop) return result;
                var audioPipe = child.StandardInput.BaseStream;
                sender = Task.Factory.StartNew(() => Send(audioPipe),
                    TaskCreationOptions.LongRunning);
                try { Capture(child, result); }
                catch (Exception ex) { result.Error = ex.Message; }
                finally {
                    draining = true;
                    packets.CompleteAdding();
                }

                // Closing stdin after queued PCM lets TinyASR finish the last turn.
                if (!child.WaitForExit(30000)) throw new TimeoutException("پایان پردازش بیش از حد طول کشید.");
                child.WaitForExit(); // flush asynchronous stdout/stderr callbacks
                result.Completed = child.ExitCode == 0 && done;
                if (!result.Completed && result.Error == null)
                    result.Error = "تبدیل کامل نشد. " + (error.Length != 0 ? error : failure);
            } catch (Exception ex) { result.Error = ex.Message; }
            finally {
                if (launched) {
                    if (!child.HasExited) {
                        try { child.Kill(); }
                        catch (InvalidOperationException) { /* Already exited */ }
                    }
                    child.WaitForExit();
                }
                if (sender != null) sender.Wait();
                packets.Dispose();
                result.Gaps = gaps;
            }
        }
        return result;
    }
}

// A single optional RIFF file. No memory proportional to recording length.
// Refresh sizes periodically, on pause and at normal/error shutdown.
internal sealed class Recording : IDisposable
{
    readonly BinaryWriter writer;
    long updated;

    internal Recording(string path)
    {
        writer = new BinaryWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read));
        try {
            writer.Write(Encoding.ASCII.GetBytes("RIFF"));
            writer.Write(36);
            writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)1);
            writer.Write(16000);
            writer.Write(32000);
            writer.Write((short)2);
            writer.Write((short)16);
            writer.Write(Encoding.ASCII.GetBytes("data"));
            writer.Write(0);
        } catch { writer.Dispose(); throw; }
    }

    internal void Write(byte[] data)
    {
        if (writer.BaseStream.Position + data.Length > uint.MaxValue)
            throw new IOException("ضبط به حداکثر اندازهٔ WAV رسیده است.");
        writer.Write(data);
        if (writer.BaseStream.Position - updated >= 320000) Checkpoint();
    }

    internal void Checkpoint()
    {
        updated = writer.BaseStream.Position;
        writer.BaseStream.Position = 4;
        writer.Write((uint)(updated - 8));
        writer.BaseStream.Position = 40;
        writer.Write((uint)(updated - 44));
        writer.BaseStream.Position = updated;
        writer.Flush();
    }

    public void Dispose()
    {
        try { Checkpoint(); } finally { writer.Dispose(); }
    }
}
