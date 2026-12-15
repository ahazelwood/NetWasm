// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using NetWasm.Compiler.Analysis;
using NetWasm.Compiler.Analysis.Activation;
using NetWasm.Compiler.Core;

namespace NetWasm.Compiler.Tests;

// Which placeholder a call reaches, as the activation and marked-member reducers ask: only a call instruction calls one,
// and a call whose operand names no method calls nothing.
public sealed class AnnotatedActivationApisTests
{
    private static readonly AssemblyIdentity Assembly = new("Placeholders");
    private static readonly CliTypeIdentity Activator = CliTypeIdentity.Named(Assembly, "System", "Activator", false);
    private static readonly CliTypeIdentity Marked = CliTypeIdentity.Named(Assembly, "System.Reflection", "MarkedMembers", false);
    private static readonly CliTypeIdentity Other = CliTypeIdentity.Named(Assembly, "System", "Other", false);

    [Fact]
    public void ACallGivesTheMethodItCalls()
    {
        var method = Method("ConstructAnnotated", Activator);
        var calls = new Calls(method);

        Assert.Equal(method.Definition.Key, AnnotatedActivationApis.Called(calls, Instruction(CilOperation.Call)));
        // Another instruction calls nothing, though its operand names the method.
        Assert.Null(AnnotatedActivationApis.Called(calls, Instruction(CilOperation.CallVirtual)));
        // A call the resolver cannot name calls nothing.
        Assert.Null(AnnotatedActivationApis.Called(new Calls(null), Instruction(CilOperation.Call)));
    }

    [Theory]
    [InlineData("ConstructAnnotated", "Activator", 0, true)]
    [InlineData("CreateAnnotatedInstance", "Activator", 0, true)]
    [InlineData("CreateAnnotatedInstance", "Activator", 1, false)]
    [InlineData("CreateInstance", "Activator", 0, false)]
    [InlineData("Constructor", "MarkedMembers", 0, true)]
    [InlineData("IsParamArray", "MarkedMembers", 0, true)]
    [InlineData("Default", "MarkedMembers", 0, true)]
    [InlineData("Value", "MarkedMembers", 0, true)]
    [InlineData("Value", "MarkedMembers", 1, false)]
    [InlineData("Other", "MarkedMembers", 0, false)]
    [InlineData("Value", "Other", 0, false)]
    public void OnlyThePlaceholdersArePlaceholders(string name, string type, int arity, bool placeholder)
    {
        var owner = type switch { "Activator" => Activator, "MarkedMembers" => Marked, _ => Other };

        Assert.Equal(placeholder, AnnotatedActivationApis.IsPlaceholder(Method(name, owner, arity)));
    }

    private static CilInstruction Instruction(CilOperation operation) =>
        new(0, 5, operation, new CilOperand.None());

    private static MethodInstanceModel Method(string name, CliTypeIdentity owner, int arity = 0)
    {
        var signature = new MethodSignatureModel(CliValueKind.ManagedReference, [CliValueKind.ManagedReference]);
        return new(new(new(Assembly, 0x06000001), new(Assembly, 0x02000001), name, true, signature, 1)
        {
            GenericArity = arity,
        }, owner, [], signature);
    }

    private sealed class Calls(MethodInstanceModel? method) : ICalledMethodResolver
    {
        public MethodInstanceModel? Resolve(CilInstruction instruction) => method;
    }
}
