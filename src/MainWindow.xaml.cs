using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace FFSTrainer;

public partial class MainWindow : Window
{
    static readonly TimeSpan CheckInterval = TimeSpan.FromMinutes(30);
    readonly DispatcherTimer gameTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    readonly DispatcherTimer updateTimer = new() { Interval = CheckInterval };
    Version? rejected;
    bool updating;

    public MainWindow()
    {
        InitializeComponent();
        VersionText.Text = $"Version {Program.CurrentVersion}";
        gameTimer.Tick += (_, _) => RefreshGame();
        updateTimer.Tick += async (_, _) => await UpdateAsync();
        ContentRendered += async (_, _) => await StartAsync();
    }

    async Task StartAsync()
    {
        if (Program.ReadyEvent is { } name)
        {
            using (var ready = EventWaitHandle.OpenExisting(name)) ready.Set();
            Log.Write($"Version {Program.CurrentVersion} : démarrage confirmé");
            if (!Program.AcquireInstance(TimeSpan.FromSeconds(15))) Log.Write("L'ancienne version n'a pas libéré l'instance");
        }
        DeletePrevious();
        RefreshGame();
        gameTimer.Start();
        updateTimer.Start();
        await UpdateAsync();
    }

    static void DeletePrevious()
    {
        var leftovers = Directory.GetFiles(Program.InstallDirectory, "*.bad")
            .Append(Program.InstalledExe + ".old").Append(Program.InstalledExe + ".new");
        foreach (var file in leftovers)
        {
            try { File.Delete(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Write($"{Path.GetFileName(file)} sera supprimé au prochain démarrage : {ex.Message}");
            }
        }
    }

    void RefreshGame()
    {
        var processes = Process.GetProcessesByName("ProjectBakery-Win64-Shipping");
        var running = processes.Length > 0;
        foreach (var p in processes) p.Dispose();
        GameDot.Fill = new SolidColorBrush(running ? Color.FromRgb(0x4C, 0xC3, 0x8A) : Color.FromRgb(0x5B, 0x62, 0x73));
        GameText.Text = running ? "Fast Food Simulator est lancé" : "Fast Food Simulator n'est pas lancé";
    }

    async Task UpdateAsync()
    {
        if (updating) return;
        updating = true;
        try
        {
            UpdateText.Text = "Recherche de mises à jour";
            var release = await Updater.FetchLatestAsync();
            if (release == null || release.Version <= Program.CurrentVersion)
            {
                UpdateText.Text = $"À jour. Vérifié à {DateTime.Now:HH:mm}";
                Log.Write($"À jour (dernière version : {release?.Version.ToString() ?? "aucune"})");
                return;
            }
            if (release.Version == rejected) return;
            Log.Write($"Mise à jour {Program.CurrentVersion} vers {release.Version} : téléchargement");
            UpdateText.Text = $"Téléchargement de la version {release.Version}";
            UpdateBar.Visibility = Visibility.Visible;
            var fresh = Program.InstalledExe + ".new";
            await Task.Run(async () =>
            {
                await Updater.DownloadAsync(release, fresh, v => Dispatcher.BeginInvoke(() => UpdateBar.Value = v));
                Updater.Verify(release, fresh);
            });
            Log.Write($"Version {release.Version} vérifiée (SHA-256 {release.Sha256})");
            UpdateText.Text = $"Installation de la version {release.Version}";
            if (await Task.Run(() => Updater.SwapAndStart(Program.InstalledExe, fresh)))
            {
                Log.Write($"Version {release.Version} en place, arrêt de {Program.CurrentVersion}");
                Application.Current.Shutdown();
                return;
            }
            rejected = release.Version;
            UpdateText.Text = $"La version {release.Version} n'a pas démarré. Version {Program.CurrentVersion} restaurée.";
        }
        catch (Exception ex)
        {
            Log.Write("Mise à jour impossible : " + ex.Message);
            UpdateText.Text = "Mise à jour impossible : " + ex.Message;
        }
        finally
        {
            UpdateBar.Visibility = Visibility.Hidden;
            updating = false;
        }
    }
}
