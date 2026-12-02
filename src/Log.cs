using System.IO;

namespace FFSTrainer;

public static class Log
{
    public static string Path { get; } = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FFSTrainer", "trainer.log");

    /// <summary>Two versions write here at once during an update, hence the cross-process lock.</summary>
    public static void Write(string message)
    {
        using var gate = new Mutex(false, "FFSTrainer.Log");
        var owned = false;
        try
        {
            try { owned = gate.WaitOne(1000); }
            catch (AbandonedMutexException) { owned = true; }
            if (!owned) return;
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            File.AppendAllText(Path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{Environment.ProcessId}] {message}{Environment.NewLine}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A log line must never interrupt an update.
        }
        finally
        {
            if (owned) gate.ReleaseMutex();
        }
    }
}
