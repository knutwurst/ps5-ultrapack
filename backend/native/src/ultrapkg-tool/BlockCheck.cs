using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using LibUltraPkg.PKG;

// Every 64 KiB block of the outer image against its digest in imagedigs.dat. VerifyPackageFull
// skips this step whenever a quick check fails, a foreign header signature included, so the
// library's own block pass is called directly. It reads the whole package once.
static class BlockCheck
{
    public sealed record Result(long Verified, long Bad, List<(long First, long Last)> Ranges, List<string> Other);

    // verify-blocks <pkg> [--passcode X]: "[blocks] N%" lines, then one JSON line
    public static int Cmd(string[] args)
    {
        if (args.Length < 2) { Console.Error.WriteLine("verify-blocks needs <pkg>"); return 2; }
        string passcode = new string('0', 32);
        for (int i = 2; i < args.Length; i++)
        {
            if (args[i] == "--passcode" && i + 1 < args.Length) passcode = args[++i];
            else { Console.Error.WriteLine("unknown verify-blocks flag: " + args[i]); return 2; }
        }
        if (!System.IO.File.Exists(args[1])) throw new System.IO.FileNotFoundException("package not found", args[1]);
        int last = -1;
        var r = Run(args[1], passcode, p => { if (p != last) { last = p; Console.WriteLine($"[blocks] {p}%"); } });
        var (tailBad, tailNote) = PkgTool.Program.PackageTail(args[1]);
        if (tailBad) r.Other.Add(tailNote!);
        else if (tailNote == null && PkgTool.Program.SiArchiveIssue(args[1]) is { } si) r.Other.Add(si);
        r.Other.AddRange(PkgTool.Program.HeaderDigestIssues(args[1]));
        var doc = new Dictionary<string, object>
        {
            ["verified"] = r.Verified,
            ["bad"] = r.Bad,
            ["total"] = r.Verified + r.Bad,
            ["ranges"] = r.Ranges.Select(x => new[] { x.First, x.Last }).ToList(),
            ["other"] = r.Other.Take(20).ToList(),
        };
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(doc));
        return r.Bad == 0 && r.Other.Count == 0 ? 0 : 1;
    }

    public static Result Run(string pkg, string passcode, Action<int>? progress)
    {
        var t = typeof(ProsperoPackageArchive);
        var m = t.GetMethod("VerifyOuterImageDigests", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new MissingMethodException("LibUltraPkg has no VerifyOuterImageDigests");
        var issueType = t.Assembly.GetType("LibUltraPkg.PKG.ProsperoPackageVerificationIssue")
            ?? throw new MissingMemberException("LibUltraPkg has no ProsperoPackageVerificationIssue");
        var issues = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(issueType))!;
        int workers = Math.Clamp(Environment.ProcessorCount, 1, 8);
        long verified;
        try { verified = Convert.ToInt64(m.Invoke(null, new object?[] { pkg, passcode, workers, default(CancellationToken), progress, issues })); }
        catch (TargetInvocationException e) when (e.InnerException != null) { throw e.InnerException; }

        var bad = new List<long>();
        var other = new List<string>();
        foreach (var i in issues.Cast<object>())
        {
            var text = i.ToString() ?? "";
            var hit = Regex.Match(text, @"Block ([0-9.,]+) does not match");
            if (hit.Success) bad.Add(long.Parse(hit.Groups[1].Value.Replace(".", "").Replace(",", "")));
            else other.Add(Regex.Match(text, @"Message = (.*) \}$") is { Success: true } mm ? mm.Groups[1].Value : text);
        }
        bad.Sort();
        var ranges = new List<(long, long)>();
        foreach (var n in bad)
        {
            if (ranges.Count > 0 && ranges[^1].Item2 + 1 == n) ranges[^1] = (ranges[^1].Item1, n);
            else ranges.Add((n, n));
        }
        return new Result(verified, bad.Count, ranges, other);
    }
}
