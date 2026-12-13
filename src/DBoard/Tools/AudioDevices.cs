using System.Runtime.InteropServices;

namespace DBoard;

/// <summary>
/// The computer's microphones and speakers by name (waveIn / waveOut, as Windows lists them: a paired Bluetooth
/// headset or a wireless microphone's receiver shows up here too), and the choice kept for each tool by name.
/// </summary>
internal static class AudioDevices
{
    public const uint Default = 0xFFFFFFFF; // WAVE_MAPPER: the device chosen in Windows

    private static List<(string Name, string Id)> inputs = [], outputs = [];

    /// <summary>The working microphones, by name (the list <see cref="InputId"/> answers for).</summary>
    public static List<string> Inputs()
    {
        inputs = Wasapi.Devices(capture: true);
        return inputs.Select(d => d.Name).ToList();
    }

    public static List<string> Outputs()
    {
        outputs = Wasapi.Devices(capture: false);
        return outputs.Select(d => d.Name).ToList();
    }

    public static string? InputId(int index) => index >= 0 && index < inputs.Count ? inputs[index].Id : null;

    public static string? OutputId(int index) => index >= 0 && index < outputs.Count ? outputs[index].Id : null;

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
}

/// <summary>
/// The wireless microphone: what a microphone hears, played at once through a speaker (the board's or the TV's),
/// louder or softer, through Windows' low-delay audio (WASAPI). On a thread of its own; when the speaker has more
/// than a few milliseconds waiting, the oldest sound is dropped so the delay never grows.
/// </summary>
internal sealed class MicRelay : IDisposable
{
    /// <summary>Most sound kept waiting for the speaker: 15 ms.</summary>
    private const int MostQueued = Wasapi.Rate * 15 / 1000;
    private Thread? thread;
    private volatile bool running;

    /// <summary>1 = as heard; up to 3.</summary>
    public double Gain { get; set; } = 1;
    /// <summary>0 to 100, for the level bar.</summary>
    public double Level { get; private set; }

    /// <summary>Starts relaying from microphone <paramref name="inId"/> to speaker <paramref name="outId"/> (null: Windows' default);
    /// null when either can't be opened.</summary>
    public static MicRelay? Start(string? inId, string? outId, double gain)
    {
        var relay = new MicRelay { Gain = gain };
        var ready = new ManualResetEventSlim(); // not disposed: the thread sets it again when it ends
        bool started = false;
        relay.running = true;
        relay.thread = new Thread(() =>
        {
            AudioStream? input = null, output = null;
            try
            {
                input = Wasapi.Open(inId, capture: true, bufferMs: 20);
                output = Wasapi.Open(outId, capture: false, bufferMs: 30);
                started = input is not null && output is not null && input.Start() && output.Start();
                ready.Set();
                if (started) relay.Run(input!, output!);
            }
            finally
            {
                ready.Set();
                input?.Dispose();
                output?.Dispose();
            }
        }) { IsBackground = true, Priority = ThreadPriority.Highest, Name = "Wireless microphone" };
        relay.thread.Start();
        ready.Wait(TimeSpan.FromSeconds(4));
        if (started) return relay;
        relay.Dispose();
        return null;
    }

    private void Run(AudioStream input, AudioStream output)
    {
        timeBeginPeriod(1);
        try
        {
            var heard = new List<short>(4800);
            var louder = new short[Wasapi.Rate];
            while (running)
            {
                heard.Clear();
                input.ReadAll(heard);
                if (heard.Count == 0) { Thread.Sleep(1); continue; }
                double gain = Gain, sum = 0;
                int count = Math.Min(heard.Count, louder.Length);
                for (int i = 0; i < count; i++)
                {
                    double value = heard[i] * gain;
                    sum += value * value;
                    louder[i] = (short)Math.Clamp(value, short.MinValue, short.MaxValue);
                }
                Level = Math.Clamp((20 * Math.Log10(Math.Max(Math.Sqrt(sum / count) / 32768, 1e-6)) + 60) / 60 * 100, 0, 100);
                // Only what fits under the most we let wait: the newest sound, the rest dropped.
                int room = MostQueued - output.Queued;
                if (room <= 0) continue;
                int take = Math.Min(room, count);
                output.Write(new ReadOnlySpan<short>(louder, count - take, take));
            }
        }
        finally { timeEndPeriod(1); }
    }

    public void Dispose()
    {
        running = false;
        if (thread is not null && thread != Thread.CurrentThread) thread.Join(1000);
        thread = null;
    }

    [System.Runtime.InteropServices.DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint period);
    [System.Runtime.InteropServices.DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint period);
}
