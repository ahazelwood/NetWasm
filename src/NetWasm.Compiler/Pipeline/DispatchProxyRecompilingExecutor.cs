// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using System;
using System.IO;
using System.IO.Hashing;
using NetWasm.Compiler.Analysis.DispatchProxies;

namespace NetWasm.Compiler.Pipeline;

// Repeats a compile whose program creates DispatchProxy instances for pairs the loaded classes lack, with the assembly of
// their classes (DispatchProxyAssemblyRequired) as one more reference. Each repeat's assembly has a class for every pair
// the last one had and the ones it lacked, so the repeats end; the bound only guards against a defect that would not. A
// compile that creates no proxy runs once, as it always has, and references nothing more.
//
// The assembly is written to a file, so that a reproduction command and every reader of a reference's path see an
// ordinary assembly: under the compile's intermediate directory, or the temporary directory, in a folder named by its
// content, so equal assemblies share a file and a compile never overwrites one another compile reads.
internal sealed class DispatchProxyRecompilingExecutor(ICompilationPipelineExecutor executor) : ICompilationPipelineExecutor
{
    internal const int MaximumRepeats = 16;

    private readonly ICompilationPipelineExecutor _executor = executor ?? throw new ArgumentNullException(nameof(executor));

    public CompilationOutcome Execute(CompilerOptions options, bool serveFromLastCompile = false)
    {
        ArgumentNullException.ThrowIfNull(options);
        var original = options;
        for (var repeat = 0; ; repeat++)
        {
            try
            {
                return _executor.Execute(options, serveFromLastCompile);
            }
            catch (DispatchProxyAssemblyRequired required) when (repeat < MaximumRepeats)
            {
                options = original with { ReferencePaths = original.ReferencePaths.Add(Store(required.Image, original)) };
            }
        }
    }

    internal static string Store(byte[] image, CompilerOptions options)
    {
        var hash = Convert.ToHexString(XxHash128.Hash(image)).ToLowerInvariant();
        var root = options.IntermediateOutputPath is { Length: > 0 } intermediate
            ? Path.Combine(intermediate, "dispatch-proxies")
            : Path.Combine(Path.GetTempPath(), "netwasm-dispatch-proxies");
        var directory = Path.Combine(root, hash);
        var path = Path.Combine(directory, DispatchProxyAssemblyWriter.AssemblyName + ".dll");
        Directory.CreateDirectory(directory);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllBytes(temporary, image);
        try
        {
            File.Move(temporary, path);
        }
        catch (IOException) when (File.Exists(path))
        {
            // This or another compile wrote the same content first: the name is its content's hash.
            File.Delete(temporary);
        }
        return path;
    }
}
