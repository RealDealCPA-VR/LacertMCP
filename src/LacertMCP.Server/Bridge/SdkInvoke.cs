using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;

namespace LacertMCP.Server.Bridge
{
    /// <summary>
    /// Late-bound calls into Lacerte SDK objects that work for both shapes the
    /// SDK can hand back:
    ///
    /// <list type="bullet">
    ///   <item><description>a true COM object (RCW): invoked through IDispatch
    ///     (<see cref="Type.InvokeMember(string, BindingFlags, Binder, object, object[], ParameterModifier[], CultureInfo, string[])"/>);</description></item>
    ///   <item><description>a managed object: the SDK is a .NET assembly
    ///     registered for COM, and the CLR hands a .NET caller the managed
    ///     object itself. Its factory methods can return NON-PUBLIC classes
    ///     that implement public interfaces; C# <c>dynamic</c> cannot call
    ///     members of an inaccessible type, so the call is resolved against the
    ///     object's interfaces (then its own type) by reflection.</description></item>
    /// </list>
    ///
    /// Argument conversion is deliberately narrow: string to/from numbers,
    /// char to string, and a number or name into an enum parameter. Nothing
    /// else is guessed; a call that matches no member throws
    /// <see cref="MissingMethodException"/> naming what the object does offer.
    /// </summary>
    internal static class SdkInvoke
    {
        /// <summary>Calls <paramref name="method"/> with no by-ref arguments.</summary>
        internal static object? Call(object target, string method, params object?[] args)
            => CallRef(target, method, args ?? Array.Empty<object?>());

        /// <summary>
        /// Calls <paramref name="method"/>. By-ref parameters are written back
        /// into <paramref name="args"/> (read them from the array afterwards).
        /// <paramref name="byRef"/> lists the argument positions the SDK
        /// documents as <c>ref</c>: a COM object needs to be told, a managed
        /// object's signature says so itself.
        /// </summary>
        internal static object? CallRef(object target, string method, object?[] args, params int[] byRef)
        {
            if (target == null) throw new ArgumentNullException(nameof(target));
            args ??= Array.Empty<object?>();

            if (Marshal.IsComObject(target))
            {
                return CallCom(target, method, args, byRef ?? Array.Empty<int>());
            }

            var candidates = FindMethods(target.GetType(), method, args.Length);
            if (candidates.Count == 0)
            {
                throw new MissingMethodException(
                    target.GetType().FullName + " has no method " + method + " taking " + args.Length +
                    " argument(s). It offers: " + DescribeMembers(target.GetType()));
            }

            Exception? lastConversion = null;
            foreach (var m in candidates)
            {
                object?[] converted;
                try { converted = ConvertArgs(m.GetParameters(), args); }
                catch (Exception ex) when (ex is InvalidCastException || ex is FormatException || ex is OverflowException || ex is ArgumentException)
                {
                    lastConversion = ex;
                    continue;
                }

                object? result;
                try { result = m.Invoke(target, converted); }
                catch (TargetInvocationException tie) when (tie.InnerException != null)
                {
                    // Surface the SDK's own exception, not the reflection wrapper.
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(tie.InnerException).Throw();
                    throw;
                }

                var ps = m.GetParameters();
                for (int i = 0; i < ps.Length; i++)
                {
                    if (ps[i].ParameterType.IsByRef) args[i] = converted[i];
                }
                return result;
            }

            throw new MissingMethodException(
                target.GetType().FullName + "." + method + ": the arguments don't fit any overload (" +
                (lastConversion?.Message ?? "no detail") + "). Overloads: " +
                string.Join("; ", candidates.Select(Signature)));
        }

        /// <summary>Sets a property (enum properties accept a number or a member name).</summary>
        internal static void Set(object target, string property, object? value)
        {
            if (target == null) throw new ArgumentNullException(nameof(target));

            if (Marshal.IsComObject(target))
            {
                target.GetType().InvokeMember(property, BindingFlags.SetProperty, null, target,
                    new[] { value }, CultureInfo.InvariantCulture);
                return;
            }

            var prop = FindProperty(target.GetType(), property);
            if (prop == null || !prop.CanWrite)
            {
                throw new MissingMemberException(
                    target.GetType().FullName + " has no settable property " + property +
                    ". It offers: " + DescribeMembers(target.GetType()));
            }
            try
            {
                prop.SetValue(target, ConvertArg(prop.PropertyType, value));
            }
            catch (TargetInvocationException tie) when (tie.InnerException != null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(tie.InnerException).Throw();
                throw;
            }
        }

        /// <summary>
        /// An SDK status result (a TAPIStatus / TPSDKStatus enum from a managed
        /// object, a number from COM) as its integer value.
        /// </summary>
        internal static int ToInt(object? result, string what)
        {
            if (result == null) throw new InvalidCastException(what + " returned nothing; a status was expected.");
            if (result is Enum e) return Convert.ToInt32(e, CultureInfo.InvariantCulture);
            return Convert.ToInt32(result, CultureInfo.InvariantCulture);
        }

        internal static bool ToBool(object? result, string what)
        {
            if (result == null) throw new InvalidCastException(what + " returned nothing; true or false was expected.");
            return Convert.ToBoolean(result, CultureInfo.InvariantCulture);
        }

        // -----------------------------------------------------------------

        private static object? CallCom(object target, string method, object?[] args, int[] byRef)
        {
            ParameterModifier[]? modifiers = null;
            if (args.Length > 0 && byRef.Length > 0)
            {
                var mod = new ParameterModifier(args.Length);
                foreach (var i in byRef)
                {
                    if (i >= 0 && i < args.Length) mod[i] = true;
                }
                modifiers = new[] { mod };
            }
            try
            {
                return target.GetType().InvokeMember(method, BindingFlags.InvokeMethod, null, target,
                    args, modifiers, CultureInfo.InvariantCulture, null);
            }
            catch (TargetInvocationException tie) when (tie.InnerException != null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(tie.InnerException).Throw();
                throw;
            }
        }

        /// <summary>Interfaces first (they are callable even when the class is not public), then the type itself.</summary>
        private static List<MethodInfo> FindMethods(Type type, string name, int argCount)
        {
            var found = new List<MethodInfo>();
            foreach (var t in SearchOrder(type))
            {
                MethodInfo[] methods;
                try { methods = t.GetMethods(BindingFlags.Public | BindingFlags.Instance); }
                catch (Exception) { continue; }
                foreach (var m in methods)
                {
                    if (!string.Equals(m.Name, name, StringComparison.Ordinal)) continue;
                    if (m.IsGenericMethodDefinition) continue;
                    if (m.GetParameters().Length != argCount) continue;
                    if (!found.Any(f => SameSignature(f, m))) found.Add(m);
                }
            }
            return found;
        }

        private static PropertyInfo? FindProperty(Type type, string name)
        {
            foreach (var t in SearchOrder(type))
            {
                PropertyInfo? p;
                try { p = t.GetProperty(name, BindingFlags.Public | BindingFlags.Instance); }
                catch (AmbiguousMatchException) { p = null; }
                if (p != null && p.CanWrite) return p;
            }
            return null;
        }

        private static IEnumerable<Type> SearchOrder(Type type)
        {
            foreach (var i in type.GetInterfaces()) yield return i;
            for (var t = type; t != null && t != typeof(object); t = t.BaseType) yield return t;
        }

        private static bool SameSignature(MethodInfo a, MethodInfo b)
        {
            var pa = a.GetParameters();
            var pb = b.GetParameters();
            if (pa.Length != pb.Length) return false;
            for (int i = 0; i < pa.Length; i++)
            {
                if (pa[i].ParameterType != pb[i].ParameterType) return false;
            }
            return true;
        }

        private static object?[] ConvertArgs(ParameterInfo[] parameters, object?[] args)
        {
            var converted = new object?[args.Length];
            for (int i = 0; i < args.Length; i++)
            {
                var pt = parameters[i].ParameterType;
                if (pt.IsByRef) pt = pt.GetElementType()!;
                converted[i] = ConvertArg(pt, args[i]);
            }
            return converted;
        }

        internal static object? ConvertArg(Type parameterType, object? value)
        {
            var target = Nullable.GetUnderlyingType(parameterType) ?? parameterType;
            if (value == null)
            {
                return target.IsValueType && Nullable.GetUnderlyingType(parameterType) == null
                    ? Activator.CreateInstance(target)
                    : null;
            }
            if (target.IsInstanceOfType(value)) return value;
            if (target == typeof(object)) return value;

            if (target.IsEnum)
            {
                if (value is string s)
                {
                    if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)) return Enum.ToObject(target, n);
                    return Enum.Parse(target, s, ignoreCase: true);
                }
                if (value is char c) return Enum.Parse(target, c.ToString(), ignoreCase: true);
                return Enum.ToObject(target, Convert.ToInt64(value, CultureInfo.InvariantCulture));
            }
            if (target == typeof(string))
            {
                return value is IFormattable f ? f.ToString(null, CultureInfo.InvariantCulture) : value.ToString();
            }
            if (target == typeof(char))
            {
                if (value is string cs && cs.Length == 1) return cs[0];
                throw new InvalidCastException("Expected a single character, got '" + value + "'.");
            }
            if (value is char ch && IsNumeric(target))
            {
                throw new InvalidCastException("A character can't be passed where a number is expected.");
            }
            if (target.IsPrimitive || target == typeof(decimal))
            {
                return Convert.ChangeType(value, target, CultureInfo.InvariantCulture);
            }
            throw new InvalidCastException("Can't pass " + value.GetType().Name + " where " + target.Name + " is expected.");
        }

        private static bool IsNumeric(Type t)
            => t == typeof(int) || t == typeof(long) || t == typeof(short) || t == typeof(byte)
               || t == typeof(uint) || t == typeof(ulong) || t == typeof(ushort) || t == typeof(sbyte)
               || t == typeof(double) || t == typeof(float) || t == typeof(decimal);

        private static string Signature(MethodInfo m)
            => m.Name + "(" + string.Join(", ", m.GetParameters().Select(p =>
                   (p.ParameterType.IsByRef ? "ref " + p.ParameterType.GetElementType()!.Name : p.ParameterType.Name) + " " + p.Name)) + ")";

        private static string DescribeMembers(Type type)
        {
            var names = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var t in SearchOrder(type))
            {
                try
                {
                    foreach (var m in t.GetMethods(BindingFlags.Public | BindingFlags.Instance))
                    {
                        if (m.IsSpecialName || m.DeclaringType == typeof(object)) continue;
                        names.Add(Signature(m));
                    }
                    foreach (var p in t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                    {
                        names.Add(p.PropertyType.Name + " " + p.Name);
                    }
                }
                catch (Exception) { /* a type that can't be reflected adds nothing */ }
            }
            return names.Count == 0 ? "(no public members)" : string.Join("; ", names);
        }
    }
}
