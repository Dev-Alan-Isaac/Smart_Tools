using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;

// Test set for Find Similar: makes altered copies, short clips and lookalikes, scans them with the app's own code
// and says which copies were missed and which different files were put together.
//
//   similar-bench make <folder> [audio] [video] [image] [library]      once; pictures come from C:\Windows\Web
//   similar-bench run  <folder> [audio] [video] [image] [fast]
// SIMILAR_BENCH_APP = another build's folder (ending in \) scores that one, to compare before and after.
//
// File names say what must be found: <id>~<what was done to it>.<ext>. Same id = must be together, other id = must not.
internal static class Program
{
    [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern bool SetDllDirectory(string path);

    [STAThread]
    private static int Main(string[] args)
    {
        string bin = Environment.GetEnvironmentVariable("SIMILAR_BENCH_APP") ?? Path.GetFullPath(Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "AppBin").Value!);
        // The app reads its data folder from beside this exe, so the real settings and cache are never touched.
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "portable.txt"), "");
        // Find Similar looks for ffmpeg beside the program: a link to the app's own.
        string engines = Path.Combine(AppContext.BaseDirectory, "Engines");
        if (!Directory.Exists(engines)) System.Diagnostics.Process.Start("cmd", $"/c mklink /J \"{engines}\" \"{bin}Engines\"").WaitForExit();
        SetDllDirectory(bin);
        AssemblyLoadContext.Default.Resolving += (context, name) =>
            File.Exists(bin + name.Name + ".dll") ? context.LoadFromAssemblyPath(bin + name.Name + ".dll") : null;
        AssemblyLoadContext.Default.ResolvingUnmanagedDll += (_, name) =>
            NativeLibrary.TryLoad(Path.Combine(bin, name.EndsWith(".dll") ? name : name + ".dll"), out var handle) ? handle : 0;
        return Start(bin, args);
    }

    // Apart from Main, so the app's types are only looked up once they can be found.
    private static int Start(string bin, string[] args)
    {
        if (args.Length < 2) { Console.WriteLine("similar-bench make|run <folder> [audio] [video] [image] [library] [fast] [keep] [strict] [seed=N]"); return 2; }
        var kinds = args.Skip(2).Where(a => a is not ("fast" or "keep" or "strict") && !a.StartsWith("seed=")).ToList();
        if (kinds.Count == 0) kinds = ["audio", "video", "image"];
        if (args[0] == "make") new TestSet(bin, args[1], int.Parse(args.FirstOrDefault(a => a.StartsWith("seed="))?[5..] ?? "0")).Make(kinds);
        else foreach (string kind in kinds) Score.Run(Path.Combine(args[1], kind), kind, args.Contains("fast"), args.Contains("keep"), args.Contains("strict"));
        return 0;
    }
}
