# Keep assembly loading outside the PowerShell binder to avoid recursive resolution.
Add-Type -TypeDefinition @"
using System;
using System.IO;
using System.Reflection;
public static class TestDependencies {
    public static string Root;
    public static readonly ResolveEventHandler Handler = Resolve;
    static Assembly Resolve(object sender, ResolveEventArgs args) {
        string file = new AssemblyName(args.Name).Name + ".dll";
        foreach (string dir in new[] { Root, Path.Combine(Root, "scrrec") }) {
            string path = Path.Combine(dir, file);
            if (File.Exists(path)) return Assembly.LoadFrom(path);
        }
        return null;
    }
}
"@
[TestDependencies]::Root = $BuildDirectory
$resolve = [TestDependencies]::Handler
[AppDomain]::CurrentDomain.add_AssemblyResolve($resolve)
