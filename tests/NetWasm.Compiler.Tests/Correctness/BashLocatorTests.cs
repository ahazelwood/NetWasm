// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

namespace NetWasm.Compiler.Tests.Correctness;

public sealed class BashLocatorTests
{
    private const string Path = @"C:\Windows\system32;C:\Users\u\AppData\Local\Microsoft\WindowsApps;D:\tools\shims;C:\Program Files\Git\usr\bin";

    [Fact]
    public void ConfiguredBashWins() =>
        Assert.Equal(@"X:\b.exe", BashLocator.Resolve(true, @"X:\b.exe", Path, @"C:\Windows", _ => true));

    [Fact]
    public void WindowsSkipsSystem32AndWindowsApps() =>
        Assert.Equal(@"C:\Program Files\Git\usr\bin\bash.exe",
            BashLocator.Resolve(true, null, Path, @"C:\Windows", p => !p.StartsWith(@"D:\tools\shims", StringComparison.Ordinal)
                && (p.StartsWith(@"C:\Program Files\Git", StringComparison.Ordinal) || p.StartsWith(@"C:\Windows", StringComparison.Ordinal) || p.Contains("WindowsApps"))));

    [Fact]
    public void NonWindowsOrNothingFoundUsesBareBash()
    {
        Assert.Equal("bash", BashLocator.Resolve(false, null, Path, null, _ => true));
        Assert.Equal("bash", BashLocator.Resolve(true, null, Path, @"C:\Windows", _ => false));
    }
}
