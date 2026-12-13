using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;

namespace DBoard;

/// <summary>
/// Wireless microphone: the teacher's microphone (a wireless receiver, a Bluetooth headset, a USB microphone)
/// played through the board's or the TV's speaker. It keeps playing when the window is closed; the tray menu and
/// this window turn it off. The microphone it uses is not offered to the noise meter.
/// </summary>
internal sealed class WirelessMicTool : ClassTool
{
    private const string Owner = "WirelessMic";
    private static MicRelay? relay;
    private static int inDevice = -1;

    internal static bool IsOn => relay is not null;

    private DispatcherQueueTimer? timer;
    private Button? toggle;
    private TextBlock? state;
    private Rectangle? bar;
    private Grid? barHost;
    private ComboBox? inputs, outputs;
    private Slider? volume;
    private List<string> inNames = [], outNames = [];

    public override string TitleKey => "WirelessMic";
    public override Windows.Foundation.Size DesignSize => new(540, 560);

    /// <summary>Opens the window when there is a microphone the noise meter isn't using; otherwise a message says why.</summary>
    public static void Open(bool onTop)
    {
        var names = AudioDevices.Inputs();
        if (names.Count == 0) { AudioDevices.Tell("WirelessMic", "NoiseMeterNoMicrophone"); return; }
        if (!IsOn && AudioDevices.FreeInput(Owner, "WirelessMicInput", names) < 0) { AudioDevices.Tell("WirelessMic", "MicInUseByNoiseMeter"); return; }
        ToolWindow.Open("WirelessMic", () => new WirelessMicTool(), onTop);
    }

    /// <summary>Off from the tray.</summary>
    internal static void TurnOff()
    {
        relay?.Dispose();
        relay = null;
        AudioDevices.Release(Owner);
    }

    private static double Gain => Math.Clamp(ToolSettings.Int("WirelessMicVolume", 100), 0, 300) / 100.0;

    public override FrameworkElement Build(ToolWindow window)
    {
        var white = new SolidColorBrush(Colors.White);
        // A fixed width: in the scaled card, text would otherwise run on in one long line and shrink everything.
        var root = new StackPanel { Spacing = 14, Padding = new Thickness(12, 0, 12, 8), Width = 540 };

        toggle = new Button
        {
            Width = 150,
            Height = 150,
            CornerRadius = new CornerRadius(75),
            HorizontalAlignment = HorizontalAlignment.Center,
            Content = new FontIcon { Glyph = "", FontSize = 64 },
        };
        AutomationProperties.SetAutomationId(toggle, "WirelessMicToggle");
        toggle.Click += (_, _) => { if (IsOn) TurnOff(); else TurnOn(); Show(); };
        root.Children.Add(toggle);
        state = new TextBlock { Foreground = white, FontSize = 26, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
        AutomationProperties.SetAutomationId(state, "WirelessMicState");
        root.Children.Add(state);

        barHost = new Grid { Height = 16, CornerRadius = new CornerRadius(8), Background = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)) };
        bar = new Rectangle { HorizontalAlignment = HorizontalAlignment.Left, Width = 0, Fill = new SolidColorBrush(Color.FromArgb(255, 72, 199, 116)) };
        barHost.Children.Add(bar);
        root.Children.Add(barHost);

        var form = new Grid { ColumnSpacing = 12, RowSpacing = 10 };
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        form.ColumnDefinitions.Add(new ColumnDefinition());
        for (int i = 0; i < 3; i++) form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        void Label(string key, int row)
        {
            var label = new TextBlock { Text = Texts.Get(key), Foreground = white, Opacity = .85, FontSize = 16, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetRow(label, row);
            form.Children.Add(label);
        }
        void Put(FrameworkElement element, int row)
        {
            Grid.SetRow(element, row);
            Grid.SetColumn(element, 1);
            form.Children.Add(element);
        }

        // The microphone: the one the noise meter listens to is greyed out.
        inNames = AudioDevices.Inputs();
        int chosenIn = IsOn ? inDevice : AudioDevices.FreeInput(Owner, "WirelessMicInput", inNames);
        inputs = NoiseMeterTool.MicPicker(inNames, chosenIn, AudioDevices.UsedByOther(Owner), "MicUsedByNoiseMeter", "WirelessMicInput");
        inputs.SelectionChanged += (_, _) =>
        {
            if (inputs.SelectedIndex < 0) return;
            AudioDevices.Choose("WirelessMicInput", inNames[inputs.SelectedIndex]);
            if (IsOn && inputs.SelectedIndex != inDevice) { TurnOff(); TurnOn(); Show(); }
        };
        Label("MicChoose", 0);
        Put(inputs, 0);

        // The speaker: Windows' own choice, or a named one (the TV over HDMI, the board's speakers).
        outNames = AudioDevices.Outputs();
        outputs = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        outputs.Items.Add(Texts.Get("SpeakerDefault"));
        foreach (string name in outNames) outputs.Items.Add(name);
        uint kept = AudioDevices.Chosen("WirelessMicOutput", outNames);
        outputs.SelectedIndex = kept == AudioDevices.Default ? 0 : (int)kept + 1;
        AutomationProperties.SetAutomationId(outputs, "WirelessMicOutput");
        AutomationProperties.SetName(outputs, Texts.Get("SpeakerChoose"));
        outputs.SelectionChanged += (_, _) =>
        {
            AudioDevices.Choose("WirelessMicOutput", outputs.SelectedIndex > 0 ? outNames[outputs.SelectedIndex - 1] : "");
            if (IsOn) { TurnOff(); TurnOn(); Show(); }
        };
        Label("SpeakerChoose", 1);
        Put(outputs, 1);

        volume = new Slider { Minimum = 0, Maximum = 300, StepFrequency = 10, Value = Gain * 100 };
        AutomationProperties.SetAutomationId(volume, "WirelessMicVolume");
        AutomationProperties.SetName(volume, Texts.Get("WirelessMicVolume"));
        volume.ValueChanged += (_, _) =>
        {
            ToolSettings.Set("WirelessMicVolume", (int)volume.Value);
            if (relay is not null) relay.Gain = Gain;
        };
        Label("WirelessMicVolume", 2);
        Put(volume, 2);
        root.Children.Add(form);

        root.Children.Add(new TextBlock { Text = Texts.Get("WirelessMicHint"), Foreground = white, Opacity = .75, FontSize = 14, TextWrapping = TextWrapping.Wrap });
        var links = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        var bluetooth = ToolWindow.CardButton(Texts.Get("OpenBluetoothSettings"), "WirelessMicBluetooth", () => AudioDevices.OpenSettings("bluetooth"), 13);
        var privacy = ToolWindow.CardButton(Texts.Get("OpenMicPrivacy"), "WirelessMicPrivacy", () => AudioDevices.OpenSettings("privacy-microphone"), 13);
        links.Children.Add(bluetooth);
        links.Children.Add(privacy);
        root.Children.Add(links);

        timer = window.Queue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(60);
        timer.Tick += (_, _) => ShowLevel();
        timer.Start();
        Show();
        return root;
    }

    private void TurnOn()
    {
        if (inputs is null || outputs is null) return;
        int device = inputs.SelectedIndex;
        if (device < 0 || device == AudioDevices.UsedByOther(Owner)) { Show(Texts.Get("MicInUseByNoiseMeter")); return; }
        string? speaker = outputs.SelectedIndex > 0 ? AudioDevices.OutputId(outputs.SelectedIndex - 1) : null;
        relay = MicRelay.Start(AudioDevices.InputId(device), speaker, Gain);
        if (relay is null) { Show(Texts.Get("WirelessMicCannotStart")); return; }
        inDevice = device;
        AudioDevices.Claim(Owner, device);
    }

    private string? problem;

    private void Show(string message)
    {
        problem = message;
        Show();
        problem = null;
    }

    private void Show()
    {
        if (toggle is null || state is null) return;
        bool on = IsOn;
        toggle.Background = new SolidColorBrush(on ? Color.FromArgb(255, 235, 72, 47) : Color.FromArgb(60, 255, 255, 255));
        string label = Texts.Get(on ? "WirelessMicOff" : "WirelessMicOn");
        AutomationProperties.SetName(toggle, label);
        AutomationProperties.SetItemStatus(toggle, on ? "on" : "off");
        ToolTipService.SetToolTip(toggle, label);
        state.Text = problem ?? Texts.Get(on ? "WirelessMicOnAir" : "WirelessMicReady");
        state.FontSize = problem is null ? 26 : 17;
    }

    private void ShowLevel()
    {
        if (bar is null || barHost is null) return;
        bar.Width = Math.Max(0, barHost.ActualWidth * (relay?.Level ?? 0) / 100);
    }

    public override void Closed() => timer?.Stop(); // the microphone keeps playing
}
