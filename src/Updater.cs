using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace FFSTrainer;

public sealed record Release(Version Version, string Url, long Size, string Sha256);

/// <summary>Detection, download and verification of releases, and replacement of the running executable.</summary>
public static class Updater
{
    public const string Repository = "JbOfficiel/FFSTrainer";
    public const string AssetName = "FFSTrainer.exe";
    static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(45);
    static readonly HttpClient Http = CreateClient();

    static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("FFSTrainer-Updater");
        client.DefaultRequestHeaders.CacheControl = new() { NoCache = true };
        return client;
    }

    public static async Task<Release?> FetchLatestAsync()
    {
        using var response = await Http.GetAsync($"https://api.github.com/repos/{Repository}/releases/latest");
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        return ParseRelease(await response.Content.ReadAsStringAsync());
    }

    public static Release ParseRelease(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var version = Normalize(Version.Parse(root.GetProperty("tag_name").GetString()!.TrimStart('v')));
        foreach (var asset in root.GetProperty("assets").EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != AssetName) continue;
            var digest = asset.GetProperty("digest").GetString() ?? "";
            if (!digest.StartsWith("sha256:") || digest.Length != 71)
                throw new InvalidDataException("La release ne fournit pas d'empreinte SHA-256.");
            var url = asset.GetProperty("browser_download_url").GetString()!;
            if (!url.StartsWith($"https://github.com/{Repository}/releases/download/", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Adresse de téléchargement inattendue.");
            return new Release(version, url, asset.GetProperty("size").GetInt64(), digest[7..]);
        }
        throw new InvalidDataException($"La release ne contient pas {AssetName}.");
    }

    public static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));

    public static async Task DownloadAsync(Release release, string target, Action<double> progress)
    {
        using var response = await Http.GetAsync(release.Url, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        await using var source = await response.Content.ReadAsStreamAsync();
        await using var file = File.Create(target);
        var buffer = new byte[128 * 1024];
        long total = 0;
        int read;
        while ((read = await source.ReadAsync(buffer)) > 0)
        {
            total += read;
            if (total > release.Size) throw new InvalidDataException("Téléchargement plus grand qu'annoncé.");
            await file.WriteAsync(buffer.AsMemory(0, read));
            progress((double)total / release.Size);
        }
    }

    /// <summary>Throws unless size, SHA-256 and embedded file version all match the release.</summary>
    public static void Verify(Release release, string file)
    {
        if (new FileInfo(file).Length != release.Size) throw new InvalidDataException("Taille incorrecte.");
        string hash;
        using (var stream = File.OpenRead(file)) hash = Convert.ToHexString(SHA256.HashData(stream));
        if (!hash.Equals(release.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Empreinte SHA-256 incorrecte.");
        var info = FileVersionInfo.GetVersionInfo(file);
        if (new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart) != release.Version)
            throw new InvalidDataException("La version de l'exécutable ne correspond pas à la release.");
    }

    /// <summary>
    /// Swaps the executable, starts it and waits for it to confirm its start.
    /// Returns true if the new version runs; otherwise the previous one has been put back.
    /// </summary>
    public static bool SwapAndStart(string exe, string fresh, TimeSpan? timeout = null)
    {
        var old = exe + ".old";
        File.Delete(old);
        // Windows forbids deleting or overwriting a running image but allows renaming it.
        File.Move(exe, old);
        Process? started = null;
        try
        {
            File.Move(fresh, exe);
            var eventName = "FFSTrainer.Ready." + Guid.NewGuid().ToString("N");
            using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, eventName);
            var info = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! };
            info.ArgumentList.Add("--updated");
            info.ArgumentList.Add(eventName);
            started = Process.Start(info)!;
            var clock = Stopwatch.StartNew();
            var limit = timeout ?? StartTimeout;
            while (clock.Elapsed < limit)
            {
                if (ready.WaitOne(200)) return true;
                if (started.HasExited) throw new InvalidOperationException($"La nouvelle version s'est arrêtée (code {started.ExitCode}).");
            }
            throw new TimeoutException("La nouvelle version n'a pas confirmé son démarrage.");
        }
        catch (Exception ex)
        {
            Log.Write("Mise à jour annulée, restauration : " + ex.Message);
            if (started is { HasExited: false })
            {
                started.Kill(true);
                started.WaitForExit(10000);
            }
            // Overwriting an image that has just run can be refused by Windows; renaming it aside is allowed.
            if (File.Exists(exe)) File.Move(exe, $"{exe}.{Guid.NewGuid():N}.bad");
            File.Move(old, exe);
            return false;
        }
    }
}
