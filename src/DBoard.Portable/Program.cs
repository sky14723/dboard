using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;

namespace DBoard.Portable;

/// <summary>
/// DBoard as one exe: the first run unpacks DBoard into a "DBoard" folder beside this exe (with its Data folder,
/// so nothing goes into the registry or the user's profile) and starts it; later runs start it at once.
/// A newer exe unpacks again over an older folder; a folder DBoard has already updated to a newer version is left as it is.
/// </summary>
internal static class Program
{
    private const string Title = "DBoard 포터블";

    [STAThread]
    private static int Main(string[] args)
    {
        string folder = Path.Combine(AppContext.BaseDirectory, "DBoard");
        string exe = Path.Combine(folder, "DBoard.exe");
        try
        {
            if (NeedsUnpacking(exe)) Unpack(folder);
            var start = new ProcessStartInfo(exe) { WorkingDirectory = folder, UseShellExecute = false };
            foreach (string arg in args) start.ArgumentList.Add(arg);
            Process.Start(start);
            return 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or System.ComponentModel.Win32Exception)
        {
            Show($"DBoard를 풀거나 실행하지 못했어요. 쓰기가 되는 폴더(USB, 바탕 화면 등)에 이 파일을 두고 다시 실행해 주세요.\n\n{error.Message}");
            return 1;
        }
    }

    private static Version Own => Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0);

    private static bool NeedsUnpacking(string exe)
    {
        if (!File.Exists(exe)) return true;
        var info = FileVersionInfo.GetVersionInfo(exe);
        var unpacked = new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart);
        var own = Own;
        return unpacked < new Version(own.Major, own.Minor, Math.Max(0, own.Build));
    }

    private static void Unpack(string folder)
    {
        using var zip = Assembly.GetExecutingAssembly().GetManifestResourceStream("DBoard.zip")
            ?? throw new InvalidDataException("이 실행 파일에 DBoard가 들어 있지 않아요.");
        using var archive = new ZipArchive(zip, ZipArchiveMode.Read);
        string root = Path.GetFullPath(folder) + Path.DirectorySeparatorChar;
        foreach (var entry in archive.Entries)
        {
            string target = Path.GetFullPath(Path.Combine(folder, entry.FullName));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue; // nothing outside the folder
            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\')) { Directory.CreateDirectory(target); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, overwrite: true);
        }
    }

    private static void Show(string text) =>
        DBoard.ErrorDialog.Show(Title, "DBoard를 시작하지 못했어요", text,
            [new DBoard.ErrorDialog.Choice(1, "확인")], 1, DBoard.ErrorDialog.Kind.Error, topmost: true);
}
