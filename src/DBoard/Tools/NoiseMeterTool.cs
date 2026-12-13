using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;

namespace DBoard;

/// <summary>
/// The class noise meter: listens to the microphone and shows how loud the room is as a traffic light
/// and a bar, with a line for "too loud" the teacher sets. Over the line for a moment: red, a beep (can be
/// turned off) and the count of warnings goes up. Without a microphone it doesn't open; a message says why.
/// </summary>
internal sealed partial class NoiseMeterTool : ClassTool
{
    private static readonly Color Green = Color.FromArgb(255, 72, 199, 116), Yellow = Color.FromArgb(255, 255, 196, 0), Red = Color.FromArgb(255, 235, 72, 47);
    private static readonly Color Off = Color.FromArgb(50, 255, 255, 255);
    private Microphone? microphone;
    private DispatcherQueueTimer? timer;
    private readonly Ellipse[] lights = new Ellipse[3];
    private Rectangle? bar;
    private Border? limitLine;
    private Grid? barHost;
    private TextBlock? status, warnings;
    private Slider? limit;
    private ToggleButton? beep;
    private double level, peak;
    private int warningCount;
    private DateTime loudSince = DateTime.MaxValue, lastWarning = DateTime.MinValue;

    public override string TitleKey => "NoiseMeter";
    public override Windows.Foundation.Size DesignSize => new(520, 580);

    /// <summary>Opens the meter only when there is a microphone to listen to, and one the wireless microphone isn't using;
    /// otherwise a message box says why.</summary>
    public static void Open(bool onTop)
    {
        var names = AudioDevices.Inputs();
        if (names.Count == 0) { AudioDevices.Tell("NoiseMeter", "NoiseMeterNoMicrophone"); return; } // the box's title is not the meter window's
        if (AudioDevices.FreeInput("NoiseMeter", "NoiseMeterDevice", names) < 0) { AudioDevices.Tell("NoiseMeter", "MicInUseByWireless"); return; }
        ToolWindow.Open("NoiseMeter", () => new NoiseMeterTool(), onTop);
    }

    private ComboBox? devices;
    private List<string> deviceNames = [];
    private int device = -1;

    /// <summary>Listens to <paramref name="index"/> (kept as the choice), or stops listening when it can't be opened.</summary>
    private void Listen(int index)
    {
        microphone?.Dispose();
        microphone = null;
        AudioDevices.Release("NoiseMeter");
        device = index;
        if (index < 0) return;
        AudioDevices.Claim("NoiseMeter", index);
        AudioDevices.Choose("NoiseMeterDevice", deviceNames[index]);
        microphone = Microphone.Start((uint)index);
    }

    public override FrameworkElement Build(ToolWindow window)
    {
        var white = new SolidColorBrush(Colors.White);
        var root = new Grid { RowSpacing = 12, Padding = new Thickness(8, 0, 8, 8), Width = 520 }; // fixed: a long microphone name must not widen it
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // A traffic light lying on its side: green, yellow, red.
        var light = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 22, HorizontalAlignment = HorizontalAlignment.Center };
        for (int i = 0; i < 3; i++)
        {
            lights[i] = new Ellipse { Width = 120, Height = 120, Fill = new SolidColorBrush(Off) };
            light.Children.Add(lights[i]);
        }
        root.Children.Add(new Border { Background = new SolidColorBrush(Color.FromArgb(255, 20, 30, 26)), CornerRadius = new CornerRadius(80), Padding = new Thickness(22, 16, 22, 16), HorizontalAlignment = HorizontalAlignment.Center, Child = light });

        status = new TextBlock { Foreground = white, FontSize = 34, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center };
        AutomationProperties.SetAutomationId(status, "NoiseMeterStatus");
        Grid.SetRow(status, 1);
        root.Children.Add(status);

        // The level bar, with the "too loud" line on it.
        barHost = new Grid { Height = 40, CornerRadius = new CornerRadius(20), Background = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)) };
        bar = new Rectangle { HorizontalAlignment = HorizontalAlignment.Left, Width = 0, Fill = new SolidColorBrush(Green) };
        barHost.Children.Add(bar);
        limitLine = new Border { Width = 4, Background = white, HorizontalAlignment = HorizontalAlignment.Left };
        barHost.Children.Add(limitLine);
        barHost.SizeChanged += (_, _) => PlaceLimit();
        Grid.SetRow(barHost, 2);
        root.Children.Add(barHost);

        var controls = new Grid { ColumnSpacing = 10, RowSpacing = 6 };
        controls.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        controls.ColumnDefinitions.Add(new ColumnDefinition());
        controls.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        controls.RowDefinitions.Add(new RowDefinition());
        controls.RowDefinitions.Add(new RowDefinition());
        var limitLabel = new TextBlock { Text = Texts.Get("NoiseMeterLimit"), Foreground = white, Opacity = .85, VerticalAlignment = VerticalAlignment.Center };
        controls.Children.Add(limitLabel);
        limit = new Slider { Minimum = 20, Maximum = 95, StepFrequency = 1, Value = Math.Clamp(ToolSettings.Int("NoiseLimit", 65), 20, 95), VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAutomationId(limit, "NoiseMeterLimit");
        AutomationProperties.SetName(limit, Texts.Get("NoiseMeterLimit"));
        limit.ValueChanged += (_, _) => { ToolSettings.Set("NoiseLimit", (int)limit.Value); PlaceLimit(); };
        Grid.SetColumn(limit, 1);
        controls.Children.Add(limit);
        beep = new ToggleButton { Content = Texts.Get("NoiseMeterBeep"), IsChecked = ToolSettings.Int("NoiseBeep", 1) != 0, CornerRadius = new CornerRadius(10) };
        AutomationProperties.SetAutomationId(beep, "NoiseMeterBeep");
        beep.Click += (_, _) => ToolSettings.Set("NoiseBeep", beep.IsChecked == true ? 1 : 0);
        Grid.SetColumn(beep, 2);
        controls.Children.Add(beep);
        warnings = new TextBlock { Foreground = white, Opacity = .85, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAutomationId(warnings, "NoiseMeterWarnings");
        Grid.SetRow(warnings, 1);
        Grid.SetColumnSpan(warnings, 2);
        controls.Children.Add(warnings);
        var reset = ToolWindow.CardButton(Texts.Get("NoiseMeterReset"), "NoiseMeterReset", () => { warningCount = 0; ShowWarnings(); }, 14);
        reset.MinHeight = 36;
        reset.Padding = new Thickness(10, 4, 10, 4);
        Grid.SetRow(reset, 1);
        Grid.SetColumn(reset, 2);
        controls.Children.Add(reset);
        Grid.SetRow(controls, 3);
        root.Children.Add(controls);
        ShowWarnings();

        // Which microphone: one the wireless microphone uses is shown but can't be picked.
        deviceNames = AudioDevices.Inputs();
        device = AudioDevices.FreeInput("NoiseMeter", "NoiseMeterDevice", deviceNames);
        devices = MicPicker(deviceNames, device, AudioDevices.UsedByOther("NoiseMeter"), "MicUsedByWireless", "NoiseMeterDevice");
        devices.SelectionChanged += (_, _) =>
        {
            if (devices.SelectedIndex < 0 || devices.SelectedIndex == device) return;
            Listen(devices.SelectedIndex);
            if (microphone is null) ShowCannotListen();
            else if (status is not null) { status.FontSize = 34; status.TextWrapping = TextWrapping.NoWrap; }
        };
        var deviceRow = new Grid { ColumnSpacing = 10 };
        deviceRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        deviceRow.ColumnDefinitions.Add(new ColumnDefinition());
        deviceRow.Children.Add(new TextBlock { Text = Texts.Get("MicChoose"), Foreground = white, Opacity = .85, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(devices, 1);
        deviceRow.Children.Add(devices);
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(deviceRow, 4);
        root.Children.Add(deviceRow);

        Listen(device);
        if (microphone is null) ShowCannotListen();
        timer = window.Queue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(50);
        timer.Tick += (_, _) => Tick();
        timer.Start();
        Show();
        return root;
    }

    /// <summary>Listed but it can't be opened (in use, or turned off in Windows privacy settings).</summary>
    private void ShowCannotListen()
    {
        if (status is null) return;
        status.Text = Texts.Get("NoiseMeterCannotListen");
        status.FontSize = 20;
        status.TextWrapping = TextWrapping.Wrap;
        status.TextAlignment = TextAlignment.Center;
    }

    /// <summary>A list of the microphones, with the one another tool uses greyed out.</summary>
    internal static ComboBox MicPicker(List<string> names, int selected, int taken, string takenKey, string id)
    {
        var box = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 200 };
        for (int i = 0; i < names.Count; i++)
            box.Items.Add(new ComboBoxItem { Content = i == taken ? $"{names[i]} ({Texts.Get(takenKey)})" : names[i], IsEnabled = i != taken });
        box.SelectedIndex = selected;
        AutomationProperties.SetAutomationId(box, id);
        AutomationProperties.SetName(box, Texts.Get("MicChoose"));
        return box;
    }

    private double Limit => limit?.Value ?? 65;

    private void PlaceLimit()
    {
        if (barHost is null || limitLine is null) return;
        limitLine.Margin = new Thickness(Math.Max(0, barHost.ActualWidth * Limit / 100 - 2), 0, 0, 0);
    }

    private void Tick()
    {
        if (microphone is null) return;
        double? read = microphone.Read();
        if (read is { } value)
        {
            // Rises fast, falls slowly, so a moment's noise is seen.
            level = value > level ? value : level * .85 + value * .15;
            peak = Math.Max(level, peak - 1.5);
        }
        var now = DateTime.UtcNow;
        if (level >= Limit)
        {
            if (loudSince == DateTime.MaxValue) loudSince = now;
            // Loud for most of a second (not one clap), and not again within three seconds.
            if (now - loudSince > TimeSpan.FromMilliseconds(700) && now - lastWarning > TimeSpan.FromSeconds(3))
            {
                lastWarning = now;
                warningCount++;
                ShowWarnings();
                if (beep?.IsChecked == true) MessageBeep(0x30);
            }
        }
        else loudSince = DateTime.MaxValue;
        Show();
    }

    private void Show()
    {
        if (status is null || bar is null || barHost is null) return;
        bool loud = level >= Limit || DateTime.UtcNow - lastWarning < TimeSpan.FromSeconds(1.5);
        int state = loud ? 2 : level >= Limit * .75 ? 1 : 0;
        var colors = new[] { Green, Yellow, Red };
        for (int i = 0; i < 3; i++) lights[i].Fill = new SolidColorBrush(i == state ? colors[i] : Off);
        bar.Width = Math.Max(0, barHost.ActualWidth * Math.Clamp(level, 0, 100) / 100);
        ((SolidColorBrush)bar.Fill).Color = colors[state];
        if (microphone is not null)
        {
            status.Text = Texts.Get(state == 2 ? "NoiseMeterLoud" : state == 1 ? "NoiseMeterLittle" : "NoiseMeterGood");
            AutomationProperties.SetItemStatus(status, $"level={(int)level} state={state}");
        }
    }

    private void ShowWarnings()
    {
        if (warnings is not null) warnings.Text = Texts.Format("NoiseMeterWarningCount", warningCount);
    }

    public override void Closed()
    {
        timer?.Stop();
        microphone?.Dispose();
        microphone = null;
        AudioDevices.Release("NoiseMeter");
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool MessageBeep(uint type);

    /// <summary>The default microphone through the plain waveIn API: 16 kHz mono 16-bit, read in 50 ms buffers.</summary>
    private sealed unsafe partial class Microphone : IDisposable
    {
        private const int Buffers = 4, Samples = 800; // 50 ms at 16 kHz
        private const uint WHDR_DONE = 1;
        private nint handle;
        private readonly WAVEHDR*[] headers = new WAVEHDR*[Buffers];

        public static int Count()
        {
            try { return (int)waveInGetNumDevs(); }
            catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException) { return 0; }
        }

        public static Microphone? Start(uint device)
        {
            var microphone = new Microphone();
            try
            {
                var format = new WAVEFORMATEX { wFormatTag = 1, nChannels = 1, nSamplesPerSec = 16000, wBitsPerSample = 16, nBlockAlign = 2, nAvgBytesPerSec = 32000 };
                nint opened;
                if (waveInOpen(&opened, device, &format, 0, 0, 0) != 0) return null;
                microphone.handle = opened;
                for (int i = 0; i < Buffers; i++)
                {
                    var header = (WAVEHDR*)NativeMemory.AllocZeroed((nuint)sizeof(WAVEHDR));
                    header->lpData = (nint)NativeMemory.AllocZeroed(Samples * 2);
                    header->dwBufferLength = Samples * 2;
                    microphone.headers[i] = header;
                    if (waveInPrepareHeader(opened, header, (uint)sizeof(WAVEHDR)) != 0 || waveInAddBuffer(opened, header, (uint)sizeof(WAVEHDR)) != 0)
                    {
                        microphone.Dispose();
                        return null;
                    }
                }
                if (waveInStart(opened) != 0) { microphone.Dispose(); return null; }
                return microphone;
            }
            catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
            {
                microphone.Dispose();
                return null;
            }
        }

        /// <summary>The loudness of the buffers recorded since the last call, 0 (silence) to 100 (very loud); null when none is ready.</summary>
        public double? Read()
        {
            if (handle == 0) return null;
            double? loudest = null;
            for (int i = 0; i < Buffers; i++)
            {
                var header = headers[i];
                if (header is null || (header->dwFlags & WHDR_DONE) == 0) continue;
                int count = (int)header->dwBytesRecorded / 2;
                if (count > 0)
                {
                    var samples = new ReadOnlySpan<short>((void*)header->lpData, count);
                    double sum = 0;
                    foreach (short sample in samples) sum += (double)sample * sample;
                    double rms = Math.Sqrt(sum / count) / 32768;
                    // -60 dBFS (a quiet room) to 0 dBFS, as 0 to 100.
                    double db = 20 * Math.Log10(Math.Max(rms, 1e-6));
                    double value = Math.Clamp((db + 60) / 60 * 100, 0, 100);
                    loudest = Math.Max(loudest ?? 0, value);
                }
                header->dwFlags &= ~WHDR_DONE;
                header->dwBytesRecorded = 0;
                waveInAddBuffer(handle, header, (uint)sizeof(WAVEHDR));
            }
            return loudest;
        }

        public void Dispose()
        {
            if (handle != 0)
            {
                waveInReset(handle);
                for (int i = 0; i < Buffers; i++)
                    if (headers[i] is not null) waveInUnprepareHeader(handle, headers[i], (uint)sizeof(WAVEHDR));
                waveInClose(handle);
                handle = 0;
            }
            for (int i = 0; i < Buffers; i++)
            {
                if (headers[i] is null) continue;
                NativeMemory.Free((void*)headers[i]->lpData);
                NativeMemory.Free(headers[i]);
                headers[i] = null;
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

        [LibraryImport("winmm.dll")] private static partial uint waveInGetNumDevs();
        [LibraryImport("winmm.dll")] private static partial uint waveInOpen(nint* handle, uint device, WAVEFORMATEX* format, nint callback, nint instance, uint flags);
        [LibraryImport("winmm.dll")] private static partial uint waveInPrepareHeader(nint handle, WAVEHDR* header, uint size);
        [LibraryImport("winmm.dll")] private static partial uint waveInUnprepareHeader(nint handle, WAVEHDR* header, uint size);
        [LibraryImport("winmm.dll")] private static partial uint waveInAddBuffer(nint handle, WAVEHDR* header, uint size);
        [LibraryImport("winmm.dll")] private static partial uint waveInStart(nint handle);
        [LibraryImport("winmm.dll")] private static partial uint waveInReset(nint handle);
        [LibraryImport("winmm.dll")] private static partial uint waveInClose(nint handle);
    }
}
