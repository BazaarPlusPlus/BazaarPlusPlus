// Resolve metadata using the same HarmonyX build that ships in Managed.
// Never install patches. Resolve only patches enabled by Prepare on iOS.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;

class HarmonyTargets
{
    const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic |
                             BindingFlags.Instance | BindingFlags.Static;
    static readonly Harmony harmony = new Harmony("bpp.aot");
    static readonly SortedSet<string> targets = new SortedSet<string>(StringComparer.Ordinal);

    static void Add(MethodBase method)
    {
        if (method == null) throw new InvalidOperationException("Unresolved target");
        if (method.GetMethodBody() == null)
            throw new InvalidOperationException("Patch target has no IL body: " + method);
        var key = method.Module.Assembly.GetName().Name + ":" + method.MetadataToken.ToString("x8");
        targets.Add(key);
    }

    static void Resolve(Type type)
    {
        // HarmonyX merges class and method attributes and recognizes convention-based
        // TargetMethod(s). Its pinned processor exposes discovery separately from Patch().
        var cls = typeof(PatchClassProcessor);
        var processor = Activator.CreateInstance(cls, All, null, new object[] { harmony, type, true }, null);
        var bulk = (List<MethodBase>)cls.GetMethod("GetBulkMethods", All).Invoke(processor, null);
        var auxiliary = (IDictionary)cls.GetField("auxilaryMethods", All).GetValue(processor);
        if (bulk.Count > 0 || auxiliary.Contains(typeof(HarmonyTargetMethods)))
        {
            foreach (var target in bulk) Add(target);
            return;
        }
        var resolve = cls.Assembly.GetType("HarmonyLib.PatchTools").GetMethod("GetOriginalMethod", All);
        var patches = (IEnumerable)cls.GetField("patchMethods", All).GetValue(processor);
        int count = 0;
        foreach (var patch in patches)
        {
            var info = (HarmonyMethod)patch.GetType().GetField("info", All).GetValue(patch);
            // Enumerator (and Async on Harmony versions supporting it) resolves to
            // MoveNext. Preserve the outer method too for these patch kinds.
            Add((MethodBase)resolve.Invoke(null, new object[] { info }));
            if (info.methodType == MethodType.Enumerator || info.methodType.ToString() == "Async")
            {
                info.methodType = MethodType.Normal;
                Add((MethodBase)resolve.Invoke(null, new object[] { info }));
            }
            count++;
        }
        if (count == 0) throw new InvalidOperationException("No patches");
    }

    static void Main(string[] args)
    {
        var mod = Assembly.LoadFrom(args[0]);
        // AccessTools.TypeByName searches loaded assemblies, even for unreferenced types.
        foreach (var path in Directory.GetFiles(Path.GetDirectoryName(mod.Location), "*.dll")
                                      .OrderBy(p => p, StringComparer.Ordinal))
        {
            try { Assembly.LoadFrom(path); }
            catch (BadImageFormatException) {}
            catch (FileLoadException) {}
            catch (FileNotFoundException) {}
        }
        var platform = mod.GetType("BazaarPlusPlus.Host.HostPlatformKey");
        if (platform != null)
            platform.GetMethod("UseIos", All).Invoke(null, null);
        // Unity's platform API is unavailable in the standalone Mono process.
        mod.GetType("BazaarPlusPlus.GameInterop.Touch.TouchPlatform")
            ?.GetField("_isMobile", All)?.SetValue(null, (bool?)true);
        int count = 0;
        foreach (var type in mod.GetTypes())
        {
            var methods = type.GetMethods(All | BindingFlags.DeclaredOnly);
            if (!type.IsDefined(typeof(HarmonyPatch), false) &&
                !methods.Any(m => m.IsDefined(typeof(HarmonyPatch), false) ||
                                  m.IsDefined(typeof(HarmonyTargetMethod), false) ||
                                  m.IsDefined(typeof(HarmonyTargetMethods), false))) continue;
            try
            {
                var prepare = methods.SingleOrDefault(m => m.IsStatic && m.ReturnType == typeof(bool)
                    && m.GetParameters().Length == 0
                    && (m.IsDefined(typeof(HarmonyPrepare), false) || m.Name == "Prepare"));
                if (prepare != null && !(bool)prepare.Invoke(null, null))
                {
                    Console.Error.WriteLine("Skipped inactive target: " + type.FullName);
                    continue;
                }
                Resolve(type);
            }
            catch (Exception ex)
            {
                throw new Exception(type.FullName, ex);
            }
            count++;
        }
        Console.Error.WriteLine("Resolved {0} classes, {1} targets", count, targets.Count);
        File.WriteAllLines(args[1], targets);
    }
}
