// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

namespace NetWasm.Hosting.Build.JavaScript;

public sealed record JavaScriptBundleRequest(
    string NodePath,
    string CommandPath,
    string EntryPath,
    string OutputPath,
    string Platform,
    bool Minify)
{
    /// <summary>The host of a worker, bundled with this page's so that the two share its code, or null.</summary>
    public JavaScriptWorkerBundle? Worker { get; init; }
}

/// <summary>A worker's bundle, which imports the page's from the same folder.</summary>
public sealed record JavaScriptWorkerBundle(string EntryPath, string OutputPath);

public interface IJavaScriptBundler
{
    void Bundle(JavaScriptBundleRequest request);
}
