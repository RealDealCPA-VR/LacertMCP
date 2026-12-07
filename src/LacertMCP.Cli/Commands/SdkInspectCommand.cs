using System;
using System.Collections.Generic;
using System.CommandLine;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using LacertMCP.Server.Bridge;
using Microsoft.Win32;

namespace LacertMCP.Cli.Commands
{
    /// <summary>
    /// <c>lacerte-mcp sdk-inspect [--out file] [--factories]</c>
    ///
    /// <para>
    /// Prints what the installed Lacerte SDK actually exposes: the COM names it
    /// registered, the assemblies behind them, and every public type with its
    /// methods, properties and enum values. The bridge calls the SDK by name
    /// (late bound), and those names came from the SDK's Developer
    /// Instructions; this is how they are checked against a real install.
    /// </para>
    /// <para>
    /// Reads type information only. It opens no data folder, reads no client
    /// and writes nothing. <c>--factories</c> additionally creates the SDK's
    /// reader / writer / registration / client objects, without calling any
    /// method on them, to report their runtime types.
    /// </para>
    /// </summary>
    public static class SdkInspectCommand
    {
        private static readonly string[] Factories =
        {
            "CreateTPRegister", "CreateDBFReader", "CreateDBFWriter", "CreateClient", "CreateClientList",
        };

        public static Command Build()
        {
            var cmd = new Command("sdk-inspect",
                "Print what the installed Lacerte SDK exposes (registered COM names, assemblies, types, methods, enum values). " +
                "Type information only: no client data is read and nothing is written.");
            var outOpt = new Option<string?>("--out", "Also write the output to this file.");
            var factoriesOpt = new Option<bool>("--factories", () => false,
                "Also create the SDK's reader, writer, registration, client and client-list objects (no method is called on them) and report their runtime types.");
            cmd.AddOption(outOpt);
            cmd.AddOption(factoriesOpt);
            cmd.SetHandler(context =>
            {
                var outPath = context.ParseResult.GetValueForOption(outOpt);
                var factories = context.ParseResult.GetValueForOption(factoriesOpt);
                var sb = new StringBuilder();
                int exit;
                using (var sw = new StringWriter(sb, CultureInfo.InvariantCulture))
                {
                    exit = Run(sw, factories);
                }
                Console.Out.Write(sb.ToString());
                if (!string.IsNullOrWhiteSpace(outPath))
                {
                    try
                    {
                        File.WriteAllText(outPath!, sb.ToString(), new UTF8Encoding(false));
                        Console.Out.WriteLine("Written to " + Path.GetFullPath(outPath!));
                    }
                    catch (Exception ex)
                    {
                        Console.Error.WriteLine("Couldn't write " + outPath + ": " + ex.Message);
                        exit = 1;
                    }
                }
                context.ExitCode = exit;
            });
            return cmd;
        }

        /// <summary>Exit 0 when the SDK class resolved and its assembly was described; 1 otherwise.</summary>
        public static int Run(TextWriter w, bool factories)
        {
            w.WriteLine("lacerte-mcp sdk-inspect");
            w.WriteLine("process: " + (Environment.Is64BitProcess ? "64-bit" : "32-bit") + ", CLR " + Environment.Version);
            w.WriteLine();

            if (Environment.OSVersion.Platform != PlatformID.Win32NT)
            {
                w.WriteLine("The Lacerte SDK is Windows-only; nothing to inspect on " + Environment.OSVersion.Platform + ".");
                return 1;
            }

            w.WriteLine("== COM names tried ==");
            Type? comType = null;
            string? resolved = null;
            foreach (var candidate in SdkProgIds.LacerteAccessCandidates)
            {
                Type? t = null;
                try { t = Type.GetTypeFromProgID(candidate); } catch (Exception) { /* treated as missing */ }
                w.WriteLine("  " + candidate + ": " + (t != null ? "registered, CLSID {" + t.GUID.ToString().ToUpperInvariant() + "}" : "not registered"));
                if (t != null && comType == null) { comType = t; resolved = candidate; }
            }
            w.WriteLine();

            w.WriteLine("== Registered ProgIDs starting with LacerteSDK ==");
            foreach (var line in ListSdkProgIds()) w.WriteLine("  " + line);
            w.WriteLine();

            if (comType == null)
            {
                w.WriteLine("RESULT: the Lacerte SDK COM class is not registered under any name this server tries.");
                return 1;
            }

            w.WriteLine("== Registration of " + resolved + " ==");
            var reg = ReadInprocServer(comType.GUID);
            foreach (var kv in reg) w.WriteLine("  " + kv.Key + " = " + kv.Value);
            w.WriteLine();

            Assembly? main = LoadSdkAssembly(reg, w);
            var described = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (main != null)
            {
                DescribeAssembly(main, w, described);
                foreach (var name in SafeReferences(main))
                {
                    if (!IsSdkAssemblyName(name.Name)) continue;
                    try { DescribeAssembly(Assembly.Load(name), w, described); }
                    catch (Exception ex) { w.WriteLine("== " + name.FullName + " ==\n  could not load: " + ex.Message + "\n"); }
                }
            }

            w.WriteLine("== Activation ==");
            object? access = null;
            try
            {
                access = Activator.CreateInstance(comType);
                DescribeInstance("LacerteAccess", access, w);
                if (factories && access != null)
                {
                    foreach (var f in Factories)
                    {
                        object? made = null;
                        try
                        {
                            made = Invoke(access, f);
                            DescribeInstance(f + "()", made, w);
                        }
                        catch (Exception ex)
                        {
                            w.WriteLine("  " + f + "(): FAILED " + ex.GetType().Name + ": " + Unwrap(ex).Message);
                        }
                        finally { Release(made); }
                    }
                }
                else if (!factories)
                {
                    w.WriteLine("  (factory objects not created; pass --factories to include them)");
                }
            }
            catch (Exception ex)
            {
                w.WriteLine("  creating " + resolved + " FAILED " + ex.GetType().Name + ": " + Unwrap(ex).Message);
                return 1;
            }
            finally { Release(access); }

            w.WriteLine();
            w.WriteLine("RESULT: " + (main != null ? "described." : "the COM class resolved, but its assembly could not be loaded for inspection."));
            return main != null ? 0 : 1;
        }

        // -----------------------------------------------------------------

        private static IEnumerable<string> ListSdkProgIds()
        {
            var lines = new List<string>();
            try
            {
                var classes = Registry.ClassesRoot;
                foreach (var name in classes.GetSubKeyNames())
                {
                    if (!name.StartsWith("LacerteSDK", StringComparison.OrdinalIgnoreCase)) continue;
                    string clsid = "(no CLSID)";
                    try
                    {
                        using var k = classes.OpenSubKey(name + "\\CLSID");
                        clsid = k?.GetValue(null) as string ?? clsid;
                    }
                    catch (Exception) { /* listed without a CLSID */ }
                    lines.Add(name + "  " + clsid);
                }
            }
            catch (Exception ex)
            {
                lines.Add("could not list: " + ex.Message);
            }
            if (lines.Count == 0) lines.Add("(none)");
            return lines;
        }

        private static List<KeyValuePair<string, string>> ReadInprocServer(Guid clsid)
        {
            var result = new List<KeyValuePair<string, string>>();
            var path = "CLSID\\{" + clsid.ToString().ToUpperInvariant() + "}\\InprocServer32";
            try
            {
                using var k = Registry.ClassesRoot.OpenSubKey(path);
                if (k == null)
                {
                    result.Add(new KeyValuePair<string, string>(path, "(key not found)"));
                    return result;
                }
                foreach (var name in k.GetValueNames())
                {
                    result.Add(new KeyValuePair<string, string>(
                        string.IsNullOrEmpty(name) ? "(default)" : name,
                        Convert.ToString(k.GetValue(name), CultureInfo.InvariantCulture) ?? string.Empty));
                }
            }
            catch (Exception ex)
            {
                result.Add(new KeyValuePair<string, string>(path, "could not read: " + ex.Message));
            }
            return result;
        }

        private static Assembly? LoadSdkAssembly(List<KeyValuePair<string, string>> reg, TextWriter w)
        {
            string? Value(string name) => reg.FirstOrDefault(kv => string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase)).Value;

            var fullName = Value("Assembly");
            if (!string.IsNullOrWhiteSpace(fullName))
            {
                try { return Assembly.Load(fullName!); }
                catch (Exception ex) { w.WriteLine("  Assembly.Load(\"" + fullName + "\") failed: " + ex.Message); }
            }
            var codeBase = Value("CodeBase");
            if (!string.IsNullOrWhiteSpace(codeBase))
            {
                try { return Assembly.LoadFrom(new Uri(codeBase!).LocalPath); }
                catch (Exception ex) { w.WriteLine("  Assembly.LoadFrom(\"" + codeBase + "\") failed: " + ex.Message); }
            }
            if (string.IsNullOrWhiteSpace(fullName) && string.IsNullOrWhiteSpace(codeBase))
            {
                w.WriteLine("  The registration names no .NET assembly (not a .NET class, or registered another way).");
            }
            return null;
        }

        private static bool IsSdkAssemblyName(string? name)
            => !string.IsNullOrEmpty(name) && name!.StartsWith("Lacerte", StringComparison.OrdinalIgnoreCase);

        private static IEnumerable<AssemblyName> SafeReferences(Assembly a)
        {
            try { return a.GetReferencedAssemblies(); }
            catch (Exception) { return Array.Empty<AssemblyName>(); }
        }

        private static void DescribeAssembly(Assembly a, TextWriter w, HashSet<string> described)
        {
            if (!described.Add(a.FullName ?? a.GetName().Name ?? string.Empty)) return;
            w.WriteLine("== Assembly " + a.FullName + " ==");
            try { w.WriteLine("  location: " + a.Location); } catch (Exception) { /* dynamic */ }
            w.WriteLine("  runtime: " + a.ImageRuntimeVersion + (a.GlobalAssemblyCache ? ", in the GAC" : string.Empty));
            w.WriteLine("  references: " + string.Join(", ", SafeReferences(a).Select(r => r.Name + " " + r.Version)));

            Type[] types;
            try { types = a.GetTypes(); }
            catch (ReflectionTypeLoadException ex)
            {
                types = ex.Types.Where(t => t != null).ToArray()!;
                w.WriteLine("  (some types could not be loaded: " + ex.LoaderExceptions.FirstOrDefault()?.Message + ")");
            }

            foreach (var t in types.Where(t => t.IsPublic || t.IsNestedPublic).OrderBy(t => t.FullName, StringComparer.Ordinal))
            {
                DescribeType(t, w);
            }
            var hidden = types.Where(t => !(t.IsPublic || t.IsNestedPublic) && !t.Name.StartsWith("<", StringComparison.Ordinal))
                .Select(t => t.FullName + ImplementsText(t)).OrderBy(n => n, StringComparer.Ordinal).ToList();
            if (hidden.Count > 0)
            {
                w.WriteLine("  non-public types: ");
                foreach (var h in hidden) w.WriteLine("    " + h);
            }
            w.WriteLine();
        }

        private static string ImplementsText(Type t)
        {
            try
            {
                var names = t.GetInterfaces().Where(i => IsSdkAssemblyName(i.Assembly.GetName().Name)).Select(i => i.Name).ToArray();
                return names.Length == 0 ? string.Empty : " : " + string.Join(", ", names);
            }
            catch (Exception) { return string.Empty; }
        }

        private static void DescribeType(Type t, TextWriter w)
        {
            string kind = t.IsEnum ? "enum" : t.IsInterface ? "interface" : t.IsValueType ? "struct" : "class";
            var extras = new List<string>();
            try
            {
                var comVisible = t.GetCustomAttributes(typeof(ComVisibleAttribute), false).OfType<ComVisibleAttribute>().FirstOrDefault();
                if (comVisible != null) extras.Add("ComVisible=" + comVisible.Value);
                var guid = t.GetCustomAttributes(typeof(GuidAttribute), false).OfType<GuidAttribute>().FirstOrDefault();
                if (guid != null) extras.Add("Guid=" + guid.Value);
                var itf = t.GetCustomAttributes(typeof(InterfaceTypeAttribute), false).OfType<InterfaceTypeAttribute>().FirstOrDefault();
                if (itf != null) extras.Add("InterfaceType=" + itf.Value);
                var cls = t.GetCustomAttributes(typeof(ClassInterfaceAttribute), false).OfType<ClassInterfaceAttribute>().FirstOrDefault();
                if (cls != null) extras.Add("ClassInterface=" + cls.Value);
                var prog = t.GetCustomAttributes(typeof(ProgIdAttribute), false).OfType<ProgIdAttribute>().FirstOrDefault();
                if (prog != null) extras.Add("ProgId=" + prog.Value);
            }
            catch (Exception) { /* attributes are a bonus */ }

            w.WriteLine("  " + kind + " " + t.FullName + ImplementsText(t) + (extras.Count > 0 ? "  [" + string.Join(", ", extras) + "]" : string.Empty));

            if (t.IsEnum)
            {
                try
                {
                    foreach (var name in Enum.GetNames(t))
                    {
                        var value = Convert.ToInt64(Enum.Parse(t, name), CultureInfo.InvariantCulture);
                        w.WriteLine("      " + name + " = " + value.ToString(CultureInfo.InvariantCulture));
                    }
                }
                catch (Exception ex) { w.WriteLine("      (enum values unavailable: " + ex.Message + ")"); }
                return;
            }

            try
            {
                const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
                foreach (var c in t.GetConstructors(flags))
                {
                    w.WriteLine("      ctor(" + Parameters(c.GetParameters()) + ")");
                }
                foreach (var p in t.GetProperties(flags).OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    w.WriteLine("      property " + TypeName(p.PropertyType) + " " + p.Name + " {" + (p.CanRead ? " get;" : string.Empty) + (p.CanWrite ? " set;" : string.Empty) + " }");
                }
                foreach (var m in t.GetMethods(flags).Where(m => !m.IsSpecialName).OrderBy(m => m.Name, StringComparer.Ordinal))
                {
                    w.WriteLine("      " + (m.IsStatic ? "static " : string.Empty) + TypeName(m.ReturnType) + " " + m.Name + "(" + Parameters(m.GetParameters()) + ")");
                }
            }
            catch (Exception ex)
            {
                w.WriteLine("      (members unavailable: " + ex.Message + ")");
            }
        }

        private static string Parameters(ParameterInfo[] ps)
            => string.Join(", ", ps.Select(p =>
            {
                var t = p.ParameterType;
                string prefix = string.Empty;
                if (t.IsByRef)
                {
                    prefix = p.IsOut ? "out " : "ref ";
                    t = t.GetElementType()!;
                }
                return prefix + TypeName(t) + " " + p.Name + (p.IsOptional ? " = optional" : string.Empty);
            }));

        private static string TypeName(Type t)
        {
            if (t == typeof(void)) return "void";
            if (t == typeof(string)) return "string";
            if (t == typeof(int)) return "int";
            if (t == typeof(bool)) return "bool";
            if (t == typeof(object)) return "object";
            if (t == typeof(char)) return "char";
            if (t == typeof(double)) return "double";
            if (t == typeof(long)) return "long";
            if (t.IsArray) return TypeName(t.GetElementType()!) + "[]";
            if (t.IsGenericType)
            {
                var name = t.Name;
                var tick = name.IndexOf('`');
                if (tick > 0) name = name.Substring(0, tick);
                return name + "<" + string.Join(", ", t.GetGenericArguments().Select(TypeName)) + ">";
            }
            return IsSdkAssemblyName(t.Assembly.GetName().Name) ? t.Name : (t.FullName ?? t.Name);
        }

        private static void DescribeInstance(string label, object? instance, TextWriter w)
        {
            if (instance == null)
            {
                w.WriteLine("  " + label + ": returned null");
                return;
            }
            var t = instance.GetType();
            bool com = Marshal.IsComObject(instance);
            w.WriteLine("  " + label + ": " + t.FullName +
                        (com ? "  (COM object)" : "  (managed object, " + (t.IsPublic ? "public" : "NOT public") + ")"));
            if (!com)
            {
                var itfs = t.GetInterfaces().Select(i => i.FullName).OrderBy(n => n, StringComparer.Ordinal).ToArray();
                w.WriteLine("      interfaces: " + (itfs.Length == 0 ? "(none)" : string.Join(", ", itfs)));
            }
        }

        private static object? Invoke(object target, string method)
        {
            var t = target.GetType();
            if (Marshal.IsComObject(target))
            {
                return t.InvokeMember(method, BindingFlags.InvokeMethod, null, target, Array.Empty<object>(), CultureInfo.InvariantCulture);
            }
            foreach (var candidate in t.GetInterfaces().Concat(new[] { t }))
            {
                var m = candidate.GetMethod(method, BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
                if (m != null) return m.Invoke(target, null);
            }
            throw new MissingMethodException(t.FullName, method);
        }

        private static Exception Unwrap(Exception ex)
            => ex is TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : ex;

        private static void Release(object? o)
        {
            if (o == null) return;
            try { if (Marshal.IsComObject(o)) Marshal.ReleaseComObject(o); }
            catch (Exception) { /* best-effort */ }
        }
    }
}
