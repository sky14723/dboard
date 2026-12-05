using System.IO;
using System.IO.Pipes;
using System.Security.Principal;

namespace DBoard;

internal enum BoardMode : byte { Keyboard = 1, Touch, Camera }

internal static class BoardModes
{
    public static string GetTitle(BoardMode mode) => mode switch
    {
        BoardMode.Keyboard => "키보드 판서",
        BoardMode.Touch => "터치 판서",
        BoardMode.Camera => "디지털 실물화상기",
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    public static bool TryParse(string value, out BoardMode mode) =>
        Enum.TryParse(value, out mode) && Enum.IsDefined(mode);
}

internal static class TrayCommands
{
    private static readonly string Instance = $"DBoard.{SessionId()}.{UserSid()}";

    public static string MutexName => $"Local\\{Instance}";
    private static string PipeName => Instance;

    public static async Task<bool> SendAsync(BoardMode? mode)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(timeout.Token);
            byte[] message = [mode is BoardMode selected ? (byte)selected : (byte)0];
            await pipe.WriteAsync(message, timeout.Token);
            await pipe.ReadExactlyAsync(message, timeout.Token);
            return message[0] == 1;
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static async Task ListenAsync(Func<BoardMode?, Task> dispatch, CancellationToken stop)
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
                var mode = (BoardMode)message[0];
                bool valid = message[0] == 0 || Enum.IsDefined(mode);
                if (valid)
                    await dispatch(message[0] == 0 ? null : mode);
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

    private static string UserSid()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return identity.User?.Value ?? throw new InvalidOperationException("Windows 사용자 SID를 확인할 수 없습니다.");
    }
}
