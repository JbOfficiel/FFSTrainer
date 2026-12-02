using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using FFSTrainer.Game;

namespace FFSTrainer;

public partial class MainWindow : Window
{
    static readonly (Cheat Cheat, string Name, string Detail)[] Labels =
    [
        (Cheat.Money, "Argent illimité", "1 000 000 $"),
        (Cheat.Popularity, "Popularité maximale", "Toujours au maximum"),
        (Cheat.Stock, "Stocks illimités", "Les contenants ne se vident plus"),
        (Cheat.InstantCook, "Cuisson instantanée", "Parfait dès le début de la cuisson"),
        (Cheat.NoBurn, "Anti-brûlure", "La cuisson s'arrête au point parfait"),
        (Cheat.Patience, "Patience infinie", "Salle, drive et commandes en ligne"),
        (Cheat.Xp, "XP multipliée", "Multiplie chaque gain normal"),
        (Cheat.FreeShop, "Achats gratuits", "Marché et rénovations"),
        (Cheat.Syrup, "Sirops illimités", "Les poches installées restent pleines"),
        (Cheat.Temperature, "Températures parfaites", "Boissons, glaces, café, lait et frites"),
        (Cheat.PerfectOrders, "Commandes parfaites", "Note et paiement complets, sans plainte"),
        (Cheat.Clean, "Restaurant propre", "Tables et poubelles restent propres"),
        (Cheat.CleanOil, "Huile propre", "La contamination reste à 0"),
    ];
    static readonly TimeSpan CheckInterval = TimeSpan.FromMinutes(30);

    readonly DispatcherTimer updateTimer = new() { Interval = CheckInterval };
    readonly Dictionary<Cheat, (ToggleButton Button, TextBlock Detail, string Text)> cards = [];
    Engine engine = new();
    HotKeys? hotKeys;
    Version? rejected;
    bool updating, updatePending, stopped, closing, draggingXp;

    public MainWindow()
    {
        InitializeComponent();
        VersionText.Text = $"Version {Program.CurrentVersion}";
        foreach (var (cheat, name, text) in Labels) AddCard(cheat, name, text);
        // Each new value is a write in the game: while the thumb is dragged, only the final one is sent.
        XpSlider.ValueChanged += (_, _) =>
        {
            XpText.Text = $"×{XpSlider.Value:0}";
            if (!draggingXp) SendState();
        };
        XpSlider.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) => draggingXp = true));
        XpSlider.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) =>
        {
            draggingXp = false;
            SendState();
        }));
        updateTimer.Tick += async (_, _) => await UpdateAsync();
        engine.Changed += OnEngineChanged;
        ContentRendered += async (_, _) => await StartAsync();
        Closed += (_, _) => { hotKeys?.Dispose(); engine.Dispose(); };
    }

    void AddCard(Cheat cheat, string name, string text)
    {
        var detail = new TextBlock { Text = text, Foreground = Brush(0x8B92A5), FontSize = 12, TextWrapping = TextWrapping.Wrap };
        var key = HotKeys.Map.First(m => m.Cheat == cheat).Label;
        var content = new StackPanel();
        content.Children.Add(new TextBlock { Text = $"{name}   [{key}]", FontSize = 14, FontWeight = FontWeights.SemiBold });
        content.Children.Add(detail);
        var button = new ToggleButton { Style = (Style)FindResource("Card"), Content = content };
        button.Checked += (_, _) => SendState();
        button.Unchecked += (_, _) => SendState();
        cards[cheat] = (button, detail, text);
        Cards.Children.Add(button);
    }

    static SolidColorBrush Brush(int rgb) => new(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));

    void SendState()
    {
        engine.Request(new CheatState
        {
            On = [.. cards.Where(c => c.Value.Button.IsChecked == true).Select(c => c.Key)],
            XpFactor = (int)XpSlider.Value,
        });
        Refresh();
    }

    void OnEngineChanged() => Dispatcher.BeginInvoke(Refresh);

    void Refresh()
    {
        (GameText.Text, var color) = engine.Status switch
        {
            EngineStatus.GameClosed => ("Jeu fermé", 0x5B6273),
            EngineStatus.Searching => ("Démarrage du jeu", 0xF2A33A),
            EngineStatus.NotInRestaurant => ("Chargez votre restaurant", 0xF2A33A),
            EngineStatus.Multiplayer => ("Multijoueur : cheats suspendus", 0xE5604D),
            EngineStatus.Ready => ("Partie solo détectée", 0x4CC38A),
            _ => ("Erreur : " + engine.Message, 0xE5604D),
        };
        GameDot.Fill = Brush(color);
        foreach (var (cheat, (button, detail, text)) in cards)
        {
            var on = button.IsChecked == true;
            var waiting = on && !engine.Active.Contains(cheat);
            detail.Text = engine.Errors.TryGetValue(cheat, out var error) && engine.Status == EngineStatus.Ready ? "Indisponible : " + error
                : waiting ? "En attente de la partie" : on ? "Actif. " + text : text;
        }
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
        StartHotKeys();
        updateTimer.Start();
        await UpdateAsync();
    }

    void StartHotKeys() => hotKeys = new HotKeys(new WindowInteropHelper(this).Handle,
        cheat => cards[cheat].Button.IsChecked = cards[cheat].Button.IsChecked != true);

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
            // Replacing the trainer switches the cheats off: wait until none is in use.
            if (engine.Active.Count > 0)
            {
                UpdateText.Text = $"La version {release.Version} sera installée quand les cheats seront désactivés";
                if (!updatePending) WaitThenUpdate();
                return;
            }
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
            hotKeys?.Dispose();
            hotKeys = null;
            stopped = true;
            await Task.Run(engine.Dispose);
            if (await Task.Run(() => Updater.SwapAndStart(Program.InstalledExe, fresh)))
            {
                Log.Write($"Version {release.Version} en place, arrêt de {Program.CurrentVersion}");
                closing = true;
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
            if (stopped && !closing)
            {
                stopped = false;
                engine = new Engine();
                engine.Changed += OnEngineChanged;
                StartHotKeys();
                SendState();
            }
        }
    }

    async void WaitThenUpdate()
    {
        updatePending = true;
        while (engine.Active.Count > 0) await Task.Delay(2000);
        updatePending = false;
        await UpdateAsync();
    }
}
