using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;

// Exercise the production session with deterministic PCM instead of requiring
// a microphone, desktop session, recorded voice or an audio driver in CI.
sealed class FakeInput : IAudioSource
{
    public volatile bool Running;
    public int Gaps { get { return 0; } }
    public bool Fail;
    public int Blocks;
    public void Start() { Running = true; }
    public void Pause() { Running = false; }
    public void Dispose() { Running = false; }
    public byte[] Read()
    {
        if (!Running) throw new InvalidOperationException("Read while paused");
        if (Fail) throw new IOException("device removed");
        Thread.Sleep(10);
        Interlocked.Increment(ref Blocks);
        return new byte[320];
    }
}

static class LiveChecks
{
    static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    static void WaitUntil(Func<bool> ready)
    {
        var watch = Stopwatch.StartNew();
        while (!ready()) {
            Check(watch.Elapsed.TotalSeconds < 25, "Timed out");
            Thread.Sleep(10);
        }
    }

    static void Main(string[] args)
    {
        string dir = Path.Combine(Path.GetTempPath(), "Live test " + Guid.NewGuid());
        Directory.CreateDirectory(dir);
        string wav = Path.Combine(dir, "test.wav");
        try {
            var device = new FakeInput();
            var session = new LiveSession(() => device, "fa", 2, wav);
            Check(!device.Running && !File.Exists(wav), "Capture before start");
            var task = Task.Run<SessionResult>(() => session.Run());
            WaitUntil(() => device.Blocks > 22 || task.IsCompleted);
            Check(session.IsRecording, "Recording did not start: " +
                (task.IsCompleted ? task.Result.Error : "capture not active"));
            session.SetPaused(true);
            WaitUntil(() => session.IsPaused || task.IsCompleted);
            var atPause = session.Duration;
            int before = device.Blocks;
            Thread.Sleep(350);
            Check(!device.Running && !session.IsRecording && atPause == session.Duration &&
                before == device.Blocks, "Pause continued capture");
            session.SetPaused(false);
            WaitUntil(() => device.Blocks >= before + 36 || task.IsCompleted);
            session.Stop();
            Check(task.Wait(30000), "Finalization timed out");
            var result = task.Result;
            Check(result.Error == null && result.Completed && !device.Running, "Unexpected exit: " + result.Error);
            int offset = 0;
            string draft;
            Check(session.Read(ref offset, out draft).Length == 0 && draft.Length == 0, "Silence produced words");
            var bytes = File.ReadAllBytes(wav);
            Check(bytes.Length == BitConverter.ToInt32(bytes, 4) + 8 &&
                bytes.Length == BitConverter.ToInt32(bytes, 40) + 44 &&
                bytes.Length == (long)Math.Round(session.Duration.TotalSeconds * 32000) + 44,
                "WAV and active time disagree");
            var conflict = new LiveSession(() => new FakeInput(), "fa", 2, wav).Run();
            Check(conflict.Error != null && File.ReadAllBytes(wav).Length == bytes.Length,
                "Existing recording changed");

            var lost = new FakeInput { Fail = true };
            var retry = new LiveSession(() => lost, args[0], 2, null).Run();
            Check(retry.Error == "device removed" && retry.Recording == null && !lost.Running, "Disconnect handling");
            var restarted = new FakeInput();
            var fresh = new LiveSession(() => restarted, args[0], 2, null);
            var next = Task.Run<SessionResult>(() => fresh.Run());
            WaitUntil(() => restarted.Blocks > 10 || next.IsCompleted);
            fresh.Stop();
            Check(next.Wait(30000) && next.Result.Completed && next.Result.Error == null &&
                next.Result.Recording == null && !restarted.Running, "Restart failed");
            Console.WriteLine("Live smoke passed: pause, resume, WAV, silence, disconnect, restart");
        } finally {
            if (File.Exists(wav)) File.Delete(wav);
            Directory.Delete(dir);
        }
    }
}
