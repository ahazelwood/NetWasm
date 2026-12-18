// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using System;
using System.Collections.Concurrent;
using NetWasm.Compiler.ControlFlow;
using NetWasm.Compiler.Core;
using NetWasm.Compiler.Metadata;

namespace NetWasm.Compiler.Analysis.Activation;

// A method's body as the program wrote it: its IL as metadata holds it, read for the method's instance, before any
// specialization, constant argument reduction or inlining.
internal interface IOriginalBodyReader
{
    // Null where the IL cannot be read (it names a member or assembly the program lacks), which is the method's own
    // failure, reported where the method is compiled.
    ValidatedControlFlowGraph? Read(MethodInstanceModel method);
}

// Reader: the analyses that answer reflection from the types a program names (the activation and marked-member
// analyses, MakeGenericType's sites) read each site in the body that wrote it, so what they find is the same at every
// optimization level. The optimizers change what a reached body shows, and do so only at some levels: the inliner copies
// a helper's body into its callers (O3), so a Type parameter becomes the caller's typeof there; constant argument
// reduction (O2, O3, Os, Oz) specializes a helper on the constants its callers pass; folding removes branches. The IL is
// none of those, so a site that passes a parameter passes a parameter at every level, and a typeof is a typeof at every
// level. A site in a branch O3 folds away is still read, so O3 may keep a little more than it needs, and nothing it
// answers differs; a method only None or O0 reaches never runs at O3. Which methods are read is the program's reached
// methods and the methods their bodies copied in (IAsWrittenMethodFinder), which the levels share for the same reason.
// Each instance is read once for the compile: its IL never changes, whatever round reads it. A known-argument copy (Oz
// copies a method for the constants its callers pass) holds its method's IL, read once with the method's: the copy's
// constants are its callers', which a site as written does not see.
internal sealed class OriginalBodyReader : IOriginalBodyReader
{
    private readonly ICalleeMethodBodyReader _bodies;
    private readonly IControlFlowGraphBuilder _graphs;
    private readonly ITypedStackValidator _stacks;
    private readonly ConcurrentDictionary<string, ValidatedControlFlowGraph?> _read = new(StringComparer.Ordinal);

    public OriginalBodyReader(ICalleeMethodBodyReader bodies, IControlFlowGraphBuilder graphs, ITypedStackValidator stacks)
    {
        _bodies = bodies ?? throw new ArgumentNullException(nameof(bodies));
        _graphs = graphs ?? throw new ArgumentNullException(nameof(graphs));
        _stacks = stacks ?? throw new ArgumentNullException(nameof(stacks));
    }

    public ValidatedControlFlowGraph? Read(MethodInstanceModel method)
    {
        ArgumentNullException.ThrowIfNull(method);
        var written = method.WithoutKnownArguments();
        return _read.GetOrAdd(written.CanonicalName, static (_, state) =>
            state.Reader._bodies.TryReadMethodBody(state.Method, out var body)
                ? state.Reader._stacks.Validate(state.Reader._graphs.Build(body))
                : null, (Reader: this, Method: written));
    }
}
