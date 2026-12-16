using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using DisplayProfileSwitcher.Models;
using Microsoft.Win32;

namespace DisplayProfileSwitcher.Services;

/// <summary>
/// Manages portable configuration (profiles.json), crash recovery snapshots (recovery.json),
/// live debounced FileSystemWatcher reloads, and HKCU Start-with-Windows registration.
/// </summary>
public sealed class ConfigService : IDisposable
{
    private const string ProfilesFileName = "profiles.json";
    private const string RecoveryFileName = "recovery.json";
    private const string StartupRegistryKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupValueName = "DisplayProfileSwitcher";
    private const int DebounceMilliseconds = 350;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never
    };

    private readonly string _baseDirectory;
    private readonly object _gate = new();
    private FileSystemWatcher? _watcher;
    private System.Threading.Timer? _debounceTimer;
    private string _lastWrittenHash = string.Empty;
    private DateTimeOffset _suppressSelfWriteUntil = DateTimeOffset.MinValue;
    private bool _disposed;

    public string BaseDirectory => _baseDirectory;

    public string ProfilesFilePath => Path.Combine(_baseDirectory, ProfilesFileName);

    public string RecoveryFilePath => Path.Combine(_baseDirectory, RecoveryFileName);

    public ProfilesDocument CurrentDocument { get; private set; } = new();

    public event EventHandler<ProfilesDocument>? ConfigReloaded;

    public event EventHandler<string>? ConfigLoadError;

    public ConfigService(string? customBaseDirectory = null)
    {
        _baseDirectory = string.IsNullOrWhiteSpace(customBaseDirectory)
            ? ResolvePortableDirectory()
            : customBaseDirectory;

        Directory.CreateDirectory(_baseDirectory);
    }

    /// <summary>
    /// Resolves the directory containing the running .exe, compatible with PublishSingleFile=true.
    /// </summary>
    public static string ResolvePortableDirectory()
    {
        string? processPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(processPath))
        {
            string? dir = Path.GetDirectoryName(processPath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                return dir;
            }
        }

        return AppContext.BaseDirectory;
    }

    /// <summary>
    /// Loads profiles.json from disk (creating a clean default file if absent) and starts live file watching.
    /// </summary>
    public ProfilesDocument Initialize()
    {
        if (!File.Exists(ProfilesFilePath))
        {
            var initial = new ProfilesDocument();
            Save(initial);
            CurrentDocument = initial;
        }
        else if (TryReadProfilesFromDisk(out ProfilesDocument? loaded, out string? error) && loaded is not null)
        {
            CurrentDocument = loaded;
        }
        else if (!string.IsNullOrEmpty(error))
        {
            ConfigLoadError?.Invoke(this, error);
        }

        StartWatcher();
        return CurrentDocument;
    }

    /// <summary>
    /// Atomically writes profiles.json next to the executable while suppressing redundant self-reload events.
    /// </summary>
    public void Save(ProfilesDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        SanitizeDocument(document);

        string json = JsonSerializer.Serialize(document, SerializerOptions);
        string hash = ComputeSha256(json);

        lock (_gate)
        {
            _lastWrittenHash = hash;
            _suppressSelfWriteUntil = DateTimeOffset.UtcNow.AddMilliseconds(900);

            AtomicWriteText(ProfilesFilePath, json);
            CurrentDocument = CloneDocument(document);
        }
    }

    /// <summary>
    /// Parses either a root ProfilesDocument object or a bare ProfileRule[] JSON array.
    /// </summary>
    public static ProfilesDocument ParseProfilesJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new ProfilesDocument();
        }

        using JsonDocument doc = JsonDocument.Parse(json, new JsonDocumentOptions
        {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip
        });

        ProfilesDocument result;
        if (doc.RootElement.ValueKind == JsonValueKind.Array)
        {
            List<ProfileRule> rules = JsonSerializer.Deserialize<List<ProfileRule>>(json, SerializerOptions) ?? new();
            result = new ProfilesDocument { Profiles = rules };
        }
        else
        {
            result = JsonSerializer.Deserialize<ProfilesDocument>(json, SerializerOptions) ?? new ProfilesDocument();
        }

        SanitizeDocument(result);
        return result;
    }

    #region Crash Recovery Persistence (recovery.json)

    public void SaveRecoverySnapshot(BaselineSnapshot snapshot)
    {
        try
        {
            string json = JsonSerializer.Serialize(snapshot, SerializerOptions);
            AtomicWriteText(RecoveryFilePath, json);
        }
        catch
        {
            // Never crash foreground flow if disk is temporarily read-only.
        }
    }

    public BaselineSnapshot? TryLoadRecoverySnapshot()
    {
        try
        {
            if (!File.Exists(RecoveryFilePath))
            {
                return null;
            }

            string json = File.ReadAllText(RecoveryFilePath, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(json))
            {
                return null;
            }

            return JsonSerializer.Deserialize<BaselineSnapshot>(json, SerializerOptions);
        }
        catch
        {
            return null;
        }
    }

    public void DeleteRecoverySnapshot()
    {
        TryDeleteFile(RecoveryFilePath);
        TryDeleteFile(RecoveryFilePath + ".tmp");
    }

    #endregion

    #region Start With Windows (HKCU\...\Run)

    public bool IsStartWithWindowsEnabled()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(StartupRegistryKeyPath, writable: false);
            string? value = key?.GetValue(StartupValueName) as string;
            return !string.IsNullOrWhiteSpace(value);
        }
        catch
        {
            return false;
        }
    }

    public bool SetStartWithWindows(bool enabled)
    {
        try
        {
            using RegistryKey key = Registry.CurrentUser.CreateSubKey(StartupRegistryKeyPath, writable: true);
            if (enabled)
            {
                string? exePath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exePath))
                {
                    exePath = Path.Combine(_baseDirectory, "DisplayProfileSwitcher.exe");
                }

                key.SetValue(StartupValueName, $"\"{exePath}\"", RegistryValueKind.String);
            }
            else
            {
                key.DeleteValue(StartupValueName, throwOnMissingValue: false);
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    #endregion

    private void StartWatcher()
    {
        StopWatcher();

        try
        {
            _debounceTimer = new System.Threading.Timer(OnDebounceElapsed, null, Timeout.Infinite, Timeout.Infinite);

            _watcher = new FileSystemWatcher(_baseDirectory, ProfilesFileName)
            {
                NotifyFilter = NotifyFilters.FileName |
                               NotifyFilters.LastWrite |
                               NotifyFilters.Size |
                               NotifyFilters.CreationTime,
                IncludeSubdirectories = false,
                EnableRaisingEvents = true
            };

            _watcher.Changed += OnWatcherEvent;
            _watcher.Created += OnWatcherEvent;
            _watcher.Renamed += OnWatcherRenamed;
        }
        catch
        {
            // Directory watching unavailable (e.g. disconnected network share).
        }
    }

    private void StopWatcher()
    {
        if (_watcher is not null)
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Changed -= OnWatcherEvent;
            _watcher.Created -= OnWatcherEvent;
            _watcher.Renamed -= OnWatcherRenamed;
            _watcher.Dispose();
            _watcher = null;
        }

        if (_debounceTimer is not null)
        {
            _debounceTimer.Dispose();
            _debounceTimer = null;
        }
    }

    private void OnWatcherEvent(object sender, FileSystemEventArgs e)
    {
        ScheduleDebouncedReload();
    }

    private void OnWatcherRenamed(object sender, RenamedEventArgs e)
    {
        if (string.Equals(e.Name, ProfilesFileName, StringComparison.OrdinalIgnoreCase))
        {
            ScheduleDebouncedReload();
        }
    }

    private void ScheduleDebouncedReload()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            _debounceTimer?.Change(DebounceMilliseconds, Timeout.Infinite);
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void OnDebounceElapsed(object? state)
    {
        if (_disposed || !File.Exists(ProfilesFilePath))
        {
            return;
        }

        if (!TryReadRawTextWithRetry(ProfilesFilePath, out string? rawJson) || rawJson is null)
        {
            return;
        }

        string incomingHash = ComputeSha256(rawJson);

        lock (_gate)
        {
            if (DateTimeOffset.UtcNow <= _suppressSelfWriteUntil &&
                string.Equals(incomingHash, _lastWrittenHash, StringComparison.Ordinal))
            {
                return;
            }
        }

        try
        {
            ProfilesDocument parsed = ParseProfilesJson(rawJson);
            lock (_gate)
            {
                _lastWrittenHash = incomingHash;
                CurrentDocument = parsed;
            }

            ConfigReloaded?.Invoke(this, CloneDocument(parsed));
        }
        catch (Exception ex)
        {
            ConfigLoadError?.Invoke(this, $"Ignored invalid edits in {ProfilesFileName}: {ex.Message}");
        }
    }

    private bool TryReadProfilesFromDisk(out ProfilesDocument? document, out string? error)
    {
        document = null;
        error = null;

        if (!TryReadRawTextWithRetry(ProfilesFilePath, out string? rawJson) || rawJson is null)
        {
            error = $"Unable to read {ProfilesFileName}.";
            return false;
        }

        try
        {
            ProfilesDocument parsed = ParseProfilesJson(rawJson);
            lock (_gate)
            {
                _lastWrittenHash = ComputeSha256(rawJson);
            }

            document = parsed;
            return true;
        }
        catch (Exception ex)
        {
            error = $"Syntax error in {ProfilesFileName}: {ex.Message}";
            return false;
        }
    }

    private static bool TryReadRawTextWithRetry(string path, out string? content)
    {
        content = null;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                using var stream = new FileStream(
                    path,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                content = reader.ReadToEnd();
                return true;
            }
            catch (IOException) when (attempt < 3)
            {
                Thread.Sleep(60);
            }
            catch
            {
                return false;
            }
        }

        return false;
    }

    private static void SanitizeDocument(ProfilesDocument doc)
    {
        doc.Profiles ??= new List<ProfileRule>();

        foreach (ProfileRule rule in doc.Profiles)
        {
            rule.Name = string.IsNullOrWhiteSpace(rule.Name) ? "Unnamed Profile" : rule.Name.Trim();
            rule.ProcessNames ??= Array.Empty<string>();
            rule.ProcessNames = rule.ProcessNames
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p => p.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            rule.TargetMonitor = string.IsNullOrWhiteSpace(rule.TargetMonitor)
                ? null
                : rule.TargetMonitor.Trim();

            if (rule.RefreshRateHz.HasValue && rule.RefreshRateHz.Value <= 1)
            {
                rule.RefreshRateHz = null;
            }

            if (rule.PowerPlanGuid.HasValue && rule.PowerPlanGuid.Value == Guid.Empty)
            {
                rule.PowerPlanGuid = null;
            }

            if (rule.Brightness.HasValue)
            {
                rule.Brightness = Math.Clamp(rule.Brightness.Value, 0, 100);
            }
        }
    }

    private static ProfilesDocument CloneDocument(ProfilesDocument source)
    {
        return new ProfilesDocument
        {
            AutoRestoreOnCrash = source.AutoRestoreOnCrash,
            Profiles = source.Profiles.Select(p => p.Clone()).ToList()
        };
    }

    private static void AtomicWriteText(string destinationPath, string content)
    {
        string tempPath = destinationPath + ".tmp";
        File.WriteAllText(tempPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(tempPath, destinationPath, overwrite: true);
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
        }
    }

    private static string ComputeSha256(string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        byte[] digest = SHA256.HashData(bytes);
        return Convert.ToHexString(digest);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        StopWatcher();
    }
}
