// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

namespace NetWasm.Hosting.Build.JavaScript;

public sealed class ProcessJavaScriptBundler : IJavaScriptBundler
{
    private readonly IJavaScriptProcessRunner _process;

    public ProcessJavaScriptBundler()
        : this(new JavaScriptProcessRunner())
    {
    }

    internal ProcessJavaScriptBundler(IJavaScriptProcessRunner process)
    {
        _process = process ?? throw new ArgumentNullException(nameof(process));
    }

    public void Bundle(JavaScriptBundleRequest request)
    {
        Validate(request);
        Directory.CreateDirectory(Path.GetDirectoryName(request.OutputPath)!);
        _process.Run(new(
            request.NodePath,
            request.CommandPath,
            [
                "bundle",
                request.EntryPath,
                "--output",
                request.OutputPath,
                "--platform",
                request.Platform,
                "--minify",
                request.Minify ? "true" : "false",
                .. WorkerArguments(request.Worker),
            ],
            "JavaScript bundler"));
        if (!File.Exists(request.OutputPath) || request.Worker is { } worker && !File.Exists(worker.OutputPath))
        {
            throw new InvalidOperationException(
                "The NetWasm JavaScript bundler produced no output.");
        }
    }

    private static string[] WorkerArguments(JavaScriptWorkerBundle? worker) =>
        worker is null ? [] : ["--worker", worker.EntryPath, "--worker-output", worker.OutputPath];

    private static void Validate(JavaScriptBundleRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireAbsolute(request.NodePath, request.CommandPath, request.EntryPath, request.OutputPath);
        if (request.Platform is not ("browser" or "node"))
        {
            throw new ArgumentException(
                "The JavaScript bundle platform must be browser or node.",
                nameof(request));
        }
        if (request.Worker is not { } worker) return;
        RequireAbsolute(worker.EntryPath, worker.OutputPath);
        if (request.Platform != "browser")
        {
            throw new ArgumentException("Only a browser page shares its JavaScript bundle with a worker.", nameof(request));
        }
    }

    private static void RequireAbsolute(params string[] paths)
    {
        foreach (var path in paths)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            if (!Path.IsPathFullyQualified(path))
            {
                throw new ArgumentException("JavaScript bundle paths must be absolute.", nameof(paths));
            }
        }
    }
}
