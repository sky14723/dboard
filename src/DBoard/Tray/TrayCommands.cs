using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Security.Principal;

namespace DBoard;

internal enum BoardMode : byte { Keyboard = 1, Touch, Camera, Lesson, Classroom }

internal static class BoardModes
{
    public static string GetWindowTitle(BoardMode mode) => $"DBoard · {GetTitle(mode)}";
    public static string TimerWindowTitle => $"DBoard · {Texts.Get("Timer")}";

    public static string GetTitle(BoardMode mode) => mode switch
    {
        BoardMode.Keyboard => Texts.Get("Keyboard"),
        BoardMode.Touch => Texts.Get("Touch"),
        BoardMode.Camera => Texts.Get("Camera"),
        BoardMode.Lesson => Texts.Get("Lesson"),
        BoardMode.Classroom => Texts.Get("Classroom"),
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    public static bool TryParse(string value, out BoardMode mode) =>
        Enum.TryParse(value, out mode) && Enum.IsDefined(mode);
}

internal static partial class TrayCommands
{
    private static readonly string Instance = $"DBoard.{SessionId()}.{UserSid()}";

    public static string MutexName => $"Local\\{Instance}";
    private static string PipeName => Instance;

    /// <summary>Pipe message for "open the update window" ("DBoard.exe --update" while the tray runs).</summary>
    public const byte OpenUpdate = 0xFF;
    /// <summary>Pipe message for "exit like the tray menu's Exit" ("DBoard.exe --quit", used by the installer).</summary>
    public const byte Quit = 0xFE;
    /// <summary>Pipe message for "show the document camera as a small window beside the board" (board's camera button).</summary>
    public const byte CameraBeside = 0xFD;
    /// <summary>Pipe message for "open the number magnet board over this screen" (classroom screens and the board).</summary>
    public const byte NumberBoard = 0xFC;

    public static Task<bool> SendAsync(BoardMode? mode) => SendAsync(mode is BoardMode selected ? (byte)selected : (byte)0);

    public static async Task<bool> SendAsync(byte command)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(timeout.Token);
            if (GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint processId))
                ModeWindows.GrantActivation(processId);
            byte[] message = [command];
            await pipe.WriteAsync(message, timeout.Token);
            await pipe.ReadExactlyAsync(message, timeout.Token);
            return message[0] == 1;
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static async Task ListenAsync(Func<byte, Task> dispatch, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            using var pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.WaitForConnectionAsync(stop);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            try
            {
                byte[] message = new byte[1];
                await pipe.ReadExactlyAsync(message, timeout.Token);
                byte command = message[0];
                bool valid = command is 0 or OpenUpdate or Quit or CameraBeside or NumberBoard || ClassTools.IsCommand(command) || Enum.IsDefined((BoardMode)command);
                if (valid)
                    await dispatch(command);
                message[0] = valid ? (byte)1 : (byte)0;
                await pipe.WriteAsync(message, timeout.Token);
            }
            catch (Exception error) when (error is IOException or OperationCanceledException)
            {
                // An interrupted client must not stop the listener.
            }
        }
    }

    private static int SessionId()
    {
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        return process.SessionId;
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);

    private static string UserSid()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return identity.User?.Value ?? throw new InvalidOperationException(Texts.Get("CannotGetSid"));
    }
}
