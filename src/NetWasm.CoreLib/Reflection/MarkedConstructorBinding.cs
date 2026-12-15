// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// BindToMethod, FindMostSpecific, FindMostSpecificType and CanChangePrimitive from upstream's DefaultBinder.cs, and
// CreateInstanceImpl, FilterApplyMethodBase and the argument checks of RuntimeType.CoreCLR.cs, MethodBaseInvoker.cs and
// RuntimeType.CheckValue (dotnet/runtime deae2e32bf0e018e09d64597b7c59b62b73bb3ce). NetWasm: the candidates are the
// constructors the program's annotations mark (MarkedMembers), whose parameter facts come from their descriptors and
// the compiler's tables instead of ParameterInfo; argument names and modifiers are not taken, as CreateInstance passes
// none; and the chosen constructor runs through the compiler's member execution, which checks every argument's box.

using System.Globalization;
using System.Runtime.CompilerServices;

namespace System.Reflection
{
    internal static class MarkedConstructorBinding
    {
        private const string MissingConstructor = "Constructor on type '{0}' not found.";
        private const string MissingMember = "Member not found.";
        private const string ParameterCount = "Parameter count mismatch.";
        private const string CannotConvert = "Object of type '{0}' cannot be converted to type '{1}'.";
        private const string AbstractClass = "Cannot create an instance of {0} because it is an abstract class.";
        private const string MissingDefault = "Missing parameter does not have a default value.";
        private const string VarArgs = "Vararg calling convention not supported.";
        private const string DownCast = "At least one element in the source array could not be cast down to the destination array type.";

        // RuntimeType.CreateInstanceImpl over the type's marked constructors. bindingAttr already has its lookup.
        internal static object? CreateInstance(Type type, BindingFlags bindingAttr, Binder? binder, object?[] args,
            CultureInfo? culture)
        {
            bool publicOnly = (bindingAttr & BindingFlags.NonPublic) == 0;
            bool wrapExceptions = (bindingAttr & BindingFlags.DoNotWrapExceptions) == 0;
            if (args.Length == 0 && (bindingAttr & BindingFlags.Public) != 0 &&
                (bindingAttr & BindingFlags.Instance) != 0 && type.IsValueType)
            {
                return Activator.CreateAnnotated(type, !publicOnly, wrapExceptions);
            }
            if (ReferenceEquals(MarkedMembers.Constructor(type, 0), type))
            {
                throw Activator.NotAnnotated(type);
            }
            Type?[] argumentTypes = new Type?[args.Length];
            for (int i = 0; i < args.Length; i++)
            {
                argumentTypes[i] = args[i]?.GetType();
            }
            MethodBase[] candidates = Candidates(type, bindingAttr, argumentTypes);
            if (candidates.Length == 0)
            {
                throw new MissingMethodException(SR.Format(MissingConstructor, type));
            }
            binder ??= Type.DefaultBinder;
            MethodBase? invokeMethod;
            object? state = null;
            try
            {
                invokeMethod = binder is DefaultBinder
                    ? Bind(bindingAttr, candidates, ref args)
                    : binder.BindToMethod(bindingAttr, candidates, ref args, null, culture, null, out state);
            }
            catch (MissingMethodException inner)
            {
                throw new MissingMethodException(SR.Format(MissingConstructor, type), inner);
            }
            if (invokeMethod is null)
            {
                throw new MissingMethodException(SR.Format(MissingConstructor, type));
            }
            if (Count(invokeMethod) == 0 && args.Length != 0)
            {
                throw new NotSupportedException(VarArgs);
            }
            object instance = Invoke((ConstructorInfo)invokeMethod, bindingAttr, binder, args, culture);
            if (state != null)
            {
                binder.ReorderArgumentArray(ref args, state);
            }
            return instance;
        }

        // GetConstructors(bindingAttr), then FilterApplyConstructorInfo: a constructor whose parameters can take the
        // arguments' count at all, and with ExactBinding, their exact types.
        private static MethodBase[] Candidates(Type type, BindingFlags bindingAttr, Type?[] argumentTypes)
        {
            int count = 0;
            MethodBase[] matches = [];
            for (int pass = 0; pass < 2; pass++)
            {
                int found = 0;
                for (int index = 0; MarkedMembers.Constructor(type, index) is MethodBase constructor; index++)
                {
                    if ((bindingAttr & (constructor.IsPublic ? BindingFlags.Public : BindingFlags.NonPublic)) == 0 ||
                        (bindingAttr & BindingFlags.Instance) == 0 ||
                        !Applies(constructor, bindingAttr, argumentTypes))
                    {
                        continue;
                    }
                    if (pass == 1)
                    {
                        matches[found] = constructor;
                    }
                    found++;
                }
                count = found;
                if (pass == 0)
                {
                    matches = new MethodBase[count];
                }
            }
            return matches;
        }

        // RuntimeType.FilterApplyMethodBase for a constructor, which is never vararg.
        private static bool Applies(MethodBase method, BindingFlags bindingFlags, Type?[] argumentTypes)
        {
            int count = Count(method);
            if (argumentTypes.Length != count)
            {
                if ((bindingFlags & (BindingFlags.InvokeMethod | BindingFlags.CreateInstance | BindingFlags.GetProperty |
                        BindingFlags.SetProperty)) == 0)
                {
                    return false;
                }
                bool testForParamArray = argumentTypes.Length > count ||
                    (bindingFlags & BindingFlags.OptionalParamBinding) == 0 ||
                    MarkedMembers.DefaultValue(method, argumentTypes.Length) == DBNull.Value;
                if (testForParamArray)
                {
                    if (count == 0 || argumentTypes.Length < count - 1 || !MarkedMembers.IsParamArray(method))
                    {
                        return false;
                    }
                }
            }
            else if ((bindingFlags & BindingFlags.ExactBinding) != 0 && (bindingFlags & BindingFlags.InvokeMethod) == 0)
            {
                for (int i = 0; i < count; i++)
                {
                    if (argumentTypes[i] is Type t && !MatchesExactly(Parameter(method, i), t))
                    {
                        return false;
                    }
                }
            }
            return true;
        }

        private static bool MatchesExactly(Type parameter, Type argument) =>
            parameter == argument || (parameter.IsByRef && parameter.GetElementType() == argument);

        // DefaultBinder.BindToMethod without names or modifiers: the candidates that can take the arguments, the most
        // specific of them, and the arguments as its parameters take them (a params array gathered, defaults filled).
        internal static MethodBase Bind(BindingFlags bindingAttr, MethodBase[] match, ref object?[] args)
        {
            if (match is null || match.Length == 0)
            {
                throw new ArgumentException("Array may not be empty.", nameof(match));
            }
            MethodBase?[] candidates = (MethodBase[])match.Clone();
            Type?[] paramArrayTypes = new Type?[candidates.Length];
            Type?[] argTypes = new Type?[args.Length];
            for (int i = 0; i < args.Length; i++)
            {
                argTypes[i] = args[i]?.GetType();
            }
            bool defaultValueBinding = (bindingAttr & BindingFlags.OptionalParamBinding) != 0;
            int curIdx = 0;
            for (int i = 0; i < candidates.Length; i++)
            {
                Type? paramArrayType = null;
                MethodBase? candidate = candidates[i];
                if (candidate is null)
                {
                    continue;
                }
                int count = Count(candidate);
                int j;
                if (count == 0)
                {
                    if (args.Length != 0)
                    {
                        continue;
                    }
                    candidates[curIdx++] = candidate;
                    continue;
                }
                else if (count > args.Length)
                {
                    // Fewer arguments than parameters: the rest take their defaults, or the last is an empty params.
                    for (j = args.Length; j < count - 1; j++)
                    {
                        if (MarkedMembers.DefaultValue(candidate, j) == DBNull.Value)
                        {
                            break;
                        }
                    }
                    if (j != count - 1)
                    {
                        continue;
                    }
                    if (MarkedMembers.DefaultValue(candidate, j) == DBNull.Value)
                    {
                        if (!MarkedMembers.IsParamArray(candidate))
                        {
                            continue;
                        }
                        paramArrayType = Parameter(candidate, j).GetElementType();
                    }
                }
                else if (count < args.Length)
                {
                    if (!MarkedMembers.IsParamArray(candidate))
                    {
                        continue;
                    }
                    paramArrayType = Parameter(candidate, count - 1).GetElementType();
                }
                else if (MarkedMembers.IsParamArray(candidate) &&
                    !Parameter(candidate, count - 1).IsAssignableFrom(argTypes[count - 1]))
                {
                    paramArrayType = Parameter(candidate, count - 1).GetElementType();
                }

                int argsToCheck = paramArrayType != null ? count - 1 : args.Length;
                for (j = 0; j < argsToCheck; j++)
                {
                    Type pCls = Parameter(candidate, j);
                    if (pCls.IsByRef)
                    {
                        pCls = pCls.GetElementType()!;
                    }
                    if (pCls == argTypes[j] || (defaultValueBinding && args[j] == Type.Missing) || args[j] == null ||
                        pCls == typeof(object))
                    {
                        continue;
                    }
                    if (pCls.IsPrimitive)
                    {
                        if (argTypes[j] == null || !CanChangePrimitive(argTypes[j], pCls))
                        {
                            break;
                        }
                    }
                    else if (argTypes[j] != null && !pCls.IsAssignableFrom(argTypes[j]))
                    {
                        break;
                    }
                }
                if (paramArrayType != null && j == count - 1)
                {
                    // The arguments past the fixed parameters each go into the params array.
                    for (; j < args.Length; j++)
                    {
                        if (paramArrayType.IsPrimitive)
                        {
                            if (argTypes[j] == null || !CanChangePrimitive(argTypes[j], paramArrayType))
                            {
                                break;
                            }
                        }
                        else if (argTypes[j] != null && !paramArrayType.IsAssignableFrom(argTypes[j]))
                        {
                            break;
                        }
                    }
                }
                if (j == args.Length)
                {
                    paramArrayTypes[curIdx] = paramArrayType;
                    candidates[curIdx++] = candidate;
                }
            }
            if (curIdx == 0)
            {
                throw new MissingMethodException(MissingMember);
            }
            int currentMin = 0;
            bool ambig = false;
            for (int i = 1; i < curIdx; i++)
            {
                // Two constructors of one type never share a signature, so the parameters decide.
                int newMin = FindMostSpecific(candidates[currentMin]!, paramArrayTypes[currentMin],
                    candidates[i]!, paramArrayTypes[i], argTypes, args);
                if (newMin == 0)
                {
                    ambig = true;
                }
                else if (newMin == 2)
                {
                    currentMin = i;
                    ambig = false;
                }
            }
            if (ambig)
            {
                MethodBase found = candidates[currentMin]!;
                throw new AmbiguousMatchException($"Ambiguous match found for '{found.DeclaringType} {Signature(found)}'.");
            }
            MethodBase chosen = candidates[currentMin]!;
            args = Arrange(chosen, paramArrayTypes[currentMin], args);
            return chosen;
        }

        // The arguments as the chosen method's parameters take them.
        private static object?[] Arrange(MethodBase chosen, Type? paramArrayType, object?[] args)
        {
            int count = Count(chosen);
            if (count == args.Length)
            {
                if (paramArrayType == null)
                {
                    return args;
                }
                object?[] objs = new object?[count];
                Array.Copy(args, objs, count - 1);
                objs[count - 1] = ParamArray(paramArrayType, args, count - 1, 1);
                return objs;
            }
            if (count > args.Length)
            {
                object?[] objs = new object?[count];
                int i;
                for (i = 0; i < args.Length; i++)
                {
                    objs[i] = args[i];
                }
                for (; i < count - 1; i++)
                {
                    objs[i] = MarkedMembers.DefaultValue(chosen, i);
                }
                objs[i] = paramArrayType != null
                    ? ParamArray(paramArrayType, args, args.Length, 0)
                    : MarkedMembers.DefaultValue(chosen, i);
                return objs;
            }
            object?[] gathered = new object?[count];
            Array.Copy(args, gathered, count - 1);
            gathered[count - 1] = CopiedParamArray(paramArrayType!, args, count - 1, args.Length - (count - 1));
            return gathered;
        }

        // Array.CreateInstance(elementType, length) filled with args[start..], each widened as Array.SetValue does.
        private static Array ParamArray(Type elementType, object?[] args, int start, int length)
        {
            Array array = Array.CreateInstance(elementType, length);
            for (int i = 0; i < length; i++)
            {
                object? value = args[start + i];
                if (value is not null && elementType.IsValueType && value.GetType() != elementType)
                {
                    value = Convert(value, elementType);
                }
                array.SetValue(value, i);
            }
            return array;
        }

        // Array.CreateInstance(elementType, length) filled by Array.Copy from args[start..], which upstream uses for two
        // or more gathered arguments: it converts nothing, so a value of another type (a short for an int[]) or a null
        // for a value type fails, where a single argument (SetValue) widens.
        private static Array CopiedParamArray(Type elementType, object?[] args, int start, int length)
        {
            Array array = Array.CreateInstance(elementType, length);
            for (int i = 0; i < length; i++)
            {
                object? value = args[start + i];
                if (elementType.IsValueType ? value is null || value.GetType() != elementType
                    : value is not null && !elementType.IsInstanceOfType(value))
                {
                    throw new InvalidCastException(DownCast);
                }
                array.SetValue(value, i);
            }
            return array;
        }

        // ConstructorInfo.ToString: "Void .ctor(...)", each parameter type by its name when it is primitive or nested,
        // and by its full name otherwise (MethodBase.AppendParameters).
        private static string Signature(MethodBase method)
        {
            int count = Count(method);
            string[] parameters = new string[count];
            for (int i = 0; i < count; i++)
            {
                Type parameter = Parameter(method, i);
                parameters[i] = parameter.IsPrimitive || parameter.IsNested ? parameter.Name : parameter.ToString();
            }
            return "Void .ctor(" + string.Join(", ", parameters) + ")";
        }

        private static int FindMostSpecific(MethodBase m1, Type? paramArrayType1, MethodBase m2, Type? paramArrayType2,
            Type?[] types, object?[] args)
        {
            // A method using params is always less specific than one not using params.
            if (paramArrayType1 != null && paramArrayType2 == null)
            {
                return 2;
            }
            if (paramArrayType2 != null && paramArrayType1 == null)
            {
                return 1;
            }
            int count1 = Count(m1);
            int count2 = Count(m2);
            bool p1Less = false;
            bool p2Less = false;
            for (int i = 0; i < types.Length; i++)
            {
                if (args[i] == Type.Missing)
                {
                    continue;
                }
                Type c1 = paramArrayType1 != null && i >= count1 - 1 ? paramArrayType1 : Parameter(m1, i);
                Type c2 = paramArrayType2 != null && i >= count2 - 1 ? paramArrayType2 : Parameter(m2, i);
                if (c1 == c2)
                {
                    continue;
                }
                switch (FindMostSpecificType(c1, c2, types[i]))
                {
                    case 0: return 0;
                    case 1: p1Less = true; break;
                    case 2: p2Less = true; break;
                }
            }
            if (p1Less == p2Less)
            {
                // Neither is better on the parameters' types: the one with more parameters matched without params.
                if (!p1Less)
                {
                    if (count1 > count2)
                    {
                        return 1;
                    }
                    if (count2 > count1)
                    {
                        return 2;
                    }
                }
                return 0;
            }
            return p1Less ? 1 : 2;
        }

        private static int FindMostSpecificType(Type c1, Type c2, Type? t)
        {
            if (c1 == c2)
            {
                return 0;
            }
            if (c1 == t)
            {
                return 1;
            }
            if (c2 == t)
            {
                return 2;
            }
            if (c1.IsByRef || c2.IsByRef)
            {
                if (c1.IsByRef && c2.IsByRef)
                {
                    c1 = c1.GetElementType()!;
                    c2 = c2.GetElementType()!;
                }
                else if (c1.IsByRef)
                {
                    if (c1.GetElementType() == c2)
                    {
                        return 2;
                    }
                    c1 = c1.GetElementType()!;
                }
                else
                {
                    if (c2.GetElementType() == c1)
                    {
                        return 1;
                    }
                    c2 = c2.GetElementType()!;
                }
            }
            bool c1FromC2;
            bool c2FromC1;
            if (c1.IsPrimitive && c2.IsPrimitive)
            {
                c1FromC2 = CanChangePrimitive(c2, c1);
                c2FromC1 = CanChangePrimitive(c1, c2);
            }
            else
            {
                c1FromC2 = c1.IsAssignableFrom(c2);
                c2FromC1 = c2.IsAssignableFrom(c1);
            }
            if (c1FromC2 == c2FromC1)
            {
                return 0;
            }
            return c1FromC2 ? 2 : 1;
        }

        // DefaultBinder's widening table, by TypeCode (an enum's is its underlying type's): each source's targets.
        internal static bool CanChangePrimitive(Type? source, Type? target)
        {
            if ((source == typeof(IntPtr) && target == typeof(IntPtr)) ||
                (source == typeof(UIntPtr) && target == typeof(UIntPtr)))
            {
                return true;
            }
            int wider = Type.GetTypeCode(source) switch
            {
                TypeCode.Boolean => Bit(TypeCode.Boolean),
                TypeCode.Char => Bit(TypeCode.Char) | Bit(TypeCode.UInt16) | Bit(TypeCode.UInt32) | Bit(TypeCode.Int32) |
                    Bit(TypeCode.UInt64) | Bit(TypeCode.Int64) | Bit(TypeCode.Single) | Bit(TypeCode.Double),
                TypeCode.SByte => Bit(TypeCode.SByte) | Bit(TypeCode.Int16) | Bit(TypeCode.Int32) | Bit(TypeCode.Int64) |
                    Bit(TypeCode.Single) | Bit(TypeCode.Double),
                TypeCode.Byte => Bit(TypeCode.Byte) | Bit(TypeCode.Char) | Bit(TypeCode.UInt16) | Bit(TypeCode.Int16) |
                    Bit(TypeCode.UInt32) | Bit(TypeCode.Int32) | Bit(TypeCode.UInt64) | Bit(TypeCode.Int64) |
                    Bit(TypeCode.Single) | Bit(TypeCode.Double),
                TypeCode.Int16 => Bit(TypeCode.Int16) | Bit(TypeCode.Int32) | Bit(TypeCode.Int64) | Bit(TypeCode.Single) |
                    Bit(TypeCode.Double),
                TypeCode.UInt16 => Bit(TypeCode.UInt16) | Bit(TypeCode.UInt32) | Bit(TypeCode.Int32) |
                    Bit(TypeCode.UInt64) | Bit(TypeCode.Int64) | Bit(TypeCode.Single) | Bit(TypeCode.Double),
                TypeCode.Int32 => Bit(TypeCode.Int32) | Bit(TypeCode.Int64) | Bit(TypeCode.Single) | Bit(TypeCode.Double),
                TypeCode.UInt32 => Bit(TypeCode.UInt32) | Bit(TypeCode.UInt64) | Bit(TypeCode.Int64) |
                    Bit(TypeCode.Single) | Bit(TypeCode.Double),
                TypeCode.Int64 => Bit(TypeCode.Int64) | Bit(TypeCode.Single) | Bit(TypeCode.Double),
                TypeCode.UInt64 => Bit(TypeCode.UInt64) | Bit(TypeCode.Single) | Bit(TypeCode.Double),
                TypeCode.Single => Bit(TypeCode.Single) | Bit(TypeCode.Double),
                TypeCode.Double => Bit(TypeCode.Double),
                TypeCode.Decimal => Bit(TypeCode.Decimal),
                TypeCode.DateTime => Bit(TypeCode.DateTime),
                TypeCode.String => Bit(TypeCode.String),
                _ => 0,
            };
            return (wider & Bit(Type.GetTypeCode(target))) != 0;

            static int Bit(TypeCode code) => 1 << (int)code;
        }

        // RuntimeConstructorInfo.Invoke: an abstract class is not constructed, the arguments are checked and converted
        // into a copy (MethodBase.CheckArguments), and the constructor's exception is wrapped once.
        internal static object Invoke(ConstructorInfo constructor, BindingFlags invokeAttr, Binder? binder,
            object?[] parameters, CultureInfo? culture)
        {
            if (constructor is not RuntimeConstructorInfo marked)
            {
                return constructor.Invoke(invokeAttr, binder, parameters, culture);
            }
            Type type = marked.DeclaringType;
            if (type.IsAbstract)
            {
                throw new MemberAccessException(SR.Format(AbstractClass, type));
            }
            int count = Count(marked);
            if (parameters.Length != count)
            {
                throw new TargetParameterCountException(ParameterCount);
            }
            object?[] arguments = count == 0 ? [] : new object?[count];
            for (int i = 0; i < count; i++)
            {
                arguments[i] = CheckValue(parameters[i], Parameter(marked, i), marked, i, binder, culture);
            }
            if (!marked.IsExpressionExecutable)
            {
                throw new PlatformNotSupportedException(
                    $"Activator.CreateInstance cannot run this constructor of {type}: NetWasm runs a constructor through a Type known only at run time when every parameter is a class, interface, array or a value type other than nint, nuint and Nullable<T>, passed by value.");
            }
            if ((invokeAttr & BindingFlags.DoNotWrapExceptions) != 0)
            {
                return RuntimeMemberExecution.InvokeMarked(marked, null, arguments)!;
            }
            try
            {
                return RuntimeMemberExecution.InvokeMarked(marked, null, arguments)!;
            }
            catch (Exception exception)
            {
                throw new TargetInvocationException(exception);
            }
        }

        // RuntimeType.CheckValue: Type.Missing takes the parameter's default; null is a value type's zero value; an
        // instance of the parameter's type passes as it is; a primitive or enum widens to a primitive or enum parameter;
        // anything else goes to a binder of the caller's, or fails.
        private static object? CheckValue(object? value, Type parameter, MethodBase method, int index, Binder? binder,
            CultureInfo? culture)
        {
            if (value == Type.Missing)
            {
                value = MarkedMembers.DefaultValue(method, index);
                if (value == DBNull.Value)
                {
                    throw new ArgumentException(MissingDefault, "parameters");
                }
            }
            if (TryChangeType(ref value, parameter))
            {
                return value;
            }
            if (binder != null && binder is not DefaultBinder)
            {
                value = binder.ChangeType(value!, parameter, culture);
                if (TryChangeType(ref value, parameter))
                {
                    return value;
                }
            }
            throw new ArgumentException(SR.Format(CannotConvert, value?.GetType(), parameter));
        }

        private static bool TryChangeType(ref object? value, Type parameter)
        {
            if (parameter.IsByRef)
            {
                parameter = parameter.GetElementType()!;
            }
            Type? nullable = Nullable.GetUnderlyingType(parameter);
            if (value is null)
            {
                if (parameter.IsValueType && nullable is null)
                {
                    value = Zero(parameter);
                }
                return true;
            }
            Type source = value.GetType();
            Type target = nullable ?? parameter;
            if (source == target || (!target.IsValueType && target.IsInstanceOfType(value)))
            {
                return true;
            }
            if (!target.IsPrimitive && !target.IsEnum)
            {
                return false;
            }
            CorElementType from = Array.GetPrimitiveType(source);
            CorElementType to = Array.GetPrimitiveType(target);
            if (!from.IsPrimitiveType() || !to.IsPrimitiveType() || !RuntimeHelpers.CanPrimitiveWiden(from, to))
            {
                return false;
            }
            value = Convert(value, target);
            return true;
        }

        // A primitive or enum value as the primitive or enum target, which it widens to.
        private static object Convert(object value, Type target)
        {
            CorElementType from = Array.GetPrimitiveType(value.GetType());
            CorElementType to = Array.GetPrimitiveType(target);
            object widened = Array.Widen(value, from, to);
            if (!target.IsEnum)
            {
                return widened;
            }
            long bits = to switch
            {
                CorElementType.ELEMENT_TYPE_I1 => (sbyte)widened,
                CorElementType.ELEMENT_TYPE_U1 => (byte)widened,
                CorElementType.ELEMENT_TYPE_I2 => (short)widened,
                CorElementType.ELEMENT_TYPE_U2 => (ushort)widened,
                CorElementType.ELEMENT_TYPE_CHAR => (char)widened,
                CorElementType.ELEMENT_TYPE_I4 => (int)widened,
                CorElementType.ELEMENT_TYPE_U4 => (uint)widened,
                CorElementType.ELEMENT_TYPE_I8 => (long)widened,
                _ => unchecked((long)(ulong)widened),
            };
            return MarkedMembers.Value(target, bits)!;
        }

        // A value type's zero value, boxed: a primitive's here, an enum's or struct's from the compiler's table.
        private static object Zero(Type type) => Type.GetTypeCode(type) switch
        {
            _ when type.IsEnum => MarkedMembers.Value(type, 0)!,
            TypeCode.Boolean => false,
            TypeCode.Char => '\0',
            TypeCode.SByte => (sbyte)0,
            TypeCode.Byte => (byte)0,
            TypeCode.Int16 => (short)0,
            TypeCode.UInt16 => (ushort)0,
            TypeCode.Int32 => 0,
            TypeCode.UInt32 => 0u,
            TypeCode.Int64 => 0L,
            TypeCode.UInt64 => 0ul,
            TypeCode.Single => 0f,
            TypeCode.Double => 0d,
            TypeCode.Decimal => 0m,
            TypeCode.DateTime => default(DateTime),
            _ when type == typeof(nint) => (nint)0,
            _ when type == typeof(nuint) => (nuint)0,
            _ => MarkedMembers.Value(type, 0)!,
        };

        // A method's parameter count and types: a descriptor's from its type ids, any other method's from its
        // ParameterInfo.
        internal static int Count(MethodBase method) => method switch
        {
            RuntimeConstructorInfo constructor => constructor.ParameterCount,
            RuntimeMethodInfo descriptor => descriptor.ParameterCount,
            _ => method.GetParameters().Length,
        };

        internal static unsafe Type Parameter(MethodBase method, int index) => method switch
        {
            RuntimeConstructorInfo constructor =>
                Type.GetTypeFromSemanticId(((int*)constructor.ParameterTypeIds)[index]),
            RuntimeMethodInfo descriptor => Type.GetTypeFromSemanticId(((int*)descriptor.ParameterTypeIds)[index]),
            _ => method.GetParameters()[index].ParameterType,
        };
    }

    // Type.DefaultBinder. NetWasm: it binds the methods the program's annotations mark, from their descriptors; the
    // members phase B adds (field and property binding, method selection by types) are not yet available.
    internal sealed class DefaultBinder : Binder
    {
        internal static readonly DefaultBinder Instance = new();

        public override MethodBase BindToMethod(BindingFlags bindingAttr, MethodBase[] match, ref object?[] args,
            ParameterModifier[]? modifiers, CultureInfo? culture, string[]? names, out object? state)
        {
            state = null;
            if (names is not null)
            {
                throw Unavailable();
            }
            args ??= [];
            return MarkedConstructorBinding.Bind(bindingAttr, match, ref args);
        }

        public override FieldInfo BindToField(BindingFlags bindingAttr, FieldInfo[] match, object value,
            CultureInfo? culture) => throw Unavailable();

        public override object ChangeType(object value, Type type, CultureInfo? culture) =>
            throw new NotSupportedException("ChangeType operation is not supported.");

        public override void ReorderArgumentArray(ref object?[] args, object state)
        {
        }

        public override MethodBase? SelectMethod(BindingFlags bindingAttr, MethodBase[] match, Type[] types,
            ParameterModifier[]? modifiers) => throw Unavailable();

        public override PropertyInfo? SelectProperty(BindingFlags bindingAttr, PropertyInfo[] match, Type? returnType,
            Type[]? indexes, ParameterModifier[]? modifiers) => throw Unavailable();

        private static PlatformNotSupportedException Unavailable() => new(
            "Type.DefaultBinder binds the constructors Activator.CreateInstance reaches on NetWasm; binding by name, fields, properties and method selection by types are not available.");
    }
}
