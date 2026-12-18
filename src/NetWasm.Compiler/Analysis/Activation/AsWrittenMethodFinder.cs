// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using System;
using System.Collections.Generic;
using System.Linq;
using NetWasm.Compiler.ControlFlow;
using NetWasm.Compiler.Core;

namespace NetWasm.Compiler.Analysis.Activation;

// The methods whose IL a reached body holds: its own method, and each method the inliner copied into it
// (CilMethodBody.InlinedInstances, which holds what the copies had copied in). Their bodies as written
// (IOriginalBodyReader) hold every site the reached body has, each in the method that wrote it.
internal interface IAsWrittenMethodFinder
{
    IEnumerable<MethodInstanceModel> Find(ManagedMethodBody reached);
}

// Finder: one reached body at a time, its own method first, then its copies by name, so every compile reads them in
// one order.
internal sealed class AsWrittenMethodFinder : IAsWrittenMethodFinder
{
    public IEnumerable<MethodInstanceModel> Find(ManagedMethodBody reached)
    {
        ArgumentNullException.ThrowIfNull(reached);
        return [reached.Method, .. reached.Body.InlinedInstances
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => pair.Value)];
    }
}
