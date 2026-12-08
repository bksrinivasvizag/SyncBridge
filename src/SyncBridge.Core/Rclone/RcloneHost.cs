using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SyncBridge.Core.Rclone;

public sealed class RcloneException(string message, int status = 0) : Exception(message)
{
    public int Status { get; } = status;

    public bool IsNotFound =>
        Status == 404 || Message.Contains("not found", StringComparison.OrdinalIgnoreCase)
                      || Message.Contains("doesn't exist", StringComparison.OrdinalIgnoreCase);
}

public sealed record RcloneItem(
    [property: JsonPropertyName("Path")] string Path,
    [property: JsonPropertyName("Name")] string Name,
    [property: JsonPropertyName("Size")] long Size,
    [property: JsonPropertyName("ModTime")] DateTimeOffset ModTime,
    [property: JsonPropertyName("IsDir")] bool IsDir);

/// <summary>A cloud account configured in rclone (a "remote").</summary>
public sealed record CloudAccount(string Name, string Type)
{
    public string TypeDisplay => RcloneHost.FriendlyType(Type);
    public string Display => $"{TypeDisplay} ({Name})";
}

/// <summary>
/// Runs rclone in the background ("rclone rcd") and talks to it over its local HTTP API.
/// rclone handles cloud sign-in, uploads, downloads and retries for 70+ storage services.
/// The API listens on 127.0.0.1 only and requires a random password generated for each start.
/// </summary>
public sealed class RcloneHost : IAsyncDisposable
{
    private readonly string? _configuredPath;
    private readonly string _logDir;
    private readonly SemaphoreSlim _startLock = new(1, 1);
    private Process? _process;
    private HttpClient? _http;

    public RcloneHost(string? configuredPath, string logDir)
    {
        _configuredPath = configuredPath;
        _logDir = logDir;
        ExePath = Locate(configuredPath);
    }

    public string? ExePath { get; private set; }
    public bool IsAvailable => ExePath is not null;

    /// <summary>Looks for rclone again (for example after the person installed it).</summary>
    public bool Refresh(string? configuredPath = null)
    {
        ExePath = Locate(configuredPath ?? _configuredPath);
        return IsAvailable;
    }

    public static string? Locate(string? configured)
    {
        var exe = OperatingSystem.IsWindows() ? "rclone.exe" : "rclone";
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(configured)) candidates.Add(configured);
        candidates.Add(Path.Combine(AppContext.BaseDirectory, exe));
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "tools", exe));

        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            candidates.Add(Path.Combine(dir.Trim('"'), exe));

        if (OperatingSystem.IsWindows())
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            candidates.Add(Path.Combine(local, "Microsoft", "WinGet", "Links", exe));
            var packages = Path.Combine(local, "Microsoft", "WinGet", "Packages");
            if (Directory.Exists(packages))
            {
                foreach (var pkg in Directory.EnumerateDirectories(packages, "Rclone.Rclone*"))
                    candidates.AddRange(Directory.EnumerateFiles(pkg, exe, SearchOption.AllDirectories));
            }
            candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "rclone", exe));
            candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "scoop", "shims", exe));
            candidates.Add(@"C:\ProgramData\chocolatey\bin\rclone.exe");
        }
        else
        {
            // Apps started from Finder do not get the shell PATH, so check the usual install places.
            candidates.AddRange(["/opt/homebrew/bin/rclone", "/usr/local/bin/rclone", "/usr/bin/rclone",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "bin", "rclone")]);
        }

        return candidates.FirstOrDefault(File.Exists);
    }

    public async Task<string> VersionAsync(CancellationToken ct)
    {
        var (code, output) = await RunCliAsync(["version"], null, ct);
        return code == 0 ? output.Split('\n')[0].Trim() : "unknown";
    }

    // ---------------------------------------------------------------- background server

    private async Task<HttpClient> EnsureServerAsync(CancellationToken ct)
    {
        if (_http is not null && _process is { HasExited: false }) return _http;
        await _startLock.WaitAsync(ct);
        try
        {
            if (_http is not null && _process is { HasExited: false }) return _http;
            await StopServerAsync();

            if (ExePath is null) throw new RcloneException("rclone is not installed. Open Cloud accounts to set it up.");

            var port = FreePort();
            var user = "syncbridge";
            var pass = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
            Directory.CreateDirectory(_logDir);

            var psi = new ProcessStartInfo(ExePath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var a in new[]
                     {
                         "rcd", "--rc-addr", $"127.0.0.1:{port}", "--rc-user", user, "--rc-pass", pass,
                         "--drive-skip-gdocs", "--log-level", "NOTICE", "--log-file", Path.Combine(_logDir, "rclone.log"),
                     })
                psi.ArgumentList.Add(a);

            var proc = Process.Start(psi) ?? throw new RcloneException("Could not start rclone.");
            proc.OutputDataReceived += (_, _) => { };
            proc.ErrorDataReceived += (_, _) => { };
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            var http = new HttpClient
            {
                BaseAddress = new Uri($"http://127.0.0.1:{port}/"),
                Timeout = Timeout.InfiniteTimeSpan,
            };
            http.DefaultRequestHeaders.Authorization =
                new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{pass}")));

            // Wait until the API answers.
            var deadline = DateTime.UtcNow.AddSeconds(20);
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                if (proc.HasExited) throw new RcloneException($"rclone stopped right after starting (exit code {proc.ExitCode}). See rclone.log.");
                try
                {
                    using var probe = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    var resp = await http.PostAsync("rc/noop", JsonContent.Create(new { }), probe.Token);
                    if (resp.IsSuccessStatusCode) break;
                }
                catch (Exception) when (DateTime.UtcNow < deadline) { }
                if (DateTime.UtcNow > deadline) throw new RcloneException("rclone did not start in time.");
                await Task.Delay(200, ct);
            }

            _process = proc;
            _http = http;
            return http;
        }
        finally
        {
            _startLock.Release();
        }
    }

    /// <summary>Stops the background server; the next call starts it again (used after adding accounts).</summary>
    public async Task RestartAsync()
    {
        await _startLock.WaitAsync();
        try { await StopServerAsync(); }
        finally { _startLock.Release(); }
    }

    private async Task StopServerAsync()
    {
        var http = _http;
        var proc = _process;
        _http = null;
        _process = null;
        if (proc is null) return;
        try
        {
            if (!proc.HasExited && http is not null)
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await http.PostAsync("core/quit", JsonContent.Create(new { }), cts.Token);
                await proc.WaitForExitAsync(cts.Token);
            }
        }
        catch (Exception) { }
        try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); }
        catch (Exception) { }
        proc.Dispose();
        http?.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        await StopServerAsync();
        _startLock.Dispose();
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    /// <summary>Calls an rclone API method (see https://rclone.org/rc/).</summary>
    public async Task<JsonElement> CallAsync(string method, object args, CancellationToken ct)
    {
        var http = await EnsureServerAsync(ct);
        using var resp = await http.PostAsync(method, JsonContent.Create(args), ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        JsonElement json = default;
        if (!string.IsNullOrWhiteSpace(body))
        {
            using var doc = JsonDocument.Parse(body);
            json = doc.RootElement.Clone();
        }
        if (!resp.IsSuccessStatusCode)
        {
            var msg = json.ValueKind == JsonValueKind.Object && json.TryGetProperty("error", out var e) ? e.GetString() : body;
            throw new RcloneException(msg ?? $"rclone error {(int)resp.StatusCode}", (int)resp.StatusCode);
        }
        return json;
    }

    // ---------------------------------------------------------------- file operations

    public async Task<List<RcloneItem>> ListAsync(string fs, bool recurse, bool dirsOnly, CancellationToken ct)
    {
        var json = await CallAsync("operations/list", new
        {
            fs,
            remote = "",
            opt = new { recurse, noMimeType = true, dirsOnly, filesOnly = !dirsOnly && recurse },
        }, ct);
        return json.GetProperty("list").Deserialize<List<RcloneItem>>() ?? [];
    }

    public Task CopyFileAsync(string srcFs, string srcRemote, string dstFs, string dstRemote, CancellationToken ct) =>
        CallAsync("operations/copyfile", new { srcFs, srcRemote, dstFs, dstRemote }, ct);

    public Task MoveFileAsync(string srcFs, string srcRemote, string dstFs, string dstRemote, CancellationToken ct) =>
        CallAsync("operations/movefile", new { srcFs, srcRemote, dstFs, dstRemote }, ct);

    public Task DeleteFileAsync(string fs, string remote, CancellationToken ct) =>
        CallAsync("operations/deletefile", new { fs, remote }, ct);

    public Task MkdirAsync(string fs, string remote, CancellationToken ct) =>
        CallAsync("operations/mkdir", new { fs, remote }, ct);

    public Task RmdirAsync(string fs, string remote, CancellationToken ct) =>
        CallAsync("operations/rmdir", new { fs, remote }, ct);

    public Task PurgeAsync(string fs, string remote, CancellationToken ct) =>
        CallAsync("operations/purge", new { fs, remote }, ct);

    /// <summary>Lists the sub-folders of a cloud folder, for the folder picker.</summary>
    public async Task<List<string>> ListFoldersAsync(string remote, string path, CancellationToken ct)
    {
        var items = await ListAsync($"{remote}:{path.Trim('/')}", recurse: false, dirsOnly: true, ct);
        return items.Select(i => i.Name).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    // ---------------------------------------------------------------- accounts

    public async Task<List<CloudAccount>> ListAccountsAsync(CancellationToken ct)
    {
        var json = await CallAsync("config/listremotes", new { }, ct);
        var result = new List<CloudAccount>();
        if (!json.TryGetProperty("remotes", out var remotes) || remotes.ValueKind != JsonValueKind.Array) return result;
        foreach (var r in remotes.EnumerateArray())
        {
            var name = r.GetString();
            if (string.IsNullOrEmpty(name)) continue;
            var type = "";
            try
            {
                var cfg = await CallAsync("config/get", new { name }, ct);
                if (cfg.TryGetProperty("type", out var t)) type = t.GetString() ?? "";
            }
            catch (RcloneException) { }
            result.Add(new CloudAccount(name, type));
        }
        return result;
    }

    /// <summary>
    /// Adds a cloud account. For OneDrive and Google Drive rclone opens the browser so the person can sign in;
    /// their password never passes through this app.
    /// </summary>
    public async Task<(bool Ok, string Output)> CreateAccountAsync(string name, string type, IEnumerable<string> options,
        Action<string>? onOutput, CancellationToken ct)
    {
        var log = new StringBuilder();
        void Out(string line)
        {
            lock (log) log.AppendLine(line);
            onOutput?.Invoke(line);
        }

        // Walk rclone's setup questions one by one ("--non-interactive"), so SyncBridge can answer them
        // sensibly instead of always taking rclone's first choice (which can be an unusable OneDrive system drive).
        var ok = true;
        try
        {
            var args = new List<string> { "config", "create", name, type };
            args.AddRange(options);
            args.Add("--non-interactive");
            var question = await AskConfigAsync(args, Out, ct);
            for (var step = 0; question is { State.Length: > 0 }; step++)
            {
                if (step > 25) throw new RcloneException("rclone kept asking questions; the account was not added.");
                if (!string.IsNullOrEmpty(question.Error)) Out("rclone: " + question.Error);
                var answer = ChooseAnswer(question)
                             ?? throw new RcloneException($"rclone asked “{question.OptionName}”, which SyncBridge cannot answer. " +
                                                          "Use Other service… to set this account up in rclone's own setup.");
                if (question.OptionName == "config_driveid")
                    Out($"Using the drive “{question.Examples.FirstOrDefault(e => e.Value == answer).Help ?? answer}”.");
                question = await AskConfigAsync(
                    ["config", "update", name, "--continue", "--state", question.State, "--result", answer, "--non-interactive"], Out, ct);
            }
            if (!string.IsNullOrEmpty(question?.Error)) throw new RcloneException(question!.Error);
        }
        catch (OperationCanceledException)
        {
            // A cancelled sign-in leaves a half-made account behind; remove it.
            await RestartAsync();
            await TryDeleteAccountAsync(name);
            throw;
        }
        catch (RcloneException ex)
        {
            Out(ex.Message);
            ok = false;
        }
        await RestartAsync(); // pick up the new account

        if (ok)
        {
            // Make sure the sign-in really finished: a quick, read-only request to the account.
            try
            {
                await CallAsync("operations/about", new { fs = name + ":" }, ct);
            }
            catch (RcloneException ex) when (!ex.Message.Contains("not supported", StringComparison.OrdinalIgnoreCase))
            {
                Out("The account could not be used: " + ex.Message);
                ok = false;
            }
        }
        if (!ok) await TryDeleteAccountAsync(name);
        return (ok, log.ToString());
    }

    /// <summary>One question from rclone's setup ("--non-interactive" output).</summary>
    internal sealed record ConfigQuestion(string State, string OptionName, string? Default, bool Required,
        IReadOnlyList<(string Value, string Help)> Examples, string? Error);

    private async Task<ConfigQuestion?> AskConfigAsync(IReadOnlyList<string> args, Action<string> onNotice, CancellationToken ct)
    {
        var (code, stdout, stderr) = await RunCliSplitAsync(args, onNotice, ct);
        var start = stdout.IndexOf('{');
        if (code != 0 || start < 0)
        {
            if (code == 0) return null; // finished
            var last = stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries).LastOrDefault()?.Trim();
            throw new RcloneException(string.IsNullOrEmpty(last) ? $"rclone stopped (exit code {code})." : last);
        }
        return ParseQuestion(stdout[start..]);
    }

    internal static ConfigQuestion? ParseQuestion(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var state = root.TryGetProperty("State", out var s) ? s.GetString() ?? "" : "";
        var error = root.TryGetProperty("Error", out var e) ? e.GetString() : null;
        if (!root.TryGetProperty("Option", out var opt) || opt.ValueKind != JsonValueKind.Object)
            return new ConfigQuestion(state, "", null, false, [], error);

        static string? Text(JsonElement v) => v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.Number => v.GetRawText(),
            _ => null,
        };
        var examples = new List<(string, string)>();
        if (opt.TryGetProperty("Examples", out var ex) && ex.ValueKind == JsonValueKind.Array)
            foreach (var item in ex.EnumerateArray())
                examples.Add((item.TryGetProperty("Value", out var v) ? Text(v) ?? "" : "",
                              item.TryGetProperty("Help", out var h) ? h.GetString() ?? "" : ""));
        return new ConfigQuestion(state,
            opt.TryGetProperty("Name", out var n) ? n.GetString() ?? "" : "",
            opt.TryGetProperty("Default", out var d) ? Text(d) : null,
            opt.TryGetProperty("Required", out var r) && r.ValueKind == JsonValueKind.True,
            examples, error);
    }

    /// <summary>The answer SyncBridge gives to an rclone setup question, or null if it cannot answer it.</summary>
    internal static string? ChooseAnswer(ConfigQuestion q)
    {
        if (q.OptionName == "config_driveid" && q.Examples.Count > 0) return PickDrive(q.Examples, q.Default);
        if (q.Default is not null) return q.Default;
        if (q.Examples.Count > 0) return q.Examples[0].Value;
        return q.Required ? null : "";
    }

    /// <summary>
    /// Picks the person's own OneDrive from the drives Microsoft lists. Personal accounts can also list hidden
    /// system drives (ODCMetadataArchive, Bundles_…, unnamed IDs) that cannot be opened.
    /// </summary>
    internal static string PickDrive(IReadOnlyList<(string Value, string Help)> drives, string? fallback)
    {
        var named = drives.FirstOrDefault(d => d.Help.StartsWith("OneDrive (", StringComparison.OrdinalIgnoreCase));
        if (named.Value is { Length: > 0 }) return named.Value;
        var real = drives.Where(d => !LooksLikeSystemDrive(d.Help)).ToList();
        if (real.Count > 0) return real[0].Value;
        return fallback ?? drives[0].Value;
    }

    private static bool LooksLikeSystemDrive(string help)
    {
        var name = help.Split(" (")[0].Trim();
        return name.Equals("ODCMetadataArchive", StringComparison.OrdinalIgnoreCase)
               || name.StartsWith("Bundles_", StringComparison.OrdinalIgnoreCase)
               || name.Equals("PersonalCacheLibrary", StringComparison.OrdinalIgnoreCase)
               || name.Equals("Preservation Hold Library", StringComparison.OrdinalIgnoreCase)
               || Guid.TryParse(name, out _);
    }

    private async Task TryDeleteAccountAsync(string name)
    {
        try { await CallAsync("config/delete", new { name }, CancellationToken.None); }
        catch (Exception) { /* nothing was saved */ }
    }

    public async Task DeleteAccountAsync(string name, CancellationToken ct)
    {
        await CallAsync("config/delete", new { name }, ct);
    }

    /// <summary>Runs rclone, keeping its answer (standard output) apart from its messages (standard error).</summary>
    private async Task<(int Code, string Stdout, string Stderr)> RunCliSplitAsync(IEnumerable<string> args, Action<string>? onMessage,
        CancellationToken ct)
    {
        if (ExePath is null) throw new RcloneException("rclone is not installed.");
        var psi = new ProcessStartInfo(ExePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var proc = Process.Start(psi) ?? throw new RcloneException("Could not start rclone.");
        proc.StandardInput.Close();
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        proc.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (stdout) stdout.AppendLine(e.Data); };
        proc.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            lock (stderr) stderr.AppendLine(e.Data);
            onMessage?.Invoke(e.Data);
        };
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();
        try
        {
            await proc.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch (Exception) { }
            throw;
        }
        return (proc.ExitCode, stdout.ToString(), stderr.ToString());
    }

    private async Task<(int Code, string Output)> RunCliAsync(IEnumerable<string> args, Action<string>? onOutput, CancellationToken ct)
    {
        if (ExePath is null) throw new RcloneException("rclone is not installed.");
        var psi = new ProcessStartInfo(ExePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var proc = Process.Start(psi) ?? throw new RcloneException("Could not start rclone.");
        proc.StandardInput.Close(); // never wait for typed answers; rclone takes the defaults
        var sb = new StringBuilder();
        void Line(string? l)
        {
            if (l is null) return;
            lock (sb) sb.AppendLine(l);
            onOutput?.Invoke(l);
        }
        proc.OutputDataReceived += (_, e) => Line(e.Data);
        proc.ErrorDataReceived += (_, e) => Line(e.Data);
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();
        try
        {
            await proc.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch (Exception) { }
            throw;
        }
        return (proc.ExitCode, sb.ToString());
    }

    public static string FriendlyType(string type) => type switch
    {
        "drive" => "Google Drive",
        "onedrive" => "OneDrive",
        "dropbox" => "Dropbox",
        "box" => "Box",
        "pcloud" => "pCloud",
        "mega" => "MEGA",
        "s3" => "Amazon S3 / compatible",
        "b2" => "Backblaze B2",
        "sftp" => "SFTP",
        "ftp" => "FTP",
        "smb" => "SMB / Windows share",
        "webdav" => "WebDAV",
        "" => "Unknown",
        _ => type,
    };
}
