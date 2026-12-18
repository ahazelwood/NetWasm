// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

namespace NetWasm.Compiler.Tests.Correctness;

/// <summary>
/// Names the bash that runs the repository's eng/*.sh scripts. A bare "bash" is not safe on Windows: CreateProcess searches
/// System32 before PATH, so it starts WSL's bash.exe, which strips the backslashes from a Windows script path and cannot
/// enter a volume-mount-point working directory. NETWASM_BASH wins; otherwise the first bash.exe on PATH outside
/// System32/WindowsApps (Git Bash); otherwise "bash".
/// </summary>
internal static class BashLocator
{
    internal const string EnvironmentVariable = "NETWASM_BASH";

    internal static string Resolve() => Resolve(
        OperatingSystem.IsWindows(),
        Environment.GetEnvironmentVariable(EnvironmentVariable),
        Environment.GetEnvironmentVariable("PATH"),
        Environment.GetEnvironmentVariable("SystemRoot"),
        File.Exists);

    internal static string Resolve(
        bool windows, string? configured, string? path, string? systemRoot, Func<string, bool> exists)
    {
        if (!string.IsNullOrWhiteSpace(configured))
            return configured;
        if (!windows || string.IsNullOrEmpty(path))
            return "bash";
        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var trimmed = directory.Trim('"');
            if (trimmed.Length == 0
                || (!string.IsNullOrEmpty(systemRoot) && trimmed.StartsWith(systemRoot, StringComparison.OrdinalIgnoreCase))
                || trimmed.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase))
                continue;
            var candidate = Path.Combine(trimmed, "bash.exe");
            if (exists(candidate))
                return candidate;
        }
        return "bash";
    }
}
