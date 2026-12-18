// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Hashing;
using NetWasm.Compiler.Analysis.DispatchProxies;
using NetWasm.Compiler.Core;

namespace NetWasm.Compiler.Pipeline;

// Repeats a compile whose program creates DispatchProxy instances for pairs the loaded classes lack, with the assembly of
// their classes (DispatchProxyAssemblyRequired) as one more reference. Each repeat's assembly has a class for every pair
// the last one had and the ones it lacked, and a program names finitely many pairs, so the repeats end without a count to
// cap them. A repeat that asks for an assembly it asked for before has not grown it: the classes it was given did not
// answer its pairs, a compiler defect (NW1011), not a reason to stop counting. A compile that creates no proxy runs once,
// as it always has, and references nothing more.
//
// The assembly is written to a file, so that a reproduction command and every reader of a reference's path see an
// ordinary assembly: under the compile's intermediate directory, or the temporary directory, in a folder named by its
// content, so equal assemblies share a file and a compile never overwrites one another compile reads.
internal sealed class DispatchProxyRecompilingExecutor(ICompilationPipelineExecutor executor) : ICompilationPipelineExecutor
{
    private readonly ICompilationPipelineExecutor _executor = executor ?? throw new ArgumentNullException(nameof(executor));

    public CompilationOutcome Execute(CompilerOptions options, bool serveFromLastCompile = false)
    {
        ArgumentNullException.ThrowIfNull(options);
        var original = options;
        var asked = new HashSet<string>(StringComparer.Ordinal);
        // Ends: each repeat asks for a strictly larger set of classes, one per pair, and a program names finitely many
        // pairs. A repeat that asks for a set it asked for before is a compiler defect (NW1011), not a reason to go round
        // again.
        while (true)
        {
            try
            {
                return _executor.Execute(options, serveFromLastCompile);
            }
            catch (DispatchProxyAssemblyRequired required)
            {
                if (!asked.Add(Hash(required.Image)))
                {
                    throw new CompilerException(new CompilerDiagnostic(DiagnosticCode.CompilerInvariant,
                        "A compile asked again for DispatchProxy classes it was given: they did not answer its pairs."));
                }
                options = original with { ReferencePaths = original.ReferencePaths.Add(Store(required.Image, original)) };
            }
        }
    }

    private static string Hash(byte[] image) => Convert.ToHexString(XxHash128.Hash(image)).ToLowerInvariant();

    internal static string Store(byte[] image, CompilerOptions options)
    {
        var hash = Hash(image);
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
