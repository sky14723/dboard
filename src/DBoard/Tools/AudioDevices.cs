using System.Runtime.InteropServices;

namespace DBoard;

/// <summary>
/// The computer's microphones and speakers by name (waveIn / waveOut, as Windows lists them: a paired Bluetooth
/// headset or a wireless microphone's receiver shows up here too), and the choice kept for each tool by name.
/// </summary>
internal static unsafe partial class AudioDevices
{
    public const uint Default = 0xFFFFFFFF; // WAVE_MAPPER: the device chosen in Windows

    public static List<string> Inputs()
    {
        var names = new List<string>();
        try
        {
            uint count = waveInGetNumDevs();
            for (uint i = 0; i < count; i++)
            {
                WAVEINCAPSW caps;
                names.Add(waveInGetDevCapsW(i, &caps, (uint)sizeof(WAVEINCAPSW)) == 0 ? new string(caps.szPname) : $"#{i + 1}");
            }
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException) { }
        return names;
    }

    public static List<string> Outputs()
    {
        var names = new List<string>();
        try
        {
            uint count = waveOutGetNumDevs();
            for (uint i = 0; i < count; i++)
            {
                WAVEOUTCAPSW caps;
                names.Add(waveOutGetDevCapsW(i, &caps, (uint)sizeof(WAVEOUTCAPSW)) == 0 ? new string(caps.szPname) : $"#{i + 1}");
            }
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException) { }
        return names;
    }

    /// <summary>The device kept under <paramref name="setting"/>, by name; <see cref="Default"/> when none is kept or it is gone.</summary>
    public static uint Chosen(string setting, List<string> names)
    {
        string name = ToolSettings.Lines(setting, [""]).FirstOrDefault() ?? "";
        int at = name.Length > 0 ? names.IndexOf(name) : -1;
        return at >= 0 ? (uint)at : Default;
    }

    public static void Choose(string setting, string? name) => ToolSettings.Set(setting, [name ?? ""]);

    // ---- One microphone, one tool ----
    // The noise meter would measure the teacher's own amplified voice: a microphone the wireless microphone
    // uses is not offered to the noise meter, and the other way round.

    private static readonly Dictionary<string, int> claimed = [];

    public static void Claim(string owner, int device) => claimed[owner] = device;

    public static void Release(string owner) => claimed.Remove(owner);

    /// <summary>The microphone another tool is using, or -1.</summary>
    public static int UsedByOther(string owner)
    {
        foreach (var (who, device) in claimed) if (who != owner) return device;
        return -1;
    }

    /// <summary>The microphone for <paramref name="owner"/>: the one kept under <paramref name="setting"/> when it is free,
    /// else the first free one; -1 when every microphone is taken (or there is none).</summary>
    public static int FreeInput(string owner, string setting, List<string> names)
    {
        int taken = UsedByOther(owner);
        uint kept = Chosen(setting, names);
        if (kept != Default && (int)kept != taken) return (int)kept;
        for (int i = 0; i < names.Count; i++) if (i != taken) return i;
        return -1;
    }

    /// <summary>A message box, from a worker thread so the tray keeps answering while it is open.</summary>
    public static void Tell(string titleKey, string messageKey)
    {
        if (telling) return;
        telling = true;
        const uint Ok = 0x0, Warning = 0x30, Foreground = 0x10000, TopMost = 0x40000;
        string title = Texts.Get(titleKey), message = Texts.Get(messageKey);
        _ = Task.Run(() =>
        {
            try { Native.MessageBoxW(0, message, title, Ok | Warning | Foreground | TopMost); }
            finally { telling = false; }
        });
    }

    private static volatile bool telling;

    /// <summary>Windows' own pages: microphone privacy (desktop apps need it on) and Bluetooth devices.</summary>
    public static void OpenSettings(string page)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:" + page) { UseShellExecute = true }); }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WAVEINCAPSW
    {
        public ushort wMid, wPid;
        public uint vDriverVersion;
        public fixed char szPname[32];
        public uint dwFormats;
        public ushort wChannels, wReserved1;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WAVEOUTCAPSW
    {
        public ushort wMid, wPid;
        public uint vDriverVersion;
        public fixed char szPname[32];
        public uint dwFormats;
        public ushort wChannels, wReserved1;
        public uint dwSupport;
    }

    [LibraryImport("winmm.dll")] private static partial uint waveInGetNumDevs();
    [LibraryImport("winmm.dll")] private static partial uint waveOutGetNumDevs();
    [LibraryImport("winmm.dll")] private static partial uint waveInGetDevCapsW(nuint device, WAVEINCAPSW* caps, uint size);
    [LibraryImport("winmm.dll")] private static partial uint waveOutGetDevCapsW(nuint device, WAVEOUTCAPSW* caps, uint size);
}

/// <summary>
/// The wireless microphone: what a microphone hears, played at once through a speaker (the board's or the TV's),
/// louder or softer. 48 kHz mono in 10 ms pieces on a thread of its own; when the speaker falls behind,
/// pieces are dropped rather than let the delay grow.
/// </summary>
internal sealed unsafe partial class MicRelay : IDisposable
{
    private const int Rate = 48000, Samples = 480, InBuffers = 6, OutBuffers = 10, MostQueued = 5;
    private const uint WHDR_DONE = 1;

    private nint input, output;
    private readonly WAVEHDR*[] ins = new WAVEHDR*[InBuffers], outs = new WAVEHDR*[OutBuffers];
    private readonly bool[] outUsed = new bool[OutBuffers];
    private Thread? thread;
    private volatile bool running;

    /// <summary>1 = as heard; up to 3.</summary>
    public double Gain { get; set; } = 1;
    /// <summary>0 to 100, for the level bar.</summary>
    public double Level { get; private set; }

    public static MicRelay? Start(uint inDevice, uint outDevice, double gain)
    {
        var relay = new MicRelay { Gain = gain };
        try
        {
            var format = new WAVEFORMATEX { wFormatTag = 1, nChannels = 1, nSamplesPerSec = Rate, wBitsPerSample = 16, nBlockAlign = 2, nAvgBytesPerSec = Rate * 2 };
            nint opened;
            if (waveInOpen(&opened, inDevice, &format, 0, 0, 0) != 0) return null;
            relay.input = opened;
            if (waveOutOpen(&opened, outDevice, &format, 0, 0, 0) != 0) { relay.Dispose(); return null; }
            relay.output = opened;
            for (int i = 0; i < InBuffers; i++)
            {
                relay.ins[i] = NewHeader();
                if (waveInPrepareHeader(relay.input, relay.ins[i], (uint)sizeof(WAVEHDR)) != 0 || waveInAddBuffer(relay.input, relay.ins[i], (uint)sizeof(WAVEHDR)) != 0) { relay.Dispose(); return null; }
            }
            for (int i = 0; i < OutBuffers; i++)
            {
                relay.outs[i] = NewHeader();
                if (waveOutPrepareHeader(relay.output, relay.outs[i], (uint)sizeof(WAVEHDR)) != 0) { relay.Dispose(); return null; }
            }
            if (waveInStart(relay.input) != 0) { relay.Dispose(); return null; }
            relay.running = true;
            relay.thread = new Thread(relay.Run) { IsBackground = true, Priority = ThreadPriority.Highest, Name = "Wireless microphone" };
            relay.thread.Start();
            return relay;
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
            relay.Dispose();
            return null;
        }
    }

    private static WAVEHDR* NewHeader()
    {
        var header = (WAVEHDR*)NativeMemory.AllocZeroed((nuint)sizeof(WAVEHDR));
        header->lpData = (nint)NativeMemory.AllocZeroed(Samples * 2);
        header->dwBufferLength = Samples * 2;
        return header;
    }

    private void Run()
    {
        timeBeginPeriod(1);
        try
        {
            int next = 0;
            while (running)
            {
                bool any = false;
                for (int i = 0; i < InBuffers; i++)
                {
                    var header = ins[i];
                    if ((header->dwFlags & WHDR_DONE) == 0) continue;
                    any = true;
                    int count = (int)header->dwBytesRecorded / 2;
                    if (count > 0) Relay(new ReadOnlySpan<short>((void*)header->lpData, count), ref next);
                    header->dwFlags &= ~WHDR_DONE;
                    header->dwBytesRecorded = 0;
                    if (running) waveInAddBuffer(input, header, (uint)sizeof(WAVEHDR));
                }
                if (!any) Thread.Sleep(1);
            }
        }
        finally { timeEndPeriod(1); }
    }

    private void Relay(ReadOnlySpan<short> samples, ref int next)
    {
        int queued = 0;
        for (int i = 0; i < OutBuffers; i++)
            if (outUsed[i] && (outs[i]->dwFlags & WHDR_DONE) == 0) queued++;
        double gain = Gain, sum = 0;
        foreach (short sample in samples) sum += (double)sample * sample;
        double rms = Math.Sqrt(sum / samples.Length) * gain / 32768;
        Level = Math.Clamp((20 * Math.Log10(Math.Max(rms, 1e-6)) + 60) / 60 * 100, 0, 100);
        if (queued >= MostQueued) return; // the speaker is behind: drop this piece, keep the delay short
        var header = outs[next];
        if (outUsed[next] && (header->dwFlags & WHDR_DONE) == 0) return;
        var target = new Span<short>((void*)header->lpData, Samples);
        int length = Math.Min(samples.Length, Samples);
        for (int i = 0; i < length; i++) target[i] = (short)Math.Clamp(samples[i] * gain, short.MinValue, short.MaxValue);
        header->dwBufferLength = (uint)(length * 2);
        header->dwFlags &= ~WHDR_DONE;
        outUsed[next] = true;
        waveOutWrite(output, header, (uint)sizeof(WAVEHDR));
        next = (next + 1) % OutBuffers;
    }

    public void Dispose()
    {
        running = false;
        thread?.Join(500);
        thread = null;
        if (input != 0)
        {
            waveInReset(input);
            for (int i = 0; i < InBuffers; i++) if (ins[i] is not null) waveInUnprepareHeader(input, ins[i], (uint)sizeof(WAVEHDR));
            waveInClose(input);
            input = 0;
        }
        if (output != 0)
        {
            waveOutReset(output);
            for (int i = 0; i < OutBuffers; i++) if (outs[i] is not null) waveOutUnprepareHeader(output, outs[i], (uint)sizeof(WAVEHDR));
            waveOutClose(output);
            output = 0;
        }
        foreach (var list in new[] { ins, outs })
            for (int i = 0; i < list.Length; i++)
            {
                if (list[i] is null) continue;
                NativeMemory.Free((void*)list[i]->lpData);
                NativeMemory.Free(list[i]);
                list[i] = null;
            }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WAVEFORMATEX
    {
        public ushort wFormatTag, nChannels;
        public uint nSamplesPerSec, nAvgBytesPerSec;
        public ushort nBlockAlign, wBitsPerSample, cbSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WAVEHDR
    {
        public nint lpData;
        public uint dwBufferLength, dwBytesRecorded;
        public nint dwUser;
        public uint dwFlags, dwLoops;
        public nint lpNext, reserved;
    }

    [LibraryImport("winmm.dll")] private static partial uint waveInOpen(nint* handle, uint device, WAVEFORMATEX* format, nint callback, nint instance, uint flags);
    [LibraryImport("winmm.dll")] private static partial uint waveInPrepareHeader(nint handle, WAVEHDR* header, uint size);
    [LibraryImport("winmm.dll")] private static partial uint waveInUnprepareHeader(nint handle, WAVEHDR* header, uint size);
    [LibraryImport("winmm.dll")] private static partial uint waveInAddBuffer(nint handle, WAVEHDR* header, uint size);
    [LibraryImport("winmm.dll")] private static partial uint waveInStart(nint handle);
    [LibraryImport("winmm.dll")] private static partial uint waveInReset(nint handle);
    [LibraryImport("winmm.dll")] private static partial uint waveInClose(nint handle);
    [LibraryImport("winmm.dll")] private static partial uint waveOutOpen(nint* handle, uint device, WAVEFORMATEX* format, nint callback, nint instance, uint flags);
    [LibraryImport("winmm.dll")] private static partial uint waveOutPrepareHeader(nint handle, WAVEHDR* header, uint size);
    [LibraryImport("winmm.dll")] private static partial uint waveOutUnprepareHeader(nint handle, WAVEHDR* header, uint size);
    [LibraryImport("winmm.dll")] private static partial uint waveOutWrite(nint handle, WAVEHDR* header, uint size);
    [LibraryImport("winmm.dll")] private static partial uint waveOutReset(nint handle);
    [LibraryImport("winmm.dll")] private static partial uint waveOutClose(nint handle);
    [LibraryImport("winmm.dll")] private static partial uint timeBeginPeriod(uint period);
    [LibraryImport("winmm.dll")] private static partial uint timeEndPeriod(uint period);
}
