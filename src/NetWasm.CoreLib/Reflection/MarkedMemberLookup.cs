// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// GetXxxCandidates, GetMethodImplCommon, GetConstructorImpl, GetPropertyImpl, GetEvent, GetField, GetMember and
// GetMembers from upstream's RuntimeType.CoreCLR.cs (dotnet/runtime deae2e32bf0e018e09d64597b7c59b62b73bb3ce). NetWasm:
// the member cache is the compiler's member list of a marked type (MarkedMembers.Members), which already applies the
// cache's inheritance and hiding rules and carries each member's precalculated BindingFlags; a type no annotation marks,
// or a lookup asking for members its annotations do not keep, throws PlatformNotSupportedException naming the type.

using System.Collections.Generic;
using System.Threading;

namespace System.Reflection
{
    // One marked type's members as the compiler lists them: each slot's member (a property or event made once from its
    // accessors) and its kind << 7 | BindingFlags | NamedOnly.
    internal sealed class MarkedMemberTable
    {
        internal const int Method = 0;
        internal const int Constructor = 1;
        internal const int Property = 2;
        internal const int Event = 3;
        internal const int Field = 4;
        internal const int NestedType = 5;
        internal const int Accessor = 6;
        internal const int NamedOnly = 0x400;
        internal const int FlagsMask = 0x7F;

        internal readonly int Mask;
        internal readonly object?[] Members;
        internal readonly int[] Slots;

        internal MarkedMemberTable(object[] list)
        {
            string header = (string)list[0];
            Mask = header[0] | header[1] << 8 | header[2] << 16 | header[3] << 24;
            Members = new object?[list.Length - 1];
            Slots = new int[list.Length - 1];
            for (int i = 0; i < Members.Length; i++)
            {
                int slot = header[i + 4];
                Slots[i] = slot;
                object? member = list[i + 1];
                Members[i] = Kind(slot) switch
                {
                    Property => ((MethodInfo)member!).AssociatedProperty,
                    Event => new RuntimeEventInfo((MethodInfo)member!, (MethodInfo?)list[i + 2], (MethodInfo?)list[i + 3],
                        slot & FlagsMask),
                    _ => member,
                };
            }
        }

        internal static int Kind(int slot) => slot >> 7 & 7;

        // Per kind, each name's entries in list order, built on the first lookup by that kind and name: a lookup by name
        // then costs a hash of the name and a walk of the members sharing it, however many members the type and its base
        // types have. Built under the table's own lock; read without it once published.
        private Dictionary<string, int[]>?[]? _byName;
        private static readonly int[] s_none = [];

        internal int[] Named(int kind, string name)
        {
            Dictionary<string, int[]>?[]? byName = Volatile.Read(ref _byName);
            Dictionary<string, int[]>? index = byName is null ? null : Volatile.Read(ref byName[kind]);
            if (index is null)
            {
                lock (this)
                {
                    byName = _byName ?? new Dictionary<string, int[]>?[Accessor];
                    index = byName[kind];
                    if (index is null)
                    {
                        index = Index(kind);
                        Volatile.Write(ref byName[kind], index);
                        Volatile.Write(ref _byName, byName);
                    }
                }
            }
            return index.TryGetValue(name, out int[]? entries) ? entries : s_none;
        }

        private Dictionary<string, int[]> Index(int kind)
        {
            var lists = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            for (int i = 0; i < Members.Length; i++)
            {
                if (Kind(Slots[i]) != kind)
                    continue;
                string name = ((MemberInfo)Members[i]!).Name;
                if (!lists.TryGetValue(name, out List<int>? entries))
                {
                    entries = new List<int>(1);
                    lists.Add(name, entries);
                }
                entries.Add(i);
            }
            var index = new Dictionary<string, int[]>(lists.Count, StringComparer.Ordinal);
            foreach (KeyValuePair<string, List<int>> pair in lists)
                index.Add(pair.Key, pair.Value.ToArray());
            return index;
        }
    }

    internal static class MarkedMemberLookup
    {
        // DynamicallyAccessedMemberTypes, by kind: public, non-public.
        private static ReadOnlySpan<int> PublicBits => [0x0008, 0x0003, 0x0200, 0x0800, 0x0020, 0x0080];
        private static ReadOnlySpan<int> NonPublicBits => [0x0010, 0x0004, 0x0400, 0x1000, 0x0040, 0x0100];

        private static readonly object s_gate = new();
        private static Dictionary<Type, MarkedMemberTable>? s_tables;

        internal static MethodInfo[] GetMethods(Type type, BindingFlags bindingAttr) =>
            Candidates<MethodInfo>(type, MarkedMemberTable.Method, null, bindingAttr, false, "GetMethods");

        internal static ConstructorInfo[] GetConstructors(Type type, BindingFlags bindingAttr) =>
            Candidates<ConstructorInfo>(type, MarkedMemberTable.Constructor, null, bindingAttr, false, "GetConstructors");

        internal static PropertyInfo[] GetProperties(Type type, BindingFlags bindingAttr) =>
            Candidates<PropertyInfo>(type, MarkedMemberTable.Property, null, bindingAttr, false, "GetProperties");

        internal static EventInfo[] GetEvents(Type type, BindingFlags bindingAttr) =>
            Candidates<EventInfo>(type, MarkedMemberTable.Event, null, bindingAttr, false, "GetEvents");

        internal static FieldInfo[] GetFields(Type type, BindingFlags bindingAttr) =>
            Candidates<FieldInfo>(type, MarkedMemberTable.Field, null, bindingAttr, false, "GetFields");

        // GetMembers: methods, constructors, properties, events, fields and nested types, in that order.
        internal static MemberInfo[] GetMembers(Type type, BindingFlags bindingAttr) =>
            Members(type, null, MemberTypes.All, bindingAttr, "GetMembers");

        // GetMember: the same, by name; a name ending in '*' is a prefix.
        internal static MemberInfo[] GetMember(Type type, string name, MemberTypes memberTypes, BindingFlags bindingAttr)
        {
            ArgumentNullException.ThrowIfNull(name);
            return Members(type, name, memberTypes, bindingAttr, "GetMember");
        }

        internal static MethodInfo? GetMethod(Type type, string name, int genericParameterCount, BindingFlags bindingAttr,
            Binder? binder, CallingConventions callConv, Type[]? types, ParameterModifier[]? modifiers)
        {
            MethodInfo[] candidates = Candidates<MethodInfo>(type, MarkedMemberTable.Method, name, bindingAttr, false,
                "GetMethod", types, genericParameterCount);
            if (candidates.Length == 0)
                return null;
            if (types == null || types.Length == 0)
            {
                MethodInfo firstCandidate = candidates[0];
                if (candidates.Length == 1)
                {
                    return firstCandidate;
                }
                else if (types == null)
                {
                    for (int j = 1; j < candidates.Length; j++)
                    {
                        if (!DefaultBinder.CompareMethodSig(candidates[j], firstCandidate))
                            throw ThrowHelper.GetAmbiguousMatchException(firstCandidate);
                    }
                    // All the methods have the exact same name and sig so return the most derived one.
                    return DefaultBinder.FindMostDerivedNewSlotMeth(candidates, candidates.Length) as MethodInfo;
                }
            }
            binder ??= Type.DefaultBinder;
            return binder.SelectMethod(bindingAttr, candidates, types, modifiers) as MethodInfo;
        }

        internal static ConstructorInfo? GetConstructor(Type type, BindingFlags bindingAttr, Binder? binder, Type[] types,
            ParameterModifier[]? modifiers)
        {
            ConstructorInfo[] candidates = Candidates<ConstructorInfo>(type, MarkedMemberTable.Constructor, null, bindingAttr,
                false, "GetConstructor", types, parameterless: types.Length == 0);
            if (candidates.Length == 0)
                return null;
            if (types.Length == 0 && candidates.Length == 1)
            {
                ConstructorInfo firstCandidate = candidates[0];
                if (firstCandidate.GetParameters().Length == 0)
                    return firstCandidate;
            }
            if ((bindingAttr & BindingFlags.ExactBinding) != 0)
                return DefaultBinder.ExactBinding(candidates, types) as ConstructorInfo;
            binder ??= Type.DefaultBinder;
            return binder.SelectMethod(bindingAttr, candidates, types, modifiers) as ConstructorInfo;
        }

        internal static PropertyInfo? GetProperty(Type type, string name, BindingFlags bindingAttr, Binder? binder,
            Type? returnType, Type[]? types, ParameterModifier[]? modifiers)
        {
            ArgumentNullException.ThrowIfNull(name);
            PropertyInfo[] candidates = Candidates<PropertyInfo>(type, MarkedMemberTable.Property, name, bindingAttr, false,
                "GetProperty");
            if (types != null)
            {
                int count = 0;
                foreach (PropertyInfo candidate in candidates)
                {
                    if (candidate.GetIndexParameters().Length == types.Length)
                        candidates[count++] = candidate;
                }
                Array.Resize(ref candidates, count);
            }
            if (candidates.Length == 0)
                return null;
            if (types == null || types.Length == 0)
            {
                PropertyInfo firstCandidate = candidates[0];
                if (candidates.Length == 1)
                {
                    if (returnType is not null && !returnType.IsEquivalentTo(firstCandidate.PropertyType))
                        return null;
                    return firstCandidate;
                }
                else if (returnType is null)
                {
                    throw ThrowHelper.GetAmbiguousMatchException(firstCandidate);
                }
            }
            if ((bindingAttr & BindingFlags.ExactBinding) != 0)
                return DefaultBinder.ExactPropertyBinding(candidates, returnType, types);
            binder ??= Type.DefaultBinder;
            return binder.SelectProperty(bindingAttr, candidates, returnType, types, modifiers);
        }

        internal static EventInfo? GetEvent(Type type, string name, BindingFlags bindingAttr)
        {
            ArgumentNullException.ThrowIfNull(name);
            EventInfo[] candidates = Candidates<EventInfo>(type, MarkedMemberTable.Event, name, bindingAttr, false,
                "GetEvent");
            if (candidates.Length > 1)
                throw ThrowHelper.GetAmbiguousMatchException(candidates[0]);
            return candidates.Length == 0 ? null : candidates[0];
        }

        internal static FieldInfo? GetField(Type type, string name, BindingFlags bindingAttr)
        {
            ArgumentNullException.ThrowIfNull(name);
            FieldInfo[] candidates = Candidates<FieldInfo>(type, MarkedMemberTable.Field, name, bindingAttr, false,
                "GetField");
            FieldInfo? match = null;
            bool multipleStaticFieldMatches = false;
            foreach (FieldInfo fieldInfo in candidates)
            {
                if (match != null)
                {
                    if (ReferenceEquals(fieldInfo.DeclaringType, match.DeclaringType))
                        throw ThrowHelper.GetAmbiguousMatchException(match);
                    if (match.DeclaringType!.IsInterface && fieldInfo.DeclaringType!.IsInterface)
                        multipleStaticFieldMatches = true;
                }
                if (match == null || fieldInfo.DeclaringType!.IsSubclassOf(match.DeclaringType!) ||
                    match.DeclaringType!.IsInterface)
                    match = fieldInfo;
            }
            if (multipleStaticFieldMatches && match!.DeclaringType!.IsInterface)
                throw ThrowHelper.GetAmbiguousMatchException(match);
            return match;
        }

        private static MemberInfo[] Members(Type type, string? name, MemberTypes memberTypes, BindingFlags bindingAttr,
            string api)
        {
            if ((bindingAttr & (BindingFlags.Public | BindingFlags.NonPublic)) == 0)
                return Typed(memberTypes, new List<MemberInfo>());
            MarkedMemberTable table = Table(type, api);
            bool prefix = name is not null && name.EndsWith('*');
            string? match = prefix ? name![..^1] : name;
            var found = new List<MemberInfo>();
            if ((memberTypes & MemberTypes.Method) != 0)
                Collect(table, type, MarkedMemberTable.Method, match, prefix, bindingAttr, api, found);
            if ((memberTypes & MemberTypes.Constructor) != 0)
                Collect(table, type, MarkedMemberTable.Constructor, match, prefix, bindingAttr, api, found);
            if ((memberTypes & MemberTypes.Property) != 0)
                Collect(table, type, MarkedMemberTable.Property, match, prefix, bindingAttr, api, found);
            if ((memberTypes & MemberTypes.Event) != 0)
                Collect(table, type, MarkedMemberTable.Event, match, prefix, bindingAttr, api, found);
            if ((memberTypes & MemberTypes.Field) != 0)
                Collect(table, type, MarkedMemberTable.Field, match, prefix, bindingAttr, api, found);
            if ((memberTypes & (MemberTypes.NestedType | MemberTypes.TypeInfo)) != 0)
            {
                Require(table, type, MarkedMemberTable.NestedType, match, prefix, bindingAttr, api);
                foreach (Type nested in type.GetNestedTypes(bindingAttr))
                {
                    if (match is null || Matches(nested.Name, match, prefix, bindingAttr))
                        found.Add(nested);
                }
            }
            return Typed(memberTypes, found);
        }

        // A single kind comes back as its own array type, as desktop's GetMember gives it.
        private static MemberInfo[] Typed(MemberTypes memberTypes, List<MemberInfo> found)
        {
            MemberInfo[] members = memberTypes switch
            {
                MemberTypes.Method => new MethodInfo[found.Count],
                MemberTypes.Constructor => new ConstructorInfo[found.Count],
                MemberTypes.Property => new PropertyInfo[found.Count],
                MemberTypes.Event => new EventInfo[found.Count],
                MemberTypes.Field => new FieldInfo[found.Count],
                MemberTypes.NestedType or MemberTypes.TypeInfo => new Type[found.Count],
                _ => new MemberInfo[found.Count],
            };
            found.CopyTo(members);
            return members;
        }

        private static void Collect(MarkedMemberTable table, Type type, int kind, string? name, bool prefix,
            BindingFlags bindingAttr, string api, List<MemberInfo> found)
        {
            Require(table, type, kind, name, prefix, bindingAttr, api);
            BindingFlags flags = bindingAttr ^ BindingFlags.DeclaredOnly;
            for (int i = 0; i < table.Members.Length; i++)
            {
                int slot = table.Slots[i];
                if (MarkedMemberTable.Kind(slot) == kind && Filter(slot, flags) &&
                    (name is null || Matches(((MemberInfo)table.Members[i]!).Name, name, prefix, bindingAttr)))
                {
                    found.Add((MemberInfo)table.Members[i]!);
                }
            }
        }

        // GetXxxCandidates: the kind's members the flags and name select; for methods and constructors with types, those
        // whose parameters can take that many arguments (FilterApplyMethodBase).
        private static T[] Candidates<T>(Type type, int kind, string? name, BindingFlags bindingAttr, bool prefix,
            string api, Type[]? types = null, int genericParameterCount = -1, bool parameterless = false) where T : MemberInfo
        {
            // Flags without a visibility, or without Instance or Static, select nothing on any type.
            if (SelectsNothing(bindingAttr))
                return [];
            MarkedMemberTable table = Table(type, api);
            Require(table, type, kind, name, prefix, bindingAttr, api, parameterless);
            BindingFlags flags = bindingAttr ^ BindingFlags.DeclaredOnly;
            // An exact, case-sensitive name reads only the entries with that name; IgnoreCase and a prefix walk the list.
            int[]? entries = name is not null && !prefix && (bindingAttr & BindingFlags.IgnoreCase) == 0
                ? table.Named(kind, name)
                : null;
            int length = entries?.Length ?? table.Members.Length;
            // One pass decides each entry (a method's applicability reads its parameters, so it is decided once) and
            // remembers the chosen positions; the result array is then made at its size.
            Span<int> chosen = length <= 64 ? stackalloc int[length] : new int[length];
            int count = 0;
            for (int position = 0; position < length; position++)
            {
                int i = entries is null ? position : entries[position];
                int slot = table.Slots[i];
                if (MarkedMemberTable.Kind(slot) != kind || !Filter(slot, flags))
                    continue;
                T member = (T)table.Members[i]!;
                if (name is not null && !Matches(member.Name, name, prefix, bindingAttr))
                    continue;
                if (member is MethodBase method && !Applies(method, bindingAttr, types, genericParameterCount))
                    continue;
                chosen[count++] = i;
            }
            // A new array each call, as desktop returns, empty ones included.
            T[] matches = new T[count];
            for (int k = 0; k < count; k++)
                matches[k] = (T)table.Members[chosen[k]]!;
            return matches;
        }

        private static bool SelectsNothing(BindingFlags bindingAttr) =>
            (bindingAttr & (BindingFlags.Public | BindingFlags.NonPublic)) == 0 ||
            (bindingAttr & (BindingFlags.Instance | BindingFlags.Static)) == 0;

        // The member's precalculated flags against the caller's (DeclaredOnly already inverted).
        private static bool Filter(int slot, BindingFlags flags)
        {
            int bits = slot & MarkedMemberTable.FlagsMask;
            return ((int)flags & bits) == bits;
        }

        private static bool Matches(string memberName, string name, bool prefix, BindingFlags bindingAttr)
        {
            StringComparison comparison = (bindingAttr & BindingFlags.IgnoreCase) != 0
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;
            return prefix ? memberName.StartsWith(name, comparison) : string.Equals(memberName, name, comparison);
        }

        // FilterApplyMethodBase's argument count and exact-binding checks, and the generic parameter count.
        private static bool Applies(MethodBase method, BindingFlags bindingFlags, Type[]? argumentTypes,
            int genericParameterCount)
        {
            // A member list holds no generic method definition, so every method has none.
            if (genericParameterCount > 0)
                return false;
            if (argumentTypes == null)
                return true;
            ParameterInfo[] parameterInfos = method.GetParameters();
            if (argumentTypes.Length != parameterInfos.Length)
            {
                if ((bindingFlags & (BindingFlags.InvokeMethod | BindingFlags.CreateInstance | BindingFlags.GetProperty |
                        BindingFlags.SetProperty)) == 0)
                    return false;
                bool testForParamArray = argumentTypes.Length > parameterInfos.Length ||
                    (bindingFlags & BindingFlags.OptionalParamBinding) == 0 ||
                    MarkedMembers.DefaultValue(method, argumentTypes.Length) == DBNull.Value;
                if (testForParamArray)
                {
                    if (parameterInfos.Length == 0 || argumentTypes.Length < parameterInfos.Length - 1)
                        return false;
                    if (!parameterInfos[^1].ParameterType.IsArray || !MarkedMembers.IsParamArray(method))
                        return false;
                }
            }
            else if ((bindingFlags & BindingFlags.ExactBinding) != 0 && (bindingFlags & BindingFlags.InvokeMethod) == 0)
            {
                for (int i = 0; i < parameterInfos.Length; i++)
                {
                    Type parameter = parameterInfos[i].ParameterType;
                    if (argumentTypes[i] is Type t && parameter != t &&
                        !(parameter.IsByRef && parameter.GetElementType() == t))
                        return false;
                }
            }
            return true;
        }

        // Whether the type's marks keep what the flags ask of the kind: its public members for Public and non-public ones
        // for NonPublic, or, for a lookup by name, members a [DynamicDependency] names. A lookup asking for neither
        // finds nothing on desktop either.
        private static void Require(MarkedMemberTable table, Type type, int kind, string? name, bool prefix,
            BindingFlags bindingAttr, string api, bool parameterless = false)
        {
            int required = ((bindingAttr & BindingFlags.Public) != 0 ? PublicBits[kind] : 0) |
                ((bindingAttr & BindingFlags.NonPublic) != 0 ? NonPublicBits[kind] : 0);
            int missing = required & ~table.Mask;
            // PublicParameterlessConstructor keeps the one constructor a parameterless lookup asks for.
            if (missing == 0 || parameterless && missing == 0x0002 && (table.Mask & 0x0001) != 0 ||
                name is not null && !prefix && Named(table, kind, name, bindingAttr))
                return;
            throw NotMarked(type, api, missing);
        }

        private static bool Named(MarkedMemberTable table, int kind, string name, BindingFlags bindingAttr)
        {
            for (int i = 0; i < table.Members.Length; i++)
            {
                int slot = table.Slots[i];
                if (MarkedMemberTable.Kind(slot) == kind && (slot & MarkedMemberTable.NamedOnly) != 0 &&
                    Matches(((MemberInfo)table.Members[i]!).Name, name, false, bindingAttr))
                    return true;
            }
            return false;
        }

        // The type's table, made once; an unmarked type throws.
        // The last table found: a type looked up again and again skips the lock and the hash. One object holds both, so
        // a reader sees a type with its own table.
        private sealed class LastTable(Type type, MarkedMemberTable table)
        {
            internal readonly Type Type = type;
            internal readonly MarkedMemberTable Table = table;
        }

        private static LastTable? s_last;

        private static MarkedMemberTable Table(Type type, string api)
        {
            LastTable? last = Volatile.Read(ref s_last);
            if (last is not null && ReferenceEquals(last.Type, type))
                return last.Table;
            MarkedMemberTable table = Find(type, api);
            Volatile.Write(ref s_last, new LastTable(type, table));
            return table;
        }

        private static MarkedMemberTable Find(Type type, string api)
        {
            lock (s_gate)
            {
                s_tables ??= new Dictionary<Type, MarkedMemberTable>();
                if (s_tables.TryGetValue(type, out MarkedMemberTable? table))
                    return table;
                if (MarkedMembers.Members(type) is not object[] list)
                    throw NotMarked(type, api, 0);
                table = new MarkedMemberTable(list);
                s_tables.Add(type, table);
                return table;
            }
        }

        internal static PlatformNotSupportedException NotMarked(Type type, string api, int missing) => new(
            "Runtime member lookup is unavailable because reflection metadata is not deployed for '" + type + "': " +
            (missing == 0
                ? "no [DynamicallyAccessedMembers] annotation marks the type, so NetWasm keeps none of its members for Type." + api + "."
                : "Type." + api + " asks for " + Kinds(missing) + ", which no [DynamicallyAccessedMembers] annotation marks on it."));

        private static string Kinds(int missing)
        {
            string text = "";
            foreach ((int bit, string name) in (ReadOnlySpan<(int, string)>)[
                (0x0003, "PublicConstructors"), (0x0004, "NonPublicConstructors"), (0x0008, "PublicMethods"),
                (0x0010, "NonPublicMethods"), (0x0020, "PublicFields"), (0x0040, "NonPublicFields"),
                (0x0080, "PublicNestedTypes"), (0x0100, "NonPublicNestedTypes"), (0x0200, "PublicProperties"),
                (0x0400, "NonPublicProperties"), (0x0800, "PublicEvents"), (0x1000, "NonPublicEvents")])
            {
                if ((missing & bit) != 0)
                    text += (text.Length == 0 ? "" : " | ") + name;
            }
            return text;
        }
    }

    // An event of a marked type, made once per member list from its accessors' descriptors.
    internal sealed class RuntimeEventInfo : EventInfo
    {
        private readonly MethodInfo _add;
        private readonly MethodInfo? _remove;
        private readonly MethodInfo? _raise;
        private readonly int _flags;

        internal RuntimeEventInfo(MethodInfo add, MethodInfo? remove, MethodInfo? raise, int flags)
        {
            _add = add;
            _remove = remove;
            _raise = raise;
            _flags = flags;
        }

        private string? _name;

        // The adder's name without "add_", which the compiler checked; made once.
        public override string Name => _name ??= _add.Name.Substring(4);

        public override Type? DeclaringType => _add.DeclaringType;

        public override EventAttributes Attributes => EventAttributes.None;

        public override MethodInfo? GetAddMethod(bool nonPublic) => Visible(_add, nonPublic);

        public override MethodInfo? GetRemoveMethod(bool nonPublic) => Visible(_remove, nonPublic);

        public override MethodInfo? GetRaiseMethod(bool nonPublic) => Visible(_raise, nonPublic);

        public override string ToString() => RuntimeMemberText.Type(EventHandlerType!) + " " + Name;

        private static MethodInfo? Visible(MethodInfo? method, bool nonPublic) =>
            method is not null && (nonPublic || method.IsPublic) ? method : null;
    }

    // A member's text as desktop's ToString writes it: a type by its name when it is primitive, nested, void or
    // TypedReference (after its array, pointer and by-ref elements), and by its full name otherwise. A by-ref
    // parameter is its element's text and " ByRef"; a by-ref return, field or property type keeps its "&".
    internal static class RuntimeMemberText
    {
        internal static string Type(Type type)
        {
            Type root = type;
            while (root.HasElementType)
                root = root.GetElementType()!;
            return root.IsPrimitive || root.IsNested || root == typeof(void) || root == typeof(TypedReference)
                ? type.Name
                : type.ToString();
        }

        internal static string Parameters(ParameterInfo[] parameters)
        {
            string text = "";
            for (int i = 0; i < parameters.Length; i++)
            {
                Type type = parameters[i].ParameterType;
                text += (i == 0 ? "" : ", ") + (type.IsByRef ? Type(type.GetElementType()!) + " ByRef" : Type(type));
            }
            return text;
        }
    }
}
