// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// The strings System.Reflection.DispatchProxy uses, from CoreLib's SR classes (dotnet/runtime deae2e32bf0e018e09d64597b7c59b62b73bb3ce)
// or System.Reflection.DispatchProxy's Strings.resx at that commit.

namespace System
{
    internal static partial class SR
    {
        private static readonly bool s_usingResourceKeys = GetUsingResourceKeysSwitchValue();

        // This method is a target of ILLink substitution.
        private static bool GetUsingResourceKeysSwitchValue() => AppContext.TryGetSwitch("System.Resources.UseSystemResourceKeys", out bool usingResourceKeys) ? usingResourceKeys : false;

        // This method is used to decide if we need to append the exception message parameters to the message when calling SR.Format.
        // by default it returns the value of System.Resources.UseSystemResourceKeys AppContext switch or false if not specified.
        // Native code generators can replace the value this returns based on user input at the time of native code generation.
        // The trimming tools are also capable of replacing the value of this method when the application is being trimmed.
        internal static bool UsingResourceKeys() => s_usingResourceKeys;

        internal static string Format(string resourceFormat, object? p1)
        {
            if (UsingResourceKeys())
            {
                return string.Join(", ", resourceFormat, p1);
            }

            return string.Format(resourceFormat, p1);
        }

        internal static string Format(string resourceFormat, object? p1, object? p2)
        {
            if (UsingResourceKeys())
            {
                return string.Join(", ", resourceFormat, p1, p2);
            }

            return string.Format(resourceFormat, p1, p2);
        }

        internal static string Format(string resourceFormat, object? p1, object? p2, object? p3)
        {
            if (UsingResourceKeys())
            {
                return string.Join(", ", resourceFormat, p1, p2, p3);
            }

            return string.Format(resourceFormat, p1, p2, p3);
        }

        internal static string Format(string resourceFormat, params object?[]? args)
        {
            if (args != null)
            {
                if (UsingResourceKeys())
                {
                    return resourceFormat + ", " + string.Join(", ", args);
                }

                return string.Format(resourceFormat, args);
            }

            return resourceFormat;
        }

        internal static string Format(IFormatProvider? provider, string resourceFormat, object? p1)
        {
            if (UsingResourceKeys())
            {
                return string.Join(", ", resourceFormat, p1);
            }

            return string.Format(provider, resourceFormat, p1);
        }

        internal static string Format(IFormatProvider? provider, string resourceFormat, object? p1, object? p2)
        {
            if (UsingResourceKeys())
            {
                return string.Join(", ", resourceFormat, p1, p2);
            }

            return string.Format(provider, resourceFormat, p1, p2);
        }

        internal static string Format(IFormatProvider? provider, string resourceFormat, object? p1, object? p2, object? p3)
        {
            if (UsingResourceKeys())
            {
                return string.Join(", ", resourceFormat, p1, p2, p3);
            }

            return string.Format(provider, resourceFormat, p1, p2, p3);
        }

        internal static string Format(IFormatProvider? provider, string resourceFormat, params object?[]? args)
        {
            if (args != null)
            {
                if (UsingResourceKeys())
                {
                    return resourceFormat + ", " + string.Join(", ", args);
                }

                return string.Format(provider, resourceFormat, args);
            }

            return resourceFormat;
        }

        internal static string InterfaceType_Must_Be_Interface => UsingResourceKeys() ? "InterfaceType_Must_Be_Interface" : "The type '{0}' must be an interface, not a class.";
        internal static string BaseType_Cannot_Be_Sealed => UsingResourceKeys() ? "BaseType_Cannot_Be_Sealed" : "The base type '{0}' cannot be sealed.";
        internal static string BaseType_Cannot_Be_Abstract => UsingResourceKeys() ? "BaseType_Cannot_Be_Abstract" : "The base type '{0}' cannot be abstract.";
        internal static string BaseType_Must_Have_Default_Ctor => UsingResourceKeys() ? "BaseType_Must_Have_Default_Ctor" : "The base type '{0}' must have a public parameterless constructor.";
        internal static string ProxyType_Must_Be_Derived_From_DispatchProxy => UsingResourceKeys() ? "ProxyType_Must_Be_Derived_From_DispatchProxy" : "The provided proxy type '{0}' must be derived from 'DispatchProxy'.";
        internal static string DispatchProxy_Method_Invocation_Cannot_Be_Static => UsingResourceKeys() ? "DispatchProxy_Method_Invocation_Cannot_Be_Static" : "DispatchProxy does not support invocation of static virtual members.";
        internal static string Arg_EmptyArray => UsingResourceKeys() ? "Arg_EmptyArray" : "Array may not be empty.";
    }
}
