using System.Diagnostics;
using System.IO.Compression;

namespace DBoard.Updater;

/// <summary>
/// DBoardUpdater.exe --zip &lt;update.zip&gt; --dir &lt;install folder&gt; [--wait &lt;pid&gt;] [--restart]
///
/// DBoard downloads and checks the update, copies this exe to %TEMP% and starts it there, then exits.
/// The updater waits until no DBoard process from the install folder is left (boards, tray, the crash
/// watchdog), replaces the files from the zip, and starts DBoard again.
/// If anything fails, the old files are put back.
/// </summary>
internal static class Program
{
    private const string Title = "DBoard 업데이트";
    private const string BackupFolderName = ".update-backup";

    [STAThread]
    private static int Main(string[] args)
    {
        string? zip = null, dir = null;
        int waitPid = 0;
        bool restart = false;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--zip" when i + 1 < args.Length: zip = args[++i]; break;
                case "--dir" when i + 1 < args.Length: dir = args[++i]; break;
                case "--wait" when i + 1 < args.Length: int.TryParse(args[++i], out waitPid); break;
                case "--restart": restart = true; break;
            }
        }

        if (zip is null || dir is null || !File.Exists(zip) || !Directory.Exists(dir))
        {
            Show("업데이트 파일이나 설치 폴더를 찾을 수 없어요.", error: true);
            return 2;
        }

        dir = Path.GetFullPath(dir);
        try
        {
            WaitFor(waitPid);
            CloseRunningDBoard(dir);
            Apply(zip, dir);
        }
        catch (Exception ex)
        {
            Show($"업데이트하지 못했어요. 이전 버전을 그대로 쓸 수 있어요.\n\n{ex.Message}", error: true);
            if (restart) StartDBoard(dir);
            return 1;
        }

        TryDelete(zip);
        if (restart) StartDBoard(dir);
        return 0;
    }

    private static void WaitFor(int pid)
    {
        if (pid <= 0) return;
        try
        {
            using var p = Process.GetProcessById(pid);
            p.WaitForExit(15000);
        }
        catch (ArgumentException)
        {
            // Already gone.
        }
    }

    /// <summary>Waits until no DBoard.exe from <paramref name="dir"/> is running. DBoard closes its boards and
    /// the tray before starting the updater; the crash watchdog quits by itself a few seconds later.
    /// Nothing is ended by force, so unsaved work is never lost.</summary>
    private static void CloseRunningDBoard(string dir)
    {
        string exe = Path.Combine(dir, "DBoard.exe");
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            bool running = false;
            foreach (var process in Process.GetProcessesByName("DBoard"))
            {
                using (process)
                {
                    string? path;
                    try { path = process.MainModule?.FileName; }
                    catch
                    {
                        bool exited;
                        try { exited = process.HasExited; } catch { exited = false; }
                        if (exited) continue;
                        throw new IOException("실행 중인 DBoard를 확인할 수 없습니다. 모든 창을 닫고 다시 시도하세요.");
                    }
                    if (path is not null && string.Equals(Path.GetFullPath(path), exe, StringComparison.OrdinalIgnoreCase))
                        running = true;
                }
            }

            if (!running) return;
            if (DateTime.UtcNow > deadline)
                throw new IOException("실행 중인 DBoard가 있습니다. 판서를 저장하고 모든 창을 닫은 뒤 다시 시도하세요.");
            Thread.Sleep(250);
        }
    }

    private static void Apply(string zipPath, string dir)
    {
        string root = dir.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string backup = Path.Combine(dir, BackupFolderName);
        if (Directory.Exists(backup)) Directory.Delete(backup, recursive: true);

        using var zip = ZipFile.OpenRead(zipPath);
        var files = zip.Entries.Where(e => !string.IsNullOrEmpty(e.Name)).ToList();
        if (!files.Any(e => string.Equals(e.FullName, "DBoard.exe", StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidDataException("업데이트 파일에 DBoard.exe가 없어요.");
        }

        var moved = new List<(string Target, string Saved)>();
        var written = new List<string>();
        try
        {
            foreach (var entry in files)
            {
                string target = Path.GetFullPath(Path.Combine(dir, entry.FullName));
                if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue; // "../" tricks
                if (target.StartsWith(Path.Combine(dir, BackupFolderName), StringComparison.OrdinalIgnoreCase)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);

                if (File.Exists(target))
                {
                    string saved = Path.Combine(backup, Path.GetRelativePath(dir, target));
                    Directory.CreateDirectory(Path.GetDirectoryName(saved)!);
                    Retry(() => File.Move(target, saved));
                    moved.Add((target, saved));
                }

                written.Add(target);
                Retry(() => entry.ExtractToFile(target, overwrite: true));
                File.SetLastWriteTime(target, entry.LastWriteTime.LocalDateTime);
            }
        }
        catch
        {
            // Put the old version back exactly as it was.
            foreach (var path in written) TryDelete(path);
            foreach (var (target, saved) in moved)
            {
                try { File.Move(saved, target, overwrite: true); } catch { }
            }

            throw;
        }

        try { Directory.Delete(backup, recursive: true); } catch { }
    }

    /// <summary>Antivirus scanners and Explorer thumbnails can hold a file for a moment.</summary>
    private static void Retry(Action action)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (IOException) when (attempt < 40)
            {
                Thread.Sleep(250);
            }
            catch (UnauthorizedAccessException) when (attempt < 8)
            {
                Thread.Sleep(250);
            }
        }
    }

    private static void StartDBoard(string dir)
    {
        try
        {
            Process.Start(new ProcessStartInfo(Path.Combine(dir, "DBoard.exe")) { UseShellExecute = false, WorkingDirectory = dir })?.Dispose();
        }
        catch (Exception ex)
        {
            Show($"DBoard를 다시 시작하지 못했어요.\n{ex.Message}", error: true);
        }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private static void Show(string text, bool error)
    {
        int split = text.IndexOf("\n\n", StringComparison.Ordinal);
        string headline = split > 0 ? text[..split] : text;
        string body = split > 0 ? text[(split + 2)..] : string.Empty;
        DBoard.ErrorDialog.Show(Title,headline,body,
            [new DBoard.ErrorDialog.Choice(1,"확인")],1,
            error ? DBoard.ErrorDialog.Kind.Error : DBoard.ErrorDialog.Kind.Information,topmost:true);
    }
}
