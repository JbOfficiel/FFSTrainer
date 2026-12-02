using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;

namespace FFSTrainer;

public static class Program
{
    public static string InstallDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "FFSTrainer");
    public static string InstalledExe { get; } = Path.Combine(InstallDirectory, Updater.AssetName);
    public static Version CurrentVersion { get; } = Updater.Normalize(Assembly.GetExecutingAssembly().GetName().Version!);
    public static string? ReadyEvent { get; private set; }

    static Mutex? mutex;

    [STAThread]
    public static void Main(string[] args)
    {
        try
        {
            if (!string.Equals(Environment.ProcessPath, InstalledExe, StringComparison.OrdinalIgnoreCase))
            {
                Install();
                return;
            }
            if (args.Length == 2 && args[0] == "--updated") ReadyEvent = args[1];
            // After an update, the previous version still holds the mutex until it sees our confirmation.
            if (ReadyEvent == null && !AcquireInstance(TimeSpan.Zero)) return;
            Log.Write($"Démarrage {CurrentVersion}{(ReadyEvent == null ? "" : " après mise à jour")}");
            var app = new Application();
            app.DispatcherUnhandledException += (_, e) => Log.Write("Erreur : " + e.Exception);
            app.Run(new MainWindow());
        }
        catch (Exception ex)
        {
            Log.Write("Erreur fatale : " + ex);
            MessageBox.Show(ex.Message, "FFS Trainer", MessageBoxButton.OK, MessageBoxImage.Error);
            Environment.ExitCode = 1;
        }
    }

    public static bool AcquireInstance(TimeSpan wait)
    {
        mutex = new Mutex(false, "FFSTrainer.Instance");
        try { return mutex.WaitOne(wait); }
        catch (AbandonedMutexException) { return true; }
    }

    static void Install()
    {
        Directory.CreateDirectory(InstallDirectory);
        var installed = File.Exists(InstalledExe) ? FileVersionInfo.GetVersionInfo(InstalledExe) : null;
        if (installed == null || new Version(installed.FileMajorPart, installed.FileMinorPart, installed.FileBuildPart) < CurrentVersion)
        {
            var temp = InstalledExe + ".install";
            File.Copy(Environment.ProcessPath!, temp, true);
            if (File.Exists(InstalledExe))
            {
                File.Delete(InstalledExe + ".old");
                File.Move(InstalledExe, InstalledExe + ".old");
            }
            File.Move(temp, InstalledExe);
            Log.Write($"Installation de {CurrentVersion} dans {InstallDirectory}");
        }
        CreateShortcut();
        Process.Start(new ProcessStartInfo(InstalledExe) { UseShellExecute = false, WorkingDirectory = InstallDirectory });
    }

    static void CreateShortcut()
    {
        var link = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "FFS Trainer.lnk");
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
        dynamic shortcut = shell.CreateShortcut(link);
        shortcut.TargetPath = InstalledExe;
        shortcut.WorkingDirectory = InstallDirectory;
        shortcut.Save();
    }
}
