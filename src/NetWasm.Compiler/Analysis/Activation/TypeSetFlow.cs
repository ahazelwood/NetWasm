// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using NetWasm.Compiler.ControlFlow;
using NetWasm.Compiler.Core;

namespace NetWasm.Compiler.Analysis.Activation;

// Strategy: which Type objects each stack slot can hold, as a set, for the places reflection over marked members reads
// a Type. Where the attribute queries' proof (AttributeProvenanceAnalyzer) keeps one exact value and loses it at a
// join, this keeps every type that reaches: both arms of `c ? typeof(A) : typeof(B)`, a local assigned on several paths,
// a static Type field (the union of every value the program stores to it, StaticTypeFields), an element of an array of
// typeofs (the element at a constant index, every element for any other), a cast. That is the trimmer's dataflow for
// [DynamicallyAccessedMembers]; and Type.GetType of a constant name names its type at build time, as the trimmer resolves
// it (ConstantTypeNames). A type it adds is one the program really passes, so marking it charges for the types
// that reach the site and no others. A call to a method that returns a Type, a string or an int is read through the
// callee's own body (Summary), so `Type.GetType(Name())` and `new Type[Count()]` answer the same whether or not an
// optimization level folded or inlined the call first: what the flow follows does not depend on the level. A value it
// cannot follow (a parameter, another call's result, an instance field) is Unknown, and adds nothing: the source's own
// annotation marks those, as the trimmer checks one method at a time.
internal sealed class TypeSetFlow(ICalledMethodResolver calls, ITypeOperandResolver types, StaticTypeFields fields,
    ConstantTypeNames names, Func<MethodInstanceModel, ValidatedControlFlowGraph?> callees)
{
    // Each callee's returned value, by method, for this flow's program.
    private readonly Dictionary<string, TypeSetValue> _returns = new(StringComparer.Ordinal);
    // The methods being summarized. A call to one of them (recursion) is Unknown, so a cycle ends.
    private readonly HashSet<string> _summarizing = new(StringComparer.Ordinal);
    // The methods whose callees have been summarized, so their next read is their last.
    private readonly HashSet<string> _expanded = new(StringComparer.Ordinal);
    // Each callee's body, built once; null for a callee the program carries no body for.
    private readonly Dictionary<string, ValidatedControlFlowGraph?> _graphs = new(StringComparer.Ordinal);
    // While a summary reads a body: the callees it calls that have no summary yet. Null outside a summary.
    private List<MethodInstanceModel>? _discovered;

    // The stack before each instruction, by offset; an instruction no path reaches has none.
    internal ImmutableDictionary<int, ImmutableArray<TypeSetValue>> Analyze(ValidatedControlFlowGraph controlFlow)
    {
        ArgumentNullException.ThrowIfNull(controlFlow);
        // Arrays are followed by allocation, whatever the path: an element's set is every value any store puts there,
        // so the walk runs again until no store adds one.
        var arrays = new ArrayElements();
        while (true)
        {
            var version = arrays.Version;
            var result = Walk(controlFlow, arrays);
            if (version == arrays.Version)
            {
                return result;
            }
        }
    }

    // What a method stores to each static Type field: every value, or Unknown.
    internal IEnumerable<(EntityKey Field, TypeSetValue Value)> StaticStores(ValidatedControlFlowGraph controlFlow)
    {
        var stacks = Analyze(controlFlow);
        foreach (var instruction in controlFlow.Graph.MethodBody.Instructions)
        {
            if (instruction.Operation == CilOperation.StoreStaticField &&
                stacks.TryGetValue(instruction.Offset, out var stack))
            {
                yield return (StaticTypeFields.Key(instruction.Operand), stack[^1]);
            }
        }
    }

    private ImmutableDictionary<int, ImmutableArray<TypeSetValue>> Walk(ValidatedControlFlowGraph controlFlow,
        ArrayElements arrays)
    {
        var graph = controlFlow.Graph;
        var body = graph.MethodBody;
        // Every argument the body names, this included.
        var argumentCount = body.Instructions
            .Where(instruction => instruction.Operation is CilOperation.LoadArgument or CilOperation.StoreArgument or
                CilOperation.LoadArgumentAddress)
            .Select(instruction => ((CilOperand.Index)instruction.Operand).Value + 1)
            .DefaultIfEmpty(0)
            .Max();
        var entries = new Dictionary<int, State>();
        var pending = new Queue<int>();
        var results = ImmutableDictionary.CreateBuilder<int, ImmutableArray<TypeSetValue>>();
        Merge(graph.Entry.Index, new([], new TypeSetValue[body.Locals.Length], new TypeSetValue[argumentCount]));
        while (pending.TryDequeue(out var blockIndex))
        {
            var block = graph.GetBlock(blockIndex);
            var entry = entries[blockIndex];
            var stack = entry.Stack.ToList();
            var locals = (TypeSetValue[])entry.Locals.Clone();
            var arguments = (TypeSetValue[])entry.Arguments.Clone();
            for (var index = 0; index < block.Instructions.Length; index++)
            {
                var instruction = block.Instructions[index];
                results[instruction.Offset] = [.. stack];
                if (CilSafepointClassifier.MayTransferControlExceptionally(instruction))
                {
                    foreach (var handler in graph.ExceptionalSuccessors[blockIndex])
                    {
                        Merge(handler, new(new TypeSetValue[controlFlow.EntryStacks[handler].Length], locals, arguments));
                    }
                }
                var outgoing = index + 1 < block.Instructions.Length
                    ? controlFlow.InstructionEntryStacks[block.Instructions[index + 1].Offset].Length
                    : graph.Successors[blockIndex].IsEmpty
                        ? 0
                        : controlFlow.EntryStacks[graph.Successors[blockIndex][0]].Length;
                Transfer(instruction, outgoing, stack, locals, arguments);
            }
            foreach (var successor in graph.Successors[blockIndex])
            {
                Merge(successor, new([.. stack], locals, arguments));
            }
            foreach (var handler in graph.FinallySuccessors[blockIndex])
            {
                Merge(handler, new(new TypeSetValue[controlFlow.EntryStacks[handler].Length], locals, arguments));
            }
        }
        return results.ToImmutable();

        void Merge(int block, State incoming)
        {
            if (!entries.TryGetValue(block, out var existing))
            {
                entries.Add(block, new((TypeSetValue[])incoming.Stack.Clone(), (TypeSetValue[])incoming.Locals.Clone(),
                    (TypeSetValue[])incoming.Arguments.Clone()));
                pending.Enqueue(block);
                return;
            }
            if (Join(existing.Stack, incoming.Stack) | Join(existing.Locals, incoming.Locals) |
                Join(existing.Arguments, incoming.Arguments))
            {
                pending.Enqueue(block);
            }
        }

        void Transfer(CilInstruction instruction, int outgoing, List<TypeSetValue> stack, TypeSetValue[] locals,
            TypeSetValue[] arguments)
        {
            switch (instruction.Operation)
            {
                case CilOperation.LoadTypeToken:
                    stack.Add(TypeSetValue.Token(types.Resolve(instruction, body.MethodInstance)));
                    return;
                case CilOperation.LoadNull:
                    stack.Add(TypeSetValue.Empty);
                    return;
                case CilOperation.LoadString:
                    stack.Add(TypeSetValue.OfText(((CilOperand.UserString)instruction.Operand).Value));
                    return;
                case CilOperation.LoadInt32:
                    stack.Add(TypeSetValue.Integer(((CilOperand.ConstantI4)instruction.Operand).Value));
                    return;
                case CilOperation.Duplicate:
                    stack.Add(stack[^1]);
                    return;
                case CilOperation.LoadLocal:
                    stack.Add(locals[((CilOperand.Index)instruction.Operand).Value]);
                    return;
                case CilOperation.StoreLocal:
                    locals[((CilOperand.Index)instruction.Operand).Value] = stack[^1];
                    stack.RemoveAt(stack.Count - 1);
                    return;
                case CilOperation.LoadArgument:
                    stack.Add(arguments[((CilOperand.Index)instruction.Operand).Value]);
                    return;
                case CilOperation.StoreArgument:
                    arguments[((CilOperand.Index)instruction.Operand).Value] = stack[^1];
                    stack.RemoveAt(stack.Count - 1);
                    return;
                case CilOperation.LoadLocalAddress:
                    // The local can now change through the address, where the walk does not see it.
                    locals[((CilOperand.Index)instruction.Operand).Value] = default;
                    stack.Add(default);
                    return;
                case CilOperation.LoadArgumentAddress:
                    arguments[((CilOperand.Index)instruction.Operand).Value] = default;
                    stack.Add(default);
                    return;
                case CilOperation.CastClass:
                case CilOperation.IsInstance:
                    // The same object, or null: no type the value could not already be.
                    return;
                case CilOperation.LoadStaticField:
                    stack.Add(fields.Value(StaticTypeFields.Key(instruction.Operand)));
                    return;
                case CilOperation.NewArray:
                    stack[^1] = TypeSetValue.ArrayAt(instruction.Offset);
                    return;
                case CilOperation.StoreArrayElementReference:
                case CilOperation.StoreArrayElement:
                    if (stack[^3].Kind == TypeSetKind.Array)
                    {
                        arrays.Store(stack[^3].Allocation, stack[^2].Kind == TypeSetKind.Int32 ? stack[^2].Value : null,
                            stack[^1]);
                    }
                    stack.RemoveRange(stack.Count - 3, 3);
                    return;
                case CilOperation.LoadArrayElementReference:
                case CilOperation.LoadArrayElement:
                    var element = stack[^2].Kind == TypeSetKind.Array
                        ? arrays.Load(stack[^2].Allocation, stack[^1].Kind == TypeSetKind.Int32 ? stack[^1].Value : null)
                        : default;
                    stack.RemoveRange(stack.Count - 2, 2);
                    stack.Add(element);
                    return;
                case CilOperation.Call:
                case CilOperation.CallVirtual:
                case CilOperation.NewObject:
                    var method = calls.Resolve(instruction)!;
                    var consumed = method.Signature.ParameterTypes.Length +
                        (instruction.Operation != CilOperation.NewObject && !method.Definition.IsStatic ? 1 : 0);
                    var first = consumed > 0 ? stack[^consumed] : default;
                    // An array passed on may be written where the walk cannot see.
                    foreach (var passed in stack.Skip(stack.Count - consumed).Where(value => value.Kind == TypeSetKind.Array))
                    {
                        arrays.Escape(passed.Allocation);
                    }
                    stack.RemoveRange(stack.Count - consumed, consumed);
                    if (instruction.Operation == CilOperation.NewObject || method.Signature.ReturnType != CliValueKind.Void)
                    {
                        stack.Add(Returned(instruction, method, first, body.Method.Key.Assembly));
                    }
                    return;
                case CilOperation.StoreStaticField:
                case CilOperation.StoreField:
                    if (stack[^1].Kind == TypeSetKind.Array)
                    {
                        arrays.Escape(stack[^1].Allocation);
                    }
                    break;
            }
            var produced = Produces(instruction.Operation) ? 1 : 0;
            var preserved = Math.Max(0, outgoing - produced);
            stack.RemoveRange(preserved, stack.Count - preserved);
            while (stack.Count < outgoing)
            {
                stack.Add(default);
            }
        }
    }

    // What Type.GetType returns for a constant name: its type, or null where no assembly has it; a name without an
    // assembly is looked up in the calling method's assembly, then CoreLib. A typeof is ldtoken and a call of
    // Type.GetTypeFromHandle in the IL as written, which the walk reads (IOriginalBodyReader): the call makes the handle
    // its Type, as MaterializeType does once IntrinsicCallRewriter has rewritten it. Another call's result is its
    // callee's (Summary), where the call has one callee.
    private TypeSetValue Returned(CilInstruction instruction, MethodInstanceModel method, TypeSetValue first,
        AssemblyIdentity caller) =>
        (method.Definition.IsStatic && method.DeclaringType.FullName == "System.Type"
            ? method.Definition.Name
            : null) switch
        {
            // Every static Type.GetType takes the name first.
            "GetType" => first.Kind == TypeSetKind.String ? Named(first.Texts, caller) : default,
            "GetTypeFromHandle" => first.Kind == TypeSetKind.Token ? TypeSetValue.Of(first.TokenType!) : default,
            _ => instruction.Operation != CilOperation.NewObject && Summarized(instruction, method)
                ? Summary(method)
                : default,
        };

    // The types a set of constant names names, as Type.GetType resolves each; a name no assembly has gives null.
    private TypeSetValue Named(ImmutableHashSet<string> texts, AssemblyIdentity caller) =>
        texts.Aggregate(TypeSetValue.Empty, (types, text) =>
            types.Join(names.Resolve(text, caller) is { } named ? TypeSetValue.Of(named) : TypeSetValue.Empty));

    // A call the flow reads through: one whose callee is known at the call (a call, or a callvirt of a method no
    // override can replace), returning a value the flow can hold.
    private static bool Summarized(CilInstruction instruction, MethodInstanceModel method) =>
        (instruction.Operation == CilOperation.Call || !method.Definition.IsVirtual || method.Definition.IsFinal) &&
        // string and int are primitive identities, named by CanonicalName alone (CliTypeIdentity.Primitive).
        (method.Signature.ReturnSignatureType.FullName == "System.Type" ||
            method.Signature.ReturnSignatureType.CanonicalName is "primitive:string" or "primitive:i4");

    // What a method returns, read from its body with its arguments Unknown: the values at its returns, joined. A callee
    // without a body the program carries is Unknown, as is the value a method returns to a call in its own cycle.
    //
    // The callees are summarized from an explicit stack, not by recursion, so a chain of helpers of any length is
    // followed without a depth limit or a deep native stack. Each method is read at most twice: once to find the callees
    // it needs (each Unknown meanwhile), and, once they are summarized, a last time for its value.
    private TypeSetValue Summary(MethodInstanceModel method)
    {
        if (_returns.TryGetValue(method.CanonicalName, out var known))
        {
            return known;
        }
        if (_summarizing.Contains(method.CanonicalName) || Graph(method) is null)
        {
            return default;
        }
        if (_discovered is { } discovered)
        {
            discovered.Add(method);
            return default;
        }
        var pending = new Stack<(MethodInstanceModel Method, ValidatedControlFlowGraph Graph)>();
        Begin(pending, method);
        while (pending.TryPeek(out var current))
        {
            _discovered = [];
            var stacks = Analyze(current.Graph);
            // A callee is discovered only while neither summarized nor being summarized (Summary), so each is needed.
            var needed = _discovered.DistinctBy(callee => callee.CanonicalName).ToArray();
            _discovered = null;
            if (needed.Length != 0 && _expanded.Add(current.Method.CanonicalName))
            {
                foreach (var callee in needed)
                {
                    Begin(pending, callee);
                }
                continue;
            }
            pending.Pop();
            _summarizing.Remove(current.Method.CanonicalName);
            _returns[current.Method.CanonicalName] = Returns(current.Graph, stacks);
        }
        return _returns[method.CanonicalName];
    }

    private void Begin(Stack<(MethodInstanceModel, ValidatedControlFlowGraph)> pending, MethodInstanceModel method)
    {
        _summarizing.Add(method.CanonicalName);
        pending.Push((method, Graph(method)!));
    }

    private ValidatedControlFlowGraph? Graph(MethodInstanceModel method)
    {
        if (!_graphs.TryGetValue(method.CanonicalName, out var graph))
        {
            _graphs[method.CanonicalName] = graph = callees(method);
        }
        return graph;
    }

    // The values at a body's returns, joined; a body that never returns gives Unknown. A summarized method returns a
    // Type, a string or an int (Summarized), never an array.
    private static TypeSetValue Returns(ValidatedControlFlowGraph graph,
        ImmutableDictionary<int, ImmutableArray<TypeSetValue>> stacks)
    {
        TypeSetValue? returned = null;
        foreach (var instruction in graph.Graph.MethodBody.Instructions)
        {
            if (instruction.Operation == CilOperation.Return && stacks.TryGetValue(instruction.Offset, out var stack))
            {
                returned = returned is { } earlier ? earlier.Join(stack[^1]) : stack[^1];
            }
        }
        return returned ?? default;
    }

    // Instructions the walk does not follow produce at most one value, which it cannot name; calls and dup are followed.
    private static bool Produces(CilOperation operation) => operation is not (
        CilOperation.Nop or CilOperation.Pop or CilOperation.Branch or
        CilOperation.BranchIfTrue or CilOperation.BranchIfFalse or
        CilOperation.BranchIfEqual or CilOperation.BranchIfNotEqual or
        CilOperation.BranchIfGreaterThanSigned or CilOperation.BranchIfGreaterThanUnsigned or
        CilOperation.BranchIfGreaterThanOrEqualSigned or CilOperation.BranchIfGreaterThanOrEqualUnsigned or
        CilOperation.BranchIfLessThanSigned or CilOperation.BranchIfLessThanUnsigned or
        CilOperation.BranchIfLessThanOrEqualSigned or CilOperation.BranchIfLessThanOrEqualUnsigned or
        CilOperation.Switch or CilOperation.StoreField or CilOperation.StoreStaticField or CilOperation.StoreObject or
        CilOperation.CopyObject or CilOperation.InitializeObject or CilOperation.CopyBlock or
        CilOperation.InitializeBlock or CilOperation.InitializeArrayData or CilOperation.StoreRectangularArrayElement or
        CilOperation.Constrained or CilOperation.Volatile or CilOperation.Readonly or CilOperation.Unaligned or
        CilOperation.Break or CilOperation.Throw or CilOperation.Rethrow or CilOperation.Leave or
        CilOperation.EndFinally or CilOperation.EndFilter or CilOperation.Return);

    private static bool Join(TypeSetValue[] existing, TypeSetValue[] incoming)
    {
        var changed = false;
        for (var index = 0; index < existing.Length; index++)
        {
            var joined = existing[index].Join(incoming[index]);
            changed |= !joined.Equals(existing[index]);
            existing[index] = joined;
        }
        return changed;
    }

    private sealed record State(TypeSetValue[] Stack, TypeSetValue[] Locals, TypeSetValue[] Arguments);

    // Each allocation's elements: by constant index, and what a store at any other index (or a call or store that lets
    // the array go) adds to every element.
    private sealed class ArrayElements
    {
        private readonly Dictionary<int, Dictionary<int, TypeSetValue>> _indexed = [];
        private readonly Dictionary<int, TypeSetValue> _anywhere = [];

        internal int Version { get; private set; }

        internal void Store(int allocation, int? index, TypeSetValue value)
        {
            if (index is { } at)
            {
                var elements = _indexed.TryGetValue(allocation, out var found) ? found : _indexed[allocation] = [];
                Add(elements, at, value);
            }
            else
            {
                Add(_anywhere, allocation, value);
            }
        }

        internal void Escape(int allocation) => Add(_anywhere, allocation, default);

        internal TypeSetValue Load(int allocation, int? index)
        {
            var value = _anywhere.TryGetValue(allocation, out var anywhere) ? anywhere : TypeSetValue.Empty;
            if (!_indexed.TryGetValue(allocation, out var elements))
            {
                return value;
            }
            return index is { } at
                ? value.Join(elements.TryGetValue(at, out var element) ? element : TypeSetValue.Empty)
                : elements.Values.Aggregate(value, (all, next) => all.Join(next));
        }

        private void Add<TKey>(Dictionary<TKey, TypeSetValue> values, TKey key, TypeSetValue value) where TKey : notnull
        {
            var joined = values.TryGetValue(key, out var existing) ? existing.Join(value) : value;
            if (!values.TryGetValue(key, out existing) || !existing.Equals(joined))
            {
                values[key] = joined;
                Version++;
            }
        }
    }
}

internal enum TypeSetKind
{
    // A value the walk cannot name, which may be any Type.
    Unknown,
    // One of a set of Types, or null (the empty set is null alone).
    Types,
    // A type's handle (ldtoken), before Type.GetTypeFromHandle makes it a Type.
    Token,
    // One of a set of constant strings, which Type.GetType can name a type by.
    String,
    Int32,
    // An array the method allocates, named by its allocation's offset.
    Array,
}

internal readonly struct TypeSetValue : IEquatable<TypeSetValue>
{
    private TypeSetValue(TypeSetKind kind, ImmutableHashSet<CliTypeIdentity>? types = null, int value = 0,
        CliTypeIdentity? token = null, ImmutableHashSet<string>? texts = null)
    {
        Kind = kind;
        _types = types;
        Value = value;
        TokenType = token;
        _texts = texts;
    }

    public static TypeSetValue Empty { get; } = new(TypeSetKind.Types);

    public TypeSetKind Kind { get; }

    private readonly ImmutableHashSet<CliTypeIdentity>? _types;

    // default (Unknown) holds no types too.
    public ImmutableHashSet<CliTypeIdentity> Types => _types ?? [];

    public int Value { get; }

    public int Allocation => Value;

    public CliTypeIdentity? TokenType { get; }

    private readonly ImmutableHashSet<string>? _texts;

    // Every string the value can be: one constant, or the constants of several paths, as two values meet (Join).
    public ImmutableHashSet<string> Texts => _texts ?? ImmutableHashSet<string>.Empty.WithComparer(StringComparer.Ordinal);

    public static TypeSetValue Of(CliTypeIdentity type) => new(TypeSetKind.Types, [type]);

    public static TypeSetValue Token(CliTypeIdentity type) => new(TypeSetKind.Token, token: type);

    public static TypeSetValue Integer(int value) => new(TypeSetKind.Int32, value: value);

    public static TypeSetValue OfText(string text) =>
        new(TypeSetKind.String, texts: ImmutableHashSet.Create(StringComparer.Ordinal, text));

    public static TypeSetValue ArrayAt(int allocation) => new(TypeSetKind.Array, value: allocation);

    // Two paths' values meet: sets of types unite, and so do sets of strings (a helper returning one of two names,
    // whichever an optimization level would have folded it to), the same value stays, and anything else is Unknown.
    public TypeSetValue Join(TypeSetValue other) =>
        Kind == TypeSetKind.Types && other.Kind == TypeSetKind.Types ? new(TypeSetKind.Types, Types.Union(other.Types))
        : Kind == TypeSetKind.String && other.Kind == TypeSetKind.String ? new(TypeSetKind.String, texts: Texts.Union(other.Texts))
        : Equals(other) ? this
        : default;

    public bool Equals(TypeSetValue other) =>
        Kind == other.Kind && Value == other.Value && Equals(TokenType, other.TokenType) && Texts.SetEquals(other.Texts) &&
        Types.SetEquals(other.Types);

    public override bool Equals(object? obj) => obj is TypeSetValue other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Kind, Value, Types.Count);
}

// Strategy: every value the program stores to each static field typed Type (or an array of them is not followed),
// joined, so a load of the field gives each type any store can have put there. A field the program never stores to
// holds null; one with a store the walk cannot name is Unknown.
internal sealed class StaticTypeFields
{
    private readonly Dictionary<EntityKey, TypeSetValue> _values = [];

    public int Version { get; private set; }

    internal TypeSetValue Value(EntityKey field) =>
        _values.TryGetValue(field, out var value) ? value : TypeSetValue.Empty;

    internal void Store(EntityKey field, TypeSetValue value)
    {
        // An allocation's offset means nothing outside its method.
        value = value.Kind == TypeSetKind.Array ? default : value;
        var joined = _values.TryGetValue(field, out var existing) ? existing.Join(value) : value;
        if (!_values.ContainsKey(field) || !existing.Equals(joined))
        {
            _values[field] = joined;
            Version++;
        }
    }

    // A field instruction's operand: a field of a generic instantiation, or a field definition's.
    internal static EntityKey Key(CilOperand operand) => operand is CilOperand.FieldInstance field
        ? field.Value.Definition.Key
        : ((CilOperand.Entity)operand).Key;
}
