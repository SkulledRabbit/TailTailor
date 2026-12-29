using System.Text.Json;
using System.Text.RegularExpressions;

namespace TailTailor;

/// <summary>
/// Where the changed models are kept. Lightless, Sundouleia and similar plugins only share files inside Penumbra's mod folder,
/// so that is where they go when the player wants others to see them.
/// </summary>
public sealed partial class Store : IDisposable
{
    public const string ModName = "TailTailor Files";
    private readonly string _private;
    private readonly Action<string> _log;
    private readonly HashSet<string> _known = new(StringComparer.OrdinalIgnoreCase);
    // Part of every file name. While this game client runs it also holds a system-wide mutex of that name, so that
    // another client sharing the folder can tell these files are in use. Windows releases it even after a crash.
    private readonly string _session = DateTime.UtcNow.Ticks.ToString("x")[^9..];
    private readonly Mutex _alive;
    private int _count;

    /// <summary> Why others can't see the gear, or empty when they can. </summary>
    public string Problem { get; private set; } = "";

    [GeneratedRegex(@"^(Body|Legs)_(?<session>[0-9a-f]{9})_\d+\.(mdl|mtrl|tex)$", RegexOptions.IgnoreCase)]
    private static partial Regex OwnFile();

    public Store(string privateFolder, Action<string> log)
    {
        (_private, _log) = (privateFolder, log);
        _alive = new Mutex(false, MutexName(_session));
        Open(_private);
    }

    /// <param name="mods"> Penumbra's mod folder, or null to keep the files private. </param>
    public string NewFile(string slot, string? mods, string type = "mdl")
        => Path.Combine(Folder(mods), $"{slot}_{_session}_{Interlocked.Increment(ref _count)}.{type}");

    private string Folder(string? mods)
    {
        Problem = "";
        if (mods == null)
            return _private;
        try
        {
            if (mods.Length == 0 || !Directory.Exists(mods))
                throw new DirectoryNotFoundException("Penumbra has no mod folder set");
            var folder = Path.Combine(mods, ModName);
            Open(folder);
            Describe(folder);
            return folder;
        }
        catch (Exception e)
        {
            Problem = e.Message;
            _log($"Tail holes can't be shared: {e.Message}");
            Directory.CreateDirectory(_private);
            return _private;
        }
    }

    private static string MutexName(string session) => $"TailTailor-{session}";

    /// <summary> Whether a file belongs to a game client that is still running, this one included. </summary>
    private bool InUse(string file)
    {
        var session = OwnFile().Match(Path.GetFileName(file)).Groups["session"].Value.ToLowerInvariant();
        if (session.Length == 0)
            return false;
        if (session == _session)
            return true;
        try
        {
            if (!Mutex.TryOpenExisting(MutexName(session), out var other))
                return false;
            other.Dispose();
            return true;
        }
        catch (Exception e)
        {
            // It exists but belongs to someone else, or can't be checked. Leaving a file behind is the safer mistake.
            _log($"Could not check who owns {file}: {e.Message}");
            return true;
        }
    }

    private void Open(string folder)
    {
        Directory.CreateDirectory(folder);
        if (!_known.Add(folder))
            return;
        foreach (var f in Files(folder))
            if (!InUse(f))
                Delete(f);
    }

    /// <summary> Penumbra reports folders without a description as broken mods. </summary>
    private static void Describe(string folder)
    {
        var meta = Path.Combine(folder, "meta.json");
        if (File.Exists(meta))
            return;
        File.WriteAllText(Path.Combine(folder, "default_mod.json"), """{"Name":"","Priority":0,"Files":{},"FileSwaps":{},"Manipulations":[]}""");
        File.WriteAllText(meta, JsonSerializer.Serialize(new
        {
            FileVersion = 3, Name = "Tail Tailor (files)", Author = "Tail Tailor", Version = "1.0", Website = "", ModTags = Array.Empty<string>(),
            Description = "Temporary files from the Tail Tailor plugin, kept here so sync plugins can share them. There is nothing to enable.",
        }));
    }

    // Only ever touch files this plugin made.
    private static IEnumerable<string> Files(string folder)
        => Directory.Exists(folder) ? Directory.GetFiles(folder).Where(f => OwnFile().IsMatch(Path.GetFileName(f))) : [];

    private void Delete(string f)
    {
        try { File.Delete(f); }
        catch (Exception e) { _log($"Could not delete {f}: {e.Message}"); }
    }

    public bool Owns(string path)
    {
        var p = path.Replace('\\', '/');
        // By name as well, because the same folder can be written in more than one way. Taking a changed model for an original would add a second border.
        if (p.Contains("TailTailor", StringComparison.OrdinalIgnoreCase) && OwnFile().IsMatch(p[(p.LastIndexOf('/') + 1)..]))
            return true;
        return _known.Any(k => p.Contains(k.Replace('\\', '/') + "/", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary> Delete files that are no longer worn. Recent ones stay, because they may still be uploading. </summary>
    public void CleanUp(IReadOnlySet<string> used)
    {
        foreach (var f in _known.SelectMany(Files).ToList())
            if (Path.GetFileName(f).Contains(_session, StringComparison.OrdinalIgnoreCase) && !used.Contains(f) && File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddMinutes(-3))
                Delete(f);
    }

    public void Dispose() => _alive.Dispose();
}
