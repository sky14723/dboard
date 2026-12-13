using System.Runtime.InteropServices;

namespace DBoard;

/// <summary>
/// Windows' own audio (WASAPI, Core Audio) with its COM interfaces called through their vtables, which Native AOT
/// allows without COM interop. Shared mode, 48 kHz mono 16-bit (Windows converts from the device's own format),
/// polled: low delay for the wireless microphone, and the same device list for the noise meter.
/// </summary>
internal static unsafe partial class Wasapi
{
    private static readonly Guid ClsidEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IidEnumerator = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
    internal static readonly Guid IidAudioClient = new("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2");
    internal static readonly Guid IidCaptureClient = new("C8ADBD64-E71E-48A0-A4DE-185C395CD317");
    internal static readonly Guid IidRenderClient = new("F294ACFC-3146-4483-A7BF-ADDCA7C260E2");
    private static readonly Guid FriendlyNameKey = new("A45C254E-DF1C-4EFD-8020-67D146A850E0");

    public const int Rate = 48000;

    internal static nint Slot(nint obj, int index) => (*(nint**)obj)[index];

    internal static void Release(nint obj)
    {
        if (obj != 0) ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(obj, 2))(obj);
    }

    private static nint Enumerator()
    {
        CoInitializeEx(0, 0); // MTA on a new thread; on the UI thread (already STA) it just says so
        var clsid = ClsidEnumerator;
        var iid = IidEnumerator;
        nint enumerator;
        return CoCreateInstance(&clsid, 0, 0x17, &iid, &enumerator) == 0 ? enumerator : 0;
    }

    /// <summary>The working microphones (<paramref name="capture"/>) or speakers, by name and id.</summary>
    public static List<(string Name, string Id)> Devices(bool capture)
    {
        var list = new List<(string, string)>();
        nint enumerator = 0, collection = 0;
        try
        {
            enumerator = Enumerator();
            if (enumerator == 0) return list;
            if (((delegate* unmanaged[Stdcall]<nint, int, uint, nint*, int>)Slot(enumerator, 3))(enumerator, capture ? 1 : 0, 1 /* active */, &collection) != 0) return list;
            uint count;
            ((delegate* unmanaged[Stdcall]<nint, uint*, int>)Slot(collection, 3))(collection, &count);
            for (uint i = 0; i < count; i++)
            {
                nint device;
                if (((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Slot(collection, 4))(collection, i, &device) != 0) continue;
                try
                {
                    string? id = Id(device);
                    if (id is not null) list.Add((Name(device) ?? id, id));
                }
                finally { Release(device); }
            }
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException) { }
        finally
        {
            Release(collection);
            Release(enumerator);
        }
        return list;
    }

    private static string? Id(nint device)
    {
        char* text;
        if (((delegate* unmanaged[Stdcall]<nint, char**, int>)Slot(device, 5))(device, &text) != 0 || text == null) return null;
        try { return new string(text); }
        finally { Marshal.FreeCoTaskMem((nint)text); }
    }

    private static string? Name(nint device)
    {
        nint store;
        if (((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Slot(device, 4))(device, 0 /* read */, &store) != 0) return null;
        try
        {
            var key = new PropertyKey { Format = FriendlyNameKey, Id = 14 };
            var value = new PropVariant();
            if (((delegate* unmanaged[Stdcall]<nint, PropertyKey*, PropVariant*, int>)Slot(store, 5))(store, &key, &value) != 0) return null;
            try { return value.Type == 31 /* VT_LPWSTR */ && value.Pointer != 0 ? new string((char*)value.Pointer) : null; }
            finally { PropVariantClear(&value); }
        }
        finally { Release(store); }
    }

    /// <summary>Opens a device (null: Windows' default) for capture or playback with a buffer of <paramref name="bufferMs"/>.</summary>
    public static AudioStream? Open(string? id, bool capture, int bufferMs)
    {
        nint enumerator = 0, device = 0, client = 0, service = 0;
        try
        {
            enumerator = Enumerator();
            if (enumerator == 0) return null;
            int result;
            if (id is null) result = ((delegate* unmanaged[Stdcall]<nint, int, int, nint*, int>)Slot(enumerator, 4))(enumerator, capture ? 1 : 0, 0 /* console */, &device);
            else fixed (char* text = id) result = ((delegate* unmanaged[Stdcall]<nint, char*, nint*, int>)Slot(enumerator, 5))(enumerator, text, &device);
            if (result != 0) return null;
            var iid = IidAudioClient;
            if (((delegate* unmanaged[Stdcall]<nint, Guid*, uint, nint, nint*, int>)Slot(device, 3))(device, &iid, 0x17, 0, &client) != 0) return null;
            var format = new WaveFormat { Tag = 1, Channels = 1, SamplesPerSecond = Rate, AverageBytesPerSecond = Rate * 2, BlockAlign = 2, BitsPerSample = 16 };
            const uint AutoConvert = 0x80000000, GoodResampling = 0x08000000;
            long duration = bufferMs * 10_000L;
            if (((delegate* unmanaged[Stdcall]<nint, int, uint, long, long, WaveFormat*, Guid*, int>)Slot(client, 3))(client, 0 /* shared */, AutoConvert | GoodResampling, duration, 0, &format, null) != 0) return null;
            var serviceId = capture ? IidCaptureClient : IidRenderClient;
            if (((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Slot(client, 14))(client, &serviceId, &service) != 0) return null;
            uint frames;
            ((delegate* unmanaged[Stdcall]<nint, uint*, int>)Slot(client, 4))(client, &frames);
            var stream = new AudioStream(client, service, capture, (int)frames);
            client = service = 0; // the stream owns them now
            return stream;
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
        finally
        {
            Release(service);
            Release(client);
            Release(device);
            Release(enumerator);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey
    {
        public Guid Format;
        public uint Id;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariant
    {
        public ushort Type, Reserved1, Reserved2, Reserved3;
        public nint Pointer, Extra;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    internal struct WaveFormat
    {
        public ushort Tag, Channels;
        public uint SamplesPerSecond, AverageBytesPerSecond;
        public ushort BlockAlign, BitsPerSample, Size;
    }

    [LibraryImport("ole32.dll")] private static partial int CoInitializeEx(nint reserved, uint model);
    [LibraryImport("ole32.dll")] private static partial int CoCreateInstance(Guid* clsid, nint outer, uint context, Guid* iid, nint* result);
    [LibraryImport("ole32.dll")] private static partial int PropVariantClear(PropVariant* value);
}

/// <summary>An open capture or playback stream: 48 kHz mono 16-bit samples in or out.</summary>
internal sealed unsafe class AudioStream : IDisposable
{
    private nint client, service;
    private readonly bool capture;

    /// <summary>The whole buffer, in samples.</summary>
    public int BufferFrames { get; }

    internal AudioStream(nint client, nint service, bool capture, int frames)
    {
        this.client = client;
        this.service = service;
        this.capture = capture;
        BufferFrames = frames;
    }

    public bool Start() => client != 0 && ((delegate* unmanaged[Stdcall]<nint, int>)Wasapi.Slot(client, 10))(client) == 0;

    /// <summary>Playback: samples written but not yet played.</summary>
    public int Queued
    {
        get
        {
            uint padding = 0;
            if (client != 0) ((delegate* unmanaged[Stdcall]<nint, uint*, int>)Wasapi.Slot(client, 6))(client, &padding);
            return (int)padding;
        }
    }

    /// <summary>Capture: every sample recorded since the last call, appended to <paramref name="into"/>.</summary>
    public void ReadAll(List<short> into)
    {
        if (!capture || service == 0) return;
        while (true)
        {
            uint next;
            if (((delegate* unmanaged[Stdcall]<nint, uint*, int>)Wasapi.Slot(service, 5))(service, &next) != 0 || next == 0) return;
            byte* data;
            uint frames, flags;
            ulong position, counter;
            if (((delegate* unmanaged[Stdcall]<nint, byte**, uint*, uint*, ulong*, ulong*, int>)Wasapi.Slot(service, 3))(service, &data, &frames, &flags, &position, &counter) != 0) return;
            if ((flags & 2) != 0 || data == null) // silent
                for (int i = 0; i < frames; i++) into.Add(0);
            else
                into.AddRange(new ReadOnlySpan<short>(data, (int)frames));
            ((delegate* unmanaged[Stdcall]<nint, uint, int>)Wasapi.Slot(service, 4))(service, frames);
        }
    }

    /// <summary>Playback: as many of <paramref name="samples"/> as there is room for; returns how many.</summary>
    public int Write(ReadOnlySpan<short> samples)
    {
        if (capture || service == 0 || samples.Length == 0) return 0;
        int room = BufferFrames - Queued;
        int count = Math.Min(room, samples.Length);
        if (count <= 0) return 0;
        byte* data;
        if (((delegate* unmanaged[Stdcall]<nint, uint, byte**, int>)Wasapi.Slot(service, 3))(service, (uint)count, &data) != 0) return 0;
        samples[..count].CopyTo(new Span<short>(data, count));
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, int>)Wasapi.Slot(service, 4))(service, (uint)count, 0);
        return count;
    }

    public void Dispose()
    {
        if (client != 0) ((delegate* unmanaged[Stdcall]<nint, int>)Wasapi.Slot(client, 11))(client); // Stop
        Wasapi.Release(service);
        Wasapi.Release(client);
        service = client = 0;
    }
}
