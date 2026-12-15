// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using System;
using System.Linq;
using NetWasm.Compiler;
using NetWasm.Compiler.Core;
using NetWasm.Compiler.Metadata;

namespace NetWasm.Compiler.Analysis;

// Activator.CreateInstance<T>() is managed code, as upstream's: it asks HasDefaultConstructor<T>()
// and HasNonPublicDefaultConstructor<T>() about the closed T, and constructs through
// CreateDefaultInstance<T>() inside the handler that wraps a constructor's exception in
// TargetInvocationException. This rule answers both questions and replaces the construction as
// .NET classifies T: a value type is constructed, or takes its zero value when it declares no
// parameterless constructor; a concrete class with a public parameterless constructor is
// constructed; a non-public parameterless constructor is reported as such; string, arrays,
// interfaces, abstract classes and classes without a parameterless constructor leave the managed
// body to throw what .NET throws for them. A delegate to CreateInstance<T> runs the same body.
// CreateNonPublicDefaultInstance<T>() constructs through a non-public parameterless constructor, for
// Activator.CreateInstance(Type, nonPublic: true); for any other T it keeps its throwing body.
internal sealed class ActivatorCallRewriter(
    ITypeDefinitionResolver typeDefinitions,
    IMethodRepository methods,
    IMethodInstanceResolver methodInstances,
    ISymbolFormatter symbols) : IMethodRewriteRule
{
    private readonly ActivatorConstructionClassifier _constructions = new(typeDefinitions, methods, methodInstances, symbols);

    public CilMethodBody Rewrite(CilMethodBody body)
    {
        var instructions = body.Instructions.ToArray();
        var changed = false;
        for (var index = 0; index < instructions.Length; index++)
        {
            var call = instructions[index];
            if (call.Operation != CilOperation.Call ||
                call.Operand is not CilOperand.MethodInstance activator ||
                symbols.Format(activator.Value.Definition.DeclaringType) !=
                    "System.Activator" ||
                activator.Value.Definition.Name is not
                    ("HasDefaultConstructor" or "HasNonPublicDefaultConstructor" or "CreateDefaultInstance" or
                    "CreateNonPublicDefaultInstance"))
            {
                continue;
            }
            var createdType = AssertSingleClosedArgument(activator.Value);
            var (kind, constructor) = _constructions.Classify(createdType);
            switch (activator.Value.Definition.Name, kind)
            {
                case ("HasDefaultConstructor", _):
                    instructions[index] = Constant(call, kind is ActivatorConstruction.ZeroValue or ActivatorConstruction.Constructor);
                    break;
                case ("HasNonPublicDefaultConstructor", _):
                    instructions[index] = Constant(call, kind is ActivatorConstruction.NonPublicConstructor);
                    break;
                case ("CreateNonPublicDefaultInstance", not ActivatorConstruction.NonPublicConstructor):
                    // Activator.CreateInstance(Type, nonPublic: true) asks for this only for a T whose parameterless
                    // constructor is non-public; any other T keeps the managed body.
                    continue;
                case ("CreateNonPublicDefaultInstance", _):
                case (_, ActivatorConstruction.Constructor):
                    instructions[index] = call with
                    {
                        Operation = CilOperation.NewObject,
                        Operand = new CilOperand.MethodInstance(constructor!),
                    };
                    break;
                case (_, ActivatorConstruction.ZeroValue):
                    instructions[index] = call with
                    {
                        Operation = CilOperation.DefaultValue,
                        Operand = new CilOperand.TypeIdentity(createdType),
                    };
                    break;
                default:
                    // The managed wrapper throws for this T before it constructs.
                    continue;
            }
            changed = true;
        }
        return changed ? body with { Instructions = [.. instructions] } : body;
    }

    private static CilInstruction Constant(CilInstruction call, bool value) => call with
    {
        Operation = CilOperation.LoadInt32,
        Operand = new CilOperand.ConstantI4(value ? 1 : 0),
    };

    private static CliTypeIdentity AssertSingleClosedArgument(MethodInstanceModel method)
    {
        if (method.MethodArguments.Length != 1 ||
            method.MethodArguments[0].ContainsGenericParameters)
        {
            throw new CompilerException(new CompilerDiagnostic(
                DiagnosticCode.UnsupportedMetadata,
                "Activator.CreateInstance<T>() requires one closed type argument"));
        }
        return method.MethodArguments[0];
    }
}
