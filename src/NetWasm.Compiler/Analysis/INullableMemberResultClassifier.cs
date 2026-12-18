// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using NetWasm.Compiler.Core;

namespace NetWasm.Compiler.Analysis;

// How member execution can box a nullable member result: as its underlying scalar or as its underlying struct.
// Anything else, a type that is not a closed nullable included, it cannot.
internal interface INullableMemberResultClassifier
{
    NullableMemberResult Classify(CliTypeIdentity type);
}

internal enum NullableMemberResult
{
    Unsupported,
    Scalar,
    Struct,
}
