using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace FFSTrainer.Game;

public enum EngineStatus { GameClosed, Searching, NotInRestaurant, Multiplayer, Ready, Failed }

/// <summary>Keeps the game's bytecode in line with the requested cheats, and restores it when they are off.</summary>
public sealed class Engine : IDisposable
{
    internal sealed class Target
    {
        public required Site Site;
        public ulong Function, Address;
        public byte[] Original = [];
        public byte[] Current = [];
        public SiteContext? Context;
        public string? Error;
    }

    sealed record JournalEntry(ulong Address, string Original, string Patched);
    sealed record Journal(int Pid, long Start, List<JournalEntry> Entries);

    const string GameStateClass = "/Game/Blueprints/GameMode/GameState/BP_BakeryGameState_Ingame.BP_BakeryGameState_Ingame_C";
    static readonly string JournalPath = Path.Combine(Path.GetDirectoryName(Log.Path)!, "journal.json");

    readonly Thread thread;
    readonly ManualResetEventSlim wake = new();
    readonly object gate = new();
    CheatState wanted = new();
    volatile bool stopping;

    GameProcess? game;
    UnrealWorld? world;
    Dictionary<string, ulong> objects = [];
    List<Target> targets = [];
    ulong stateClass, gameState, knownState;
    DateTime nextScan, nextStateScan;
    readonly HashSet<Cheat> seeded = [];

    public EngineStatus Status { get; private set; } = EngineStatus.GameClosed;
    public string Message { get; private set; } = "";
    public IReadOnlyDictionary<Cheat, string> Errors { get; private set; } = new Dictionary<Cheat, string>();
    public IReadOnlySet<Cheat> Active { get; private set; } = new HashSet<Cheat>();
    public event Action? Changed;

    public Engine()
    {
        thread = new Thread(Run) { IsBackground = true, Name = "Engine" };
        thread.Start();
    }

    public void Request(CheatState state)
    {
        lock (gate) wanted = state;
        wake.Set();
    }

    void Run()
    {
        while (!stopping)
        {
            try { Step(); }
            catch (Exception ex)
            {
                Set(EngineStatus.Failed, ex.Message);
                Log.Write("Moteur : " + ex.Message);
                Detach(true);
                wake.Wait(3000);
            }
            wake.Wait(500);
            wake.Reset();
        }
        Detach(true);
    }

    void Step()
    {
        if (game == null || game.HasExited)
        {
            Detach(false);
            var process = Process.GetProcessesByName(GameProcess.ProcessName).FirstOrDefault();
            if (process == null || DateTime.Now - process.StartTime < TimeSpan.FromSeconds(20))
            {
                process?.Dispose();
                Set(process == null ? EngineStatus.GameClosed : EngineStatus.Searching);
                return;
            }
            game = new GameProcess(process);
            RestoreJournal(game);
            world = new UnrealWorld(game);
            Log.Write($"Jeu détecté (processus {game.Id})");
        }
        if (objects.Count == 0 || targets.Any(t => t.Function == 0 || (t.Address != 0 && !StillValid(t))))
        {
            if (DateTime.Now >= nextScan) Scan();
        }
        FindGameState();
        CheatState state;
        lock (gate) state = wanted;

        var players = gameState == 0 ? 0 : (int)game.U32(gameState + (ulong)world!.Property(stateClass, "PlayerArray").Offset + 8);
        var status = gameState == 0 ? EngineStatus.NotInRestaurant : players == 1 ? EngineStatus.Ready : EngineStatus.Multiplayer;
        var effective = status == EngineStatus.Ready ? state : new CheatState();
        Apply(effective);
        if (status == EngineStatus.Ready) Seed(effective);
        Set(status);
    }

    bool StillValid(Target t)
    {
        var (address, length) = world!.Script(t.Function);
        return address + (ulong)t.Site.Offset == t.Address && length >= t.Site.Offset + t.Site.Length;
    }

    void Scan()
    {
        nextScan = DateTime.Now.AddSeconds(10);
        var found = Index(world!);
        objects = found;
        found.TryGetValue(GameStateClass, out stateClass);
        targets = [.. Sites.All.Select(site => Prepare(site, targets.FirstOrDefault(t => t.Site == site)))];
        Errors = targets.Where(t => t.Error != null).SelectMany(t => t.Site.Cheats.Select(c => (c, t.Error!)))
            .GroupBy(e => e.c).ToDictionary(g => g.Key, g => g.First().Item2);
        foreach (var t in targets.Where(t => t.Error != null)) Log.Write($"{t.Site.Function}@{t.Site.Offset} : {t.Error}");
    }

    /// <summary>Addresses of functions and classes by full name, and of game functions by "package|function".</summary>
    public static Dictionary<string, ulong> Index(UnrealWorld world)
    {
        // Unreal names ignore case, and the case they are shown with can vary between runs.
        var found = new Dictionary<string, ulong>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in world.Objects())
        {
            var type = world.ObjectName(entry.Class);
            if (type is not ("Function" or "Class" or "BlueprintGeneratedClass" or "WidgetBlueprintGeneratedClass")) continue;
            var name = world.FullName(entry.Address);
            found.TryAdd(name, entry.Address);
            if (type == "Function" && name.StartsWith("/Game/", StringComparison.OrdinalIgnoreCase))
            {
                // "package|function", whatever the generated class is called.
                var parts = name.Split('.');
                if (parts.Length == 3) found.TryAdd(parts[0] + "|" + parts[2], entry.Address);
            }
        }
        return found;
    }

    Target Prepare(Site site, Target? previous)
    {
        if (previous is { Function: not 0, Error: null } && StillValid(previous)
            && objects.TryGetValue(site.Function, out var same) && same == previous.Function) return previous;
        return Check(site, game!, world!, objects);
    }

    /// <summary>Reads a site, compares it with the expected code and builds every variant. Writes nothing.</summary>
    internal static Target Check(Site site, GameProcess game, UnrealWorld world, Dictionary<string, ulong> objects)
    {
        var target = new Target { Site = site };
        if (!objects.TryGetValue(site.Function, out target.Function))
        {
            target.Error = "non chargé par le jeu pour l'instant";
            return target;
        }
        var (address, length) = world.Script(target.Function);
        var script = length is > 0 and < 1_000_000 ? game.Read(address, length) : null;
        if (script == null || script[^1] != 0x53 || site.Offset + site.Length > length
            || site.Expected.Any(e => !Pattern.Matches(Slice(script, e.Offset, e.Pattern), e.Pattern)))
        {
            target.Error = "code du jeu différent de celui attendu (jeu mis à jour ?)";
            return target;
        }
        target.Address = address + (ulong)site.Offset;
        target.Original = target.Current = script.AsSpan(site.Offset, site.Length).ToArray();
        var owner = world.Describe(target.Function)!.Value.Outer;
        target.Context = new SiteContext(script, owner, world, name =>
            objects.TryGetValue(name, out var found) ? found : throw new InvalidOperationException($"{name} introuvable"));
        try
        {
            // Build every combination once, so that a missing dependency shows up before anything is written.
            for (var mask = 1; mask < 1 << site.Cheats.Length; mask++)
            {
                var on = site.Cheats.Where((_, i) => (mask >> i & 1) != 0).ToHashSet();
                var code = site.Build(target.Context, new CheatState { On = on });
                if (code == null || code.Length != site.Length) throw new InvalidOperationException("modification de taille incorrecte");
            }
        }
        catch (Exception ex) { target.Error = ex.Message; }
        return target;
    }

    static ReadOnlySpan<byte> Slice(byte[] script, int offset, string pattern)
    {
        var length = pattern.Split(' ', StringSplitOptions.RemoveEmptyEntries).Sum(t => t switch
        {
            "P" or "N" or "U" or "?" => t == "P" ? 8 : t == "N" ? 12 : t == "U" ? 4 : 1,
            _ => t.StartsWith("i:") ? 4 : t.StartsWith("d:") ? 8 : t.Length / 2,
        });
        return offset + length <= script.Length ? script.AsSpan(offset, length) : [];
    }

    void FindGameState()
    {
        if (stateClass == 0) { gameState = 0; return; }
        if (gameState != 0 && world!.Describe(gameState) is { } e && e.Class == stateClass && IsAlive(gameState)) return;
        gameState = 0;
        if (DateTime.Now < nextStateScan) return;
        nextStateScan = DateTime.Now.AddSeconds(2);
        foreach (var entry in world!.Objects())
            if (entry.Class == stateClass && !world.Name(entry.Name).StartsWith("Default__", StringComparison.OrdinalIgnoreCase) && IsAlive(entry.Address))
                gameState = entry.Address;
        if (gameState != knownState) seeded.Clear();
        knownState = gameState;
    }

    // A game state being destroyed has bActorIsBeingDestroyed or no player left; its world is then torn down.
    bool IsAlive(ulong state) => game!.U64(state + (ulong)world!.Property(stateClass, "PlayerArray").Offset) != 0;

    void Apply(CheatState state)
    {
        // A cheat made of several sites is applied entirely or not at all.
        var broken = targets.Where(t => t.Error != null).SelectMany(t => t.Site.Cheats).ToHashSet();
        var usable = new CheatState { On = [.. state.On.Where(c => !broken.Contains(c))], XpFactor = state.XpFactor };
        var writes = new List<(Target Target, byte[] Code)>();
        foreach (var t in targets.Where(t => t.Error == null))
        {
            var code = t.Site.Build(t.Context!, usable) ?? t.Original;
            if (!code.AsSpan().SequenceEqual(t.Current)) writes.Add((t, code));
        }
        if (writes.Count > 0)
        {
            var failures = new List<Target>();
            SaveJournal(writes);
            game!.WhileSuspended(() =>
            {
                foreach (var (t, code) in writes)
                {
                    // Nothing is written unless memory still holds exactly what we last saw there.
                    if (!StillValid(t) || game.Read(t.Address, t.Current.Length) is not { } now || !now.AsSpan().SequenceEqual(t.Current))
                        failures.Add(t);
                    else if (game.Write(t.Address, code)) t.Current = code;
                    else failures.Add(t);
                }
            });
            SaveJournal([]);
            foreach (var t in failures)
            {
                // Dropping the target switches off, at the next step, every cheat that depends on it.
                t.Error = "écriture refusée";
                Log.Write($"Écriture refusée : {t.Site.Function}");
            }
            Log.Write($"{writes.Count - failures.Count} modification(s) écrite(s). Actifs : {string.Join(", ", usable.On)}");
        }
        Active = usable.On;
    }

    /// <summary>Gives the value of money and popularity once, when the cheat is switched on.</summary>
    void Seed(CheatState state)
    {
        foreach (var (cheat, name, value) in new[] { (Cheat.Money, "RestaurantMoney", 1_000_000.0), (Cheat.Popularity, "RestaurantPopularity", 1.0) })
        {
            if (!Active.Contains(cheat)) { seeded.Remove(cheat); continue; }
            if (seeded.Add(cheat))
                game!.Write(gameState + (ulong)world!.Property(stateClass, name).Offset, BitConverter.GetBytes(value));
        }
    }

    // The journal lets a restarted trainer put the original code back if it was killed while cheats were on.
    void SaveJournal(List<(Target Target, byte[] Code)> pending)
    {
        var entries = targets.Where(t => !t.Current.AsSpan().SequenceEqual(t.Original))
            .Select(t => new JournalEntry(t.Address, Convert.ToHexString(t.Original), Convert.ToHexString(t.Current)))
            .Concat(pending.Select(p => new JournalEntry(p.Target.Address, Convert.ToHexString(p.Target.Original), Convert.ToHexString(p.Code))))
            .ToList();
        File.WriteAllText(JournalPath, JsonSerializer.Serialize(new Journal(game!.Id, game.StartTime, entries)));
    }

    static void RestoreJournal(GameProcess game)
    {
        if (!File.Exists(JournalPath)) return;
        var journal = JsonSerializer.Deserialize<Journal>(File.ReadAllText(JournalPath));
        if (journal != null && journal.Pid == game.Id && journal.Start == game.StartTime && journal.Entries.Count > 0)
            game.WhileSuspended(() =>
            {
                foreach (var e in journal.Entries)
                {
                    var patched = Convert.FromHexString(e.Patched);
                    if (game.Read(e.Address, patched.Length) is { } now && now.AsSpan().SequenceEqual(patched))
                        game.Write(e.Address, Convert.FromHexString(e.Original));
                }
            });
        File.Delete(JournalPath);
    }

    void Detach(bool restore)
    {
        if (game != null && restore && !game.HasExited)
        {
            try { Apply(new CheatState()); }
            catch (Exception ex) { Log.Write("Restauration : " + ex.Message); }
        }
        game?.Dispose();
        game = null;
        world = null;
        objects = [];
        targets = [];
        stateClass = gameState = 0;
        seeded.Clear();
        Active = new HashSet<Cheat>();
    }

    void Set(EngineStatus status, string message = "")
    {
        Status = status;
        Message = message;
        Changed?.Invoke();
    }

    public void Dispose()
    {
        stopping = true;
        wake.Set();
        thread.Join(5000);
    }
}
