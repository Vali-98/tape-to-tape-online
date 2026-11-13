using System;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using T2TOnline.Core.Protocol;

namespace T2TOnline.Core.Tests.Diagnostics;

public sealed class DirectBuildSecurityTests
{
    [Fact]
    public void Runtime_has_no_Steam_native_imports_or_assembly_dependency()
    {
        Assembly core = typeof(ProtocolInfo).Assembly;
        Assert.DoesNotContain(core.GetReferencedAssemblies(), a => a.Name == "T2TOnline.Steam");
        foreach (MethodInfo method in core.GetTypes().SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance)))
        {
            DllImportAttribute? import = method.GetCustomAttribute<DllImportAttribute>();
            Assert.True(import == null || !import.Value.Contains("steam", StringComparison.OrdinalIgnoreCase));
        }

        Assert.DoesNotContain(core.GetTypes(), t => t.Namespace?.StartsWith("T2TOnline.Steam", StringComparison.Ordinal) == true);
    }
}
