using System.Diagnostics;
using FFSTrainer.Game;

/// <summary>Checks every modification against the running game, without writing anything.</summary>
static class Verify
{
    /// <summary>Writes every modification, reads it back, then restores the original code. For use at the main menu.</summary>
    public static int RoundTrip()
    {
        var process = Process.GetProcessesByName(GameProcess.ProcessName).First();
        using var game = new GameProcess(process);
        var world = new UnrealWorld(game);
        var objects = Engine.Index(world);
        var type = objects["/Game/Blueprints/GameMode/GameState/BP_BakeryGameState_Ingame.BP_BakeryGameState_Ingame_C"];
        if (world.Objects().Any(o => o.Class == type && !world.Name(o.Name).StartsWith("Default__", StringComparison.OrdinalIgnoreCase)))
        {
            Console.WriteLine("Un restaurant est chargé : test refusé.");
            return 1;
        }
        var all = new CheatState { On = [.. Enum.GetValues<Cheat>()] };
        var targets = Sites.All.Select(s => Engine.Check(s, game, world, objects)).Where(t => t.Error == null).ToList();
        int written = 0, restored = 0;
        game.WhileSuspended(() =>
        {
            foreach (var t in targets)
            {
                var code = t.Site.Build(t.Context!, all)!;
                if (game.Write(t.Address, code) && game.Read(t.Address, code.Length)!.AsSpan().SequenceEqual(code)) written++;
            }
        });
        Thread.Sleep(3000);
        game.WhileSuspended(() =>
        {
            foreach (var t in targets)
                if (game.Write(t.Address, t.Original) && game.Read(t.Address, t.Original.Length)!.AsSpan().SequenceEqual(t.Original)) restored++;
        });
        Thread.Sleep(3000);
        Console.WriteLine($"{targets.Count} sites, {written} écrits, {restored} restaurés, jeu {(game.HasExited ? "ARRÊTÉ" : "toujours actif")}");
        return written == targets.Count && restored == targets.Count && !game.HasExited ? 0 : 1;
    }

    /// <summary>Shows, read-only, the hired staff, the number of players, and the cooking thresholds staff rely on.</summary>
    public static int Staff()
    {
        using var game = new GameProcess(Process.GetProcessesByName(GameProcess.ProcessName).First(), readOnly: true);
        var world = new UnrealWorld(game);
        string[] thresholds = ["DoneAt", "BurnAt", "FryTarget", "CheeseAt", "MeltDone", "MinDone", "MaxDone"];
        foreach (var o in world.Objects())
        {
            var type = world.ObjectName(o.Class);
            var isDefault = world.Name(o.Name).StartsWith("Default__", StringComparison.OrdinalIgnoreCase);
            if (!type.EndsWith("_C")) continue;
            if (type.StartsWith("BP_Player_AI_"))
            {
                if (!isDefault) { Console.WriteLine($"employé {type}"); continue; }
                foreach (var name in thresholds)
                {
                    try { Console.WriteLine($"{type} {name} = {BitConverter.ToDouble(game.Read(o.Address + (ulong)world.Property(o.Class, name).Offset, 8)!)}"); }
                    catch (InvalidOperationException) { }
                }
            }
            else if (type == "BP_BakeryGameState_Ingame_C" && !isDefault)
                Console.WriteLine($"joueurs {game.U32(o.Address + (ulong)world.Property(o.Class, "PlayerArray").Offset + 8)}");
        }
        return 0;
    }

    public static int Run()
    {
        var process = Process.GetProcessesByName(GameProcess.ProcessName).FirstOrDefault();
        if (process == null) { Console.WriteLine("Le jeu n'est pas lancé."); return 1; }
        using var game = new GameProcess(process, readOnly: true);
        var world = new UnrealWorld(game);
        var objects = Engine.Index(world);
        Console.WriteLine($"{objects.Count} objets indexés");
        var failures = 0;
        foreach (var site in Sites.All)
        {
            var target = Engine.Check(site, game, world, objects);
            if (target.Error == null)
            {
                var (start, size) = world.Script(target.Function);
                var script = game.Read(start, size)!;
                for (var mask = 1; mask < 1 << site.Cheats.Length; mask++)
                {
                    var on = site.Cheats.Where((_, i) => (mask >> i & 1) != 0).ToHashSet();
                    target.Error ??= Decoder.Problem(script, site.Offset, site.Build(target.Context!, new CheatState { On = on })!);
                }
            }
            // A site that is already modified by a running trainer can still have its new code decoded.
            if (target.Error != null && target.Function != 0)
            {
                var (start, size) = world.Script(target.Function);
                var script = game.Read(start, size)!;
                var context = new SiteContext(script, world.Describe(target.Function)!.Value.Outer, world, n => objects[n]);
                try
                {
                    var problem = Decoder.Problem(script, site.Offset, site.Build(context, new CheatState { On = [.. site.Cheats] })!);
                    Console.WriteLine($"      décodage seul {site.Function.Split('|')[^1]}@{site.Offset} : {problem ?? "OK"}");
                }
                catch (Exception ex) { Console.WriteLine($"      décodage seul {site.Function.Split('|')[^1]}@{site.Offset} : {ex.Message}"); }
            }
            if (target.Error != null) failures++;
            Console.WriteLine($"{(target.Error == null ? "OK   " : "ECHEC")} {string.Join('+', site.Cheats),-20} {site.Function.Split('/')[^1]}@{site.Offset} {target.Error}");
            if (target.Error != null && target.Function != 0)
            {
                var (address, length) = world.Script(target.Function);
                var (offset, n) = (site.Expected[0].Offset, Math.Min(260, length - site.Expected[0].Offset));
                if (n > 0) Console.WriteLine("      " + Convert.ToHexString(game.Read(address + (ulong)offset, n)!));
            }
        }
        Console.WriteLine(failures == 0 ? "TOUT EST OK" : $"{failures} ECHEC(S)");
        return failures;
    }
}

/// <summary>Walks bytecode to make sure generated code is well formed.</summary>
static class Decoder
{
    public static string? Problem(byte[] script, int offset, byte[] code)
    {
        try
        {
            var patched = (byte[])script.Clone();
            code.CopyTo(patched, offset);
            var starts = new HashSet<int>();
            var jumps = new List<int>();
            var at = offset;
            var end = offset + code.Length;
            while (at < end)
            {
                starts.Add(at);
                var last = patched[at];
                at = Skip(patched, at, jumps);
                if (last == Op.PopFlow) break;
                if (last == Op.Return && at < end && patched[at] == Op.Nothing && jumps.All(j => j < at)) break;
            }
            if (at > end) return "le code généré déborde";
            foreach (var target in jumps)
            {
                if (target >= offset && target < end ? !starts.Contains(target) : !Boundary(script, offset, target)) return $"saut vers {target} invalide";
            }
            return null;
        }
        catch (Exception ex) { return "décodage : " + ex.Message; }
    }

    // Outside the site, a target must be a statement boundary of the original code, reached from the site's end or from the start.
    static bool Boundary(byte[] script, int offset, int target)
    {
        foreach (var from in new[] { 0, offset })
        {
            var at = from;
            try { while (at < target) at = Skip(script, at, []); }
            catch { continue; }
            if (at == target) return true;
        }
        return false;
    }

    static int Skip(byte[] s, int at, List<int> jumps)
    {
        var op = s[at++];
        switch (op)
        {
            case 0x00 or 0x01 or 0x02 or 0x48 or 0x6C: return at + 8;
            case 0x04: return Skip(s, at, jumps);
            case 0x06: jumps.Add(BitConverter.ToInt32(s, at)); return at + 4;
            case 0x07: jumps.Add(BitConverter.ToInt32(s, at)); return Skip(s, at + 4, jumps);
            case 0x0B or 0x16 or 0x17 or 0x25 or 0x26 or 0x27 or 0x28 or 0x2A or 0x2D or 0x4D or 0x53: return at;
            case 0x0F: return Skip(s, Skip(s, at + 8, jumps), jumps);
            case 0x14 or 0x5F or 0x43 or 0x44 or 0x60: return Skip(s, Skip(s, at, jumps), jumps);
            case 0x19 or 0x1A:
            {
                at = Skip(s, at, jumps);
                var length = BitConverter.ToInt32(s, at);
                var end = Skip(s, at + 12, jumps);
                if (end - (at + 12) != length) throw new InvalidOperationException($"longueur de contexte {length} au lieu de {end - at - 12}");
                return end;
            }
            case 0x1B or 0x45: return Params(s, at + 12, jumps);
            case 0x1C or 0x46 or 0x68: return Params(s, at + 8, jumps);
            case 0x1D or 0x1E: return at + 4;
            case 0x20: return at + 8;
            case 0x1F: // text, one byte per character
                while (s[at] != 0) at++;
                return at + 1;
            case 0x34: // text, two bytes per character
                while (s[at] != 0 || s[at + 1] != 0) at += 2;
                return at + 2;
            case 0x21 or 0x37: return at + (op == 0x21 ? 12 : 8);
            case 0x24 or 0x2C: return at + 1;
            case 0x38: return Skip(s, at + 1, jumps);
            case 0x42: return Skip(s, at + 8, jumps);
            case 0x2E or 0x13 or 0x52 or 0x54 or 0x55: return Skip(s, at + 8, jumps);
            case 0x4C: return at + 4;
            case 0x4E or 0x4F or 0x51: return Skip(s, at, jumps);
            case 0x22 or 0x23: return at + 24;
            case 0x2B: return at + 80;
            case 0x64: return Skip(s, at + 8, jumps);
            default: throw new InvalidOperationException($"opcode {op:X2} à {at - 1}");
        }
    }

    static int Params(byte[] s, int at, List<int> jumps)
    {
        while (s[at] != 0x16) at = Skip(s, at, jumps);
        return at + 1;
    }
}
