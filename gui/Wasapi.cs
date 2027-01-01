using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

// Windows SDK: mmdeviceapi.h, audioclient.h. All COM calls for a stream
// (including final release) run on its owning audio thread.
internal sealed class AudioDevice
{
    internal readonly string Id;
    readonly string name;
    internal AudioDevice(string id, string name) { Id = id; this.name = name; }
    public override string ToString() { return name; }
}

internal sealed class Wasapi : IDisposable
{
    const int Capture = 1;
    const uint Active = 1;
    const uint Silent = 2;
    const uint Discontinuity = 1;

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    class DeviceEnumerator { }

    // Keep unused slots in native vtable order. HRESULTs become COMExceptions.
    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    interface IDevices
    {
        void EnumAudioEndpoints(int flow, uint mask, out ICollection devices);
        void GetDefaultAudioEndpoint(int flow, int role, out IDevice device);
        void GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IDevice device);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E")]
    interface ICollection
    {
        void GetCount(out uint count);
        void Item(uint index, out IDevice device);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    interface IDevice
    {
        void Activate(ref Guid iid, uint context, IntPtr options, [MarshalAs(UnmanagedType.IUnknown)] out object client);
        void OpenPropertyStore(uint mode, out IProperties properties);
        void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        void GetState(out uint state);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Key { public Guid Format; public uint Id; }
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    struct Variant {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public IntPtr Pointer;
    }
    [DllImport("ole32.dll")]
    static extern int PropVariantClear(ref Variant value);

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    interface IProperties
    {
        void GetCount(out uint count);
        void GetAt(uint index, out Key key);
        void GetValue(ref Key key, out Variant value);
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    struct WaveFormat {
        public ushort Tag, Channels;
        public uint Rate, BytesPerSecond;
        public ushort BlockAlign, Bits, Extra;
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2")]
    interface IClient
    {
        void Initialize(int mode, uint flags, long buffer, long period, ref WaveFormat format, IntPtr session);
        void GetBufferSize(out uint frames);
        void GetStreamLatency(out long latency);
        void GetCurrentPadding(out uint frames);
        void IsFormatSupported();
        void GetMixFormat(out IntPtr format);
        void GetDevicePeriod(out long normal, out long minimum);
        void Start();
        void Stop();
        void Reset();
        void SetEventHandle(IntPtr handle);
        void GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317")]
    interface ICapture
    {
        void GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong position, out ulong qpc);
        void ReleaseBuffer(uint frames);
        void GetNextPacketSize(out uint frames);
    }

    static void Release(object value)
    {
        if (value != null) Marshal.ReleaseComObject(value);
    }

    static string Label(IDevice device)
    {
        IProperties store;
        device.OpenPropertyStore(0, out store);
        try {
            var key = new Key { Format = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), Id = 14 };
            Variant value;
            store.GetValue(ref key, out value);
            try { return value.Type == 31 ? Marshal.PtrToStringUni(value.Pointer) : null; }
            finally { PropVariantClear(ref value); }
        } finally { Release(store); }
    }

    internal static AudioDevice[] Devices()
    {
        var devices = new List<AudioDevice>();
        var enumerator = (IDevices)new DeviceEnumerator();
        ICollection list = null;
        try {
            enumerator.EnumAudioEndpoints(Capture, Active, out list);
            uint count;
            list.GetCount(out count);
            for (uint i = 0; i < count; i++) {
                IDevice device;
                list.Item(i, out device);
                try {
                    string id;
                    device.GetId(out id);
                    devices.Add(new AudioDevice(id, Label(device) ?? id));
                } finally { Release(device); }
            }
        } finally { Release(list); Release(enumerator); }
        return devices.ToArray();
    }

    IDevice device;
    IClient client;
    ICapture reader;
    bool playing, received;
    readonly Stopwatch health = Stopwatch.StartNew();

    internal Wasapi(string id)
    {
        var devices = (IDevices)new DeviceEnumerator();
        try {
            devices.GetDevice(id, out device);
            object obj;
            var iid = typeof(IClient).GUID;
            device.Activate(ref iid, 23, IntPtr.Zero, out obj);
            client = (IClient)obj;
            var pcm = new WaveFormat { Tag = 1, Channels = 1, Rate = 16000, BytesPerSecond = 32000, BlockAlign = 2, Bits = 16 };
            // Shared mode: let the Windows audio engine do channel mixing and SRC.
            const uint autoConvert = 0x80000000, quality = 0x08000000;
            client.Initialize(0, autoConvert | quality, 2000000, 0, ref pcm, IntPtr.Zero);
            iid = typeof(ICapture).GUID;
            client.GetService(ref iid, out obj);
            reader = (ICapture)obj;
        } catch { Dispose(); throw; }
        finally { Release(devices); }
    }

    internal void Start()
    {
        client.Start();
        received = false;
        playing = true;
        health.Restart();
    }

    internal void Pause()
    {
        if (!playing) return;
        client.Stop();
        playing = false;
        client.Reset();
    }

    // The returned bytes are owned by the caller. Release the WASAPI buffer
    // before doing disk I/O, feeding a pipe, or calling a UI callback.
    internal byte[] Read()
    {
        if (health.ElapsedMilliseconds >= 500) {
            uint state;
            device.GetState(out state);
            if (state != Active) throw new IOException("دستگاه صوتی قطع شد.");
            health.Restart();
        }
        uint size;
        reader.GetNextPacketSize(out size);
        if (size == 0) return null;
        IntPtr data;
        uint frames, flags;
        ulong pos, qpc;
        reader.GetBuffer(out data, out frames, out flags, out pos, out qpc);
        try {
            if (received && (flags & Discontinuity) != 0)
                throw new IOException("در دریافت صدا وقفه پیش آمد. دستگاه و بار پردازنده را بررسی کنید.");
            if (frames == 0) return null;
            var bytes = new byte[checked((int)frames * 2)];
            if ((flags & Silent) == 0) Marshal.Copy(data, bytes, 0, bytes.Length);
            received = true;
            return bytes;
        } finally { reader.ReleaseBuffer(frames); }
    }

    public void Dispose()
    {
        try { if (playing) client.Stop(); }
        finally {
            playing = false;
            Release(reader); reader = null;
            Release(client); client = null;
            Release(device); device = null;
        }
    }
}
