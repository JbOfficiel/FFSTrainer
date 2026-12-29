using System.Diagnostics;
using System.Security.Cryptography;
using FFSTrainer;

Console.OutputEncoding = System.Text.Encoding.UTF8;

// The same program plays the new version: it signals, hangs or exits depending on TEST_MODE.
if (args.Length == 2 && args[0] == "--updated")
{
    switch (Environment.GetEnvironmentVariable("TEST_MODE"))
    {
        case "ok": using (var e = EventWaitHandle.OpenExisting(args[1])) e.Set(); Thread.Sleep(3000); return 0;
        case "hang": Thread.Sleep(60000); return 0;
        default: return 7;
    }
}
if (args.Length == 1 && args[0] == "--run") { Thread.Sleep(60000); return 0; }

if (args.Length == 1 && args[0] == "--list")
{
    foreach (var site in FFSTrainer.Game.Sites.All)
        foreach (var e in site.Expected) Console.WriteLine($"{string.Join('+', site.Cheats)}\t{site.Function}\t{site.Offset}\t{e.Offset}\t{e.Pattern}");
    return 0;
}
if (args.Length == 1 && args[0] == "--verify") return Verify.Run();
if (args.Length == 1 && args[0] == "--staff") return Verify.Staff();
if (args.Length == 1 && args[0] == "--roundtrip") return Verify.RoundTrip();

var failures = 0;
void Check(string name, bool ok) { Console.WriteLine($"{(ok ? "OK   " : "ECHEC")} {name}"); if (!ok) failures++; }
string Hash(string f) { using var s = File.OpenRead(f); return Convert.ToHexString(SHA256.HashData(s)); }
bool Throws(Action a) { try { a(); return false; } catch (InvalidDataException) { return true; } }

var real = args[0];
var length = new FileInfo(real).Length;
var good = new Release(new Version(0, 1, 0), "", length, Hash(real));
Check("fichier authentique accepté", !Throws(() => Updater.Verify(good, real)));
Check("mauvaise empreinte refusée", Throws(() => Updater.Verify(good with { Sha256 = new string('0', 64) }, real)));
Check("mauvaise taille refusée", Throws(() => Updater.Verify(good with { Size = length + 1 }, real)));
Check("mauvaise version refusée", Throws(() => Updater.Verify(good with { Version = new Version(9, 9, 9) }, real)));

string Json(string url, string digest) => $$"""{"tag_name":"v1.2.3","assets":[{"name":"FFSTrainer.exe","size":5,"digest":"{{digest}}","browser_download_url":"{{url}}"}]}""";
var repo = $"https://github.com/{Updater.Repository}/releases/download/v1.2.3/FFSTrainer.exe";
var sha = "sha256:" + new string('a', 64);
Check("release lue", Updater.ParseRelease(Json(repo, sha)).Version == new Version(1, 2, 3));
Check("release sans empreinte refusée", Throws(() => Updater.ParseRelease(Json(repo, ""))));
Check("adresse étrangère refusée", Throws(() => Updater.ParseRelease(Json("https://example.com/FFSTrainer.exe", sha))));

foreach (var mode in new[] { "ok", "exit", "hang" })
{
    var dir = Directory.CreateTempSubdirectory("ffs-swap-").FullName;
    var exe = Path.Combine(dir, "App.exe");
    var fresh = exe + ".new";
    File.Copy(Environment.ProcessPath!, exe);
    File.Copy(Environment.ProcessPath!, fresh);
    using (var append = File.AppendText(fresh)) append.Write("NEW");
    var before = Hash(exe);
    var after = Hash(fresh);
    using var running = Process.Start(new ProcessStartInfo(exe, "--run") { UseShellExecute = false })!;
    Environment.SetEnvironmentVariable("TEST_MODE", mode);
    var swapped = Updater.SwapAndStart(exe, fresh, TimeSpan.FromSeconds(5));
    Check($"[{mode}] ancien processus encore actif pendant le remplacement", !running.HasExited);
    Check($"[{mode}] résultat", swapped == (mode == "ok"));
    Check($"[{mode}] exécutable en place", Hash(exe) == (mode == "ok" ? after : before));
    running.Kill();
    running.WaitForExit();
    Thread.Sleep(mode == "ok" ? 3500 : 300);
    Directory.Delete(dir, true);
}
Console.WriteLine(failures == 0 ? "TOUT EST OK" : $"{failures} ECHEC(S)");
return failures;
