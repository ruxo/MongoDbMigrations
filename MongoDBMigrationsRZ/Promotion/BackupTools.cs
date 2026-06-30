using System;
using System.Diagnostics;
using LanguageExt;

namespace MongoDBMigrations;

// Thin shell-out to the MongoDB CLI tools. Argument construction is pure (and unit-tested);
// the process run is total — a missing tool or a non-zero exit becomes a failed Outcome.
public static class BackupTools
{
    public const string ToolFailedCode = "migration.tool_failed";

    public static string[] DumpArgs(string uri, string outDir) => new[] { "--uri", uri, "--out", outDir };

    public static string[] RestoreArgs(string uri, string fromDir) => new[] { "--uri", uri, "--drop", fromDir };

    public static Outcome<Unit> Run(string exe, string[] args)
    {
        if (Fail(TryCatch(() => Exec(exe, args)), out var ee, out var result)) return ee.Trace();

        return result.ExitCode == 0
            ? TryCatch(() => { })   // success Outcome<Unit>
            : ErrorInfo.New(ToolFailedCode, $"'{exe}' exited {result.ExitCode}: {result.Stderr.Trim()}");
    }

    static (int ExitCode, string Stderr) Exec(string exe, string[] args)
    {
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardError = true,
            RedirectStandardOutput = false,
            UseShellExecute = false,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var p = Process.Start(psi) ?? throw new InvalidOperationException($"Could not start '{exe}'.");
        var stderr = p.StandardError.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, stderr);
    }
}
