using System.Diagnostics;
using DisplayProfileSwitcher.Models;

namespace DisplayProfileSwitcher.Services;

/// <summary>
/// Lightweight background process monitor driven by a 1.5-second PeriodicTimer.
/// Disposes all Win32 Process wrappers on every cycle to keep memory and handle counts minimal.
/// </summary>
public sealed class ProcessWatcherService : IDisposable
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(1500);

    private static readonly HashSet<string> IgnoredSystemProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Idle",
        "System",
        "Registry",
        "smss",
        "csrss",
        "wininit",
        "services",
        "lsass",
        "svchost",
        "fontdrvhost",
        "dwm",
        "conhost",
        "sihost",
        "taskhostw",
        "RuntimeBroker",
        "SearchHost",
        "StartMenuExperienceHost",
        "ShellExperienceHost",
        "TextInputHost",
        "ctfmon",
        "dllhost",
        "WmiPrvSE",
        "Memory Compression"
    };

    private readonly object _rulesLock = new();
    private readonly object _evalLock = new();
    private List<CompiledRule> _compiledRules = new();
    private CancellationTokenSource? _cts;
    private Task? _loopTask;
    private bool _disposed;

    public readonly record struct ProcessMatchResult(ProfileRule? MatchedRule, string? MatchedProcessName);

    private sealed record CompiledRule(ProfileRule Rule, string[] NormalizedProcesses, int OriginalOrder);

    public event EventHandler<ProcessMatchResult>? MatchEvaluated;

    /// <summary>
    /// Replaces the active rule table, pre-sorting by Priority descending for O(1) process evaluation.
    /// </summary>
    public void UpdateRules(IEnumerable<ProfileRule> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);

        List<CompiledRule> compiled = CompileRules(rules);

        lock (_rulesLock)
        {
            _compiledRules = compiled;
        }
    }

    public void Start()
    {
        if (_disposed || _loopTask is not null)
        {
            return;
        }

        _cts = new CancellationTokenSource();
        CancellationToken token = _cts.Token;
        _loopTask = Task.Run(() => RunTimerLoopAsync(token), token);
    }

    public void Stop()
    {
        CancellationTokenSource? cts = _cts;
        _cts = null;

        if (cts is not null)
        {
            try
            {
                cts.Cancel();
            }
            catch
            {
            }
            finally
            {
                cts.Dispose();
            }
        }

        _loopTask = null;
    }

    /// <summary>
    /// Triggers an immediate process scan outside the 1.5-second cadence (e.g., after profiles.json reloads).
    /// </summary>
    public void RequestImmediateEvaluation()
    {
        if (_disposed)
        {
            return;
        }

        _ = Task.Run(EvaluateOnce);
    }

    /// <summary>
    /// Pure rule-matching engine against a snapshot of running process names (also directly testable).
    /// </summary>
    public static ProcessMatchResult MatchBestProfile(
        IEnumerable<ProfileRule> rules,
        IReadOnlySet<string> runningNormalizedProcessNames)
    {
        List<CompiledRule> compiled = CompileRules(rules);
        return MatchCompiledRules(compiled, runningNormalizedProcessNames);
    }

    /// <summary>
    /// Returns sorted running user-space executable names (with .exe suffix) for the Settings quick-picker,
    /// prioritizing processes with visible main windows.
    /// </summary>
    public static IReadOnlyList<string> GetRunningCandidateExecutables()
    {
        string currentProc = Process.GetCurrentProcess().ProcessName;
        var windowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var background = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        Process[] processes = Process.GetProcesses();
        try
        {
            foreach (Process proc in processes)
            {
                try
                {
                    string name = proc.ProcessName;
                    if (string.IsNullOrWhiteSpace(name) ||
                        IgnoredSystemProcessNames.Contains(name) ||
                        string.Equals(name, currentProc, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    string exeName = $"{name}.exe";
                    if (proc.MainWindowHandle != IntPtr.Zero)
                    {
                        windowed.Add(exeName);
                    }
                    else
                    {
                        background.Add(exeName);
                    }
                }
                catch
                {
                    // Process exited during inspection; ignore safely.
                }
            }
        }
        finally
        {
            DisposeAllProcesses(processes);
        }

        var result = new List<string>(windowed.Count + background.Count);
        result.AddRange(windowed.OrderBy(n => n, StringComparer.OrdinalIgnoreCase));
        result.AddRange(background
            .Where(n => !windowed.Contains(n))
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase));

        return result;
    }

    private async Task RunTimerLoopAsync(CancellationToken cancellationToken)
    {
        EvaluateOnce();

        using var timer = new PeriodicTimer(PollInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                EvaluateOnce();
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void EvaluateOnce()
    {
        if (_disposed)
        {
            return;
        }

        lock (_evalLock)
        {
            List<CompiledRule> snapshot;
            lock (_rulesLock)
            {
                snapshot = _compiledRules;
            }

            if (snapshot.Count == 0)
            {
                MatchEvaluated?.Invoke(this, new ProcessMatchResult(null, null));
                return;
            }

            HashSet<string> runningProcesses = CaptureRunningProcessNames();
            ProcessMatchResult match = MatchCompiledRules(snapshot, runningProcesses);
            MatchEvaluated?.Invoke(this, match);
        }
    }

    private static List<CompiledRule> CompileRules(IEnumerable<ProfileRule> rules)
    {
        var list = new List<CompiledRule>();
        int index = 0;

        foreach (ProfileRule rule in rules)
        {
            int order = index++;
            if (!rule.Enabled)
            {
                continue;
            }

            IReadOnlyList<string> normalized = rule.GetNormalizedProcessNames();
            if (normalized.Count == 0)
            {
                continue;
            }

            list.Add(new CompiledRule(rule.Clone(), normalized.ToArray(), order));
        }

        return list
            .OrderByDescending(r => r.Rule.Priority)
            .ThenBy(r => r.OriginalOrder)
            .ToList();
    }

    private static ProcessMatchResult MatchCompiledRules(
        List<CompiledRule> compiledRules,
        IReadOnlySet<string> runningProcessNames)
    {
        if (compiledRules.Count == 0 || runningProcessNames.Count == 0)
        {
            return new ProcessMatchResult(null, null);
        }

        foreach (CompiledRule candidate in compiledRules)
        {
            foreach (string targetProc in candidate.NormalizedProcesses)
            {
                if (runningProcessNames.Contains(targetProc))
                {
                    return new ProcessMatchResult(candidate.Rule, $"{targetProc}.exe");
                }
            }
        }

        return new ProcessMatchResult(null, null);
    }

    private static HashSet<string> CaptureRunningProcessNames()
    {
        Process[] processes = Process.GetProcesses();
        var names = new HashSet<string>(processes.Length, StringComparer.OrdinalIgnoreCase);

        try
        {
            foreach (Process proc in processes)
            {
                try
                {
                    string name = proc.ProcessName;
                    if (!string.IsNullOrEmpty(name))
                    {
                        names.Add(name);
                    }
                }
                catch
                {
                }
            }
        }
        finally
        {
            DisposeAllProcesses(processes);
        }

        return names;
    }

    private static void DisposeAllProcesses(Process[] processes)
    {
        foreach (Process proc in processes)
        {
            try
            {
                proc.Dispose();
            }
            catch
            {
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stop();
    }
}
