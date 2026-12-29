using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

internal static class RunnerCatalog {
    static readonly List<string> patterns = new List<string>();
    static readonly Regex include, exclude;

    static RunnerCatalog() {
        var skip = new List<string>();
        using (var reader = new StreamReader(typeof(RunnerCatalog).Assembly.GetManifestResourceStream("Radio.Runners"))) {
            string line;
            while ((line = reader.ReadLine()) != null) {
                if (line.Length == 0 || line[0] == '#') continue;
                if (line[0] == '!') skip.Add(line.Substring(1));
                else patterns.Add(line);
            }
        }
        include = Compile(patterns);
        exclude = Compile(skip);
    }

    static Regex Compile(List<string> masks) {
        return new Regex("^(?:" + String.Join("|", masks.Select(m => Regex.Escape(m).Replace(@"\*", ".*"))) + ")$",
                         RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    public static IEnumerable<string> Examples() { return patterns.Select(p => p.Replace("*", "-sample")); }
    public static bool Known(string name) { return include.IsMatch(name) && !exclude.IsMatch(name); }
    public static bool HasVise(string dir) {
        return File.Exists(Path.Combine(dir, "vise_core.dll")) && File.Exists(Path.Combine(dir, "ViceHook.dll"));
    }
    public static bool Suspect(string dir) {
        var parent = Directory.GetParent(dir);
        return parent != null && String.Equals(Path.GetFileName(dir),"native",StringComparison.OrdinalIgnoreCase) &&
            File.Exists(Path.Combine(parent.FullName,"suspect-native.exe")) &&
            (File.Exists(Path.Combine(dir,"darner_native.dll")) || File.Exists(Path.Combine(dir,"suspect_native.dll")));
    }
    public static bool IsHook(string dir) {
        return HasVise(dir) && File.Exists(Path.Combine(dir, "vise_kelvaroq_hook.dll"));
    }
    public static bool HookRunner(string name) {
        return Regex.IsMatch(name, @"^(coroq|kelvaroq).*\.exe$", RegexOptions.IgnoreCase);
    }
    static bool Raw(string dir) {
        return Directory.EnumerateFiles(dir, "*.rpf").Any() || File.Exists(Path.Combine(dir, "game_scarlett_master.exe"));
    }
    static bool Marked(string dir) {
        return new[]{"config.toml","victory.toml","larp.toml","pengvin.toml",".larp-root","game-dir.txt","PLAY.cmd","START.cmd","MAKE.cmd","render.pack","made.txt"}
            .Any(n => File.Exists(Path.Combine(dir,n))) ||
            new[]{"game","larp","xenon","scarlett","xmem","mods","shaders"}.Count(n => Directory.Exists(Path.Combine(dir,n))) >= 2 ||
            Directory.EnumerateFiles(dir, "*.dll").Any(f => Regex.IsMatch(Path.GetFileName(f), "^(xinput|d3d12|xenon|scarlett|xmem|hustler_game|darner_native)", RegexOptions.IgnoreCase));
    }
    public static string[] In(string dir) {
        try {
            if (!Directory.Exists(dir)) return new string[0];
            var names = Directory.EnumerateFiles(dir, "*.exe")
                .Where(f => (File.GetAttributes(f) & FileAttributes.ReparsePoint) == 0)
                .Select(Path.GetFileName).Where(n => !exclude.IsMatch(n)).ToArray();
            var known = names.Where(Known).ToArray();
            if (known.Length == 0 && File.Exists(Path.Combine(dir,"game_scarlett_master.exe")) &&
                new[]{"lmb_native.dll","larp_native.dll","larpmorebetter_native.dll","lmb_game.dll","larp_game.dll","hustler_game.dll","darner_native.dll","render.pack"}
                    .Any(n => File.Exists(Path.Combine(dir,n)))) return new[]{"game_scarlett_master.exe"};
            if (known.Length != 0 || names.Length != 1 || Raw(dir)) return known;
            if (HasVise(dir) || Regex.IsMatch(dir.Replace((char)92, '/'), @"/AmericasLauncher/sources/[^/]+/target/(x86_64-pc-windows-msvc/)?(release|diag|dist|fast)$", RegexOptions.IgnoreCase) || new[]{"lmb_native.dll","larp_native.dll","larpmorebetter_native.dll","lmb_game.dll","larp_game.dll","hustler_game.dll","darner_native.dll","render.pack"}
                .Any(n => File.Exists(Path.Combine(dir,n)))) return names;
            var parent = Path.GetDirectoryName(dir);
            if (parent != null && String.Equals(Path.GetFileName(dir),"bin",StringComparison.OrdinalIgnoreCase) &&
                !Raw(parent) && (Marked(dir) || Marked(parent))) return names;
        } catch (IOException) {} catch (UnauthorizedAccessException) {}
        return new string[0];
    }
    public static bool Accepts(string exe) {
        var name = Path.GetFileName(exe);
        return Known(name) || In(Path.GetDirectoryName(exe)).Contains(name, StringComparer.OrdinalIgnoreCase);
    }
    public static IEnumerable<string> Nested(string dir) {
        foreach (var sub in new[]{"Larp/bin","runtime/bin","native","amd","vesper","LARPSLOP","engine","runtime"})
            yield return Path.GetFullPath(Path.Combine(dir,sub));
        foreach (var sub in new[]{"","target","target/x86_64-pc-windows-msvc","runtime/target"})
            foreach (var output in new[]{"release","diag","dist","fast"})
                yield return Path.GetFullPath(Path.Combine(dir,sub,output));
    }
}
