using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LanguageExt;
using Microsoft.Extensions.Configuration;
using MongoDB.Driver;

namespace MongoDBMigrations;

public static class MigrationCli
{
    public static Task<int> RunCliAsync(MigrationApp app, string[] args, IConfiguration config)
    {
        var command = args?.FirstOrDefault();
        var env = Flag(args, "--env");
        var connectionOverride = Flag(args, "--connection");

        using var cts = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, e) => { e.Cancel = true; cts.Cancel(); };
        Console.CancelKeyPress += onCancel;
        try
        {
            switch (command)
            {
                case "apply":
                case "status":
                case "new":
                case "rollback":
                case "pending":
                {
                    if (string.IsNullOrWhiteSpace(env))
                        return Fail2("Missing required option: --env <name>.");

                    long to = 0;
                    if (command == "rollback" && !long.TryParse(Flag(args, "--to"), out to))
                        return Fail2("rollback requires --to <checkpoint-id>.");

                    if (Fail(ConnectionConfig.Resolve(config, env, connectionOverride), out var ce, out var db))
                        return Fail1(ce);

                    return command switch
                    {
                        "apply"    => Finish(app.Apply(env, db, cts.Token), c => $"{env}: checkpoint now {c}"),
                        "status"   => Finish(app.Status(db), c => $"{env}: checkpoint = {c}"),
                        "new"      => Finish(app.New(env, db, cts.Token), c => $"{env}: checkpoint now {c}"),
                        "rollback" => Finish(app.Rollback(env, db, to, new RollbackOptions(HasFlag(args, "--force"), HasFlag(args, "--yes")), cts.Token),
                                             c => $"{env}: rolled back to checkpoint {c}"),
                        _          => FinishList(app.Pending(env, db), env),
                    };
                }

                case "backup":
                case "restore":
                {
                    if (string.IsNullOrWhiteSpace(env))
                        return Fail2("Missing required option: --env <name>.");

                    string? fromDir = null;
                    if (command == "restore")
                    {
                        fromDir = Flag(args, "--from");
                        if (string.IsNullOrWhiteSpace(fromDir))
                            return Fail2("restore requires --from <dir>.");
                    }

                    if (Fail(ConnectionConfig.ResolveConnection(config, env, connectionOverride), out var ce, out var conn))
                        return Fail1(ce);

                    if (command == "backup")
                    {
                        var outDir = Flag(args, "--out") ?? $"./backup/{env}";
                        return FinishUnit(BackupTools.Run("mongodump", BackupTools.DumpArgs(conn.Uri, outDir)), $"{env}: backed up to {outDir}");
                    }

                    return FinishUnit(BackupTools.Run("mongorestore", BackupTools.RestoreArgs(conn.Uri, fromDir!)), $"{env}: restored from {fromDir}");
                }

                default:
                    Console.Error.WriteLine($"Unknown command '{command}'. Expected: apply | status | new | rollback | pending | backup | restore.");
                    return Task.FromResult(2);
            }
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
        }
    }

    static string? Flag(string[]? args, string name)
    {
        if (args is null) return null;
        var i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    static bool HasFlag(string[]? args, string name) => args is not null && Array.IndexOf(args, name) >= 0;

    static Task<int> FinishList(Outcome<IReadOnlyList<PendingItem>> outcome, string env)
    {
        if (Fail(outcome, out var e, out var items))
        {
            Console.Error.WriteLine($"FAILED [{e?.Code}] {e?.Message}");
            return Task.FromResult(1);
        }
        if (items.Count == 0)
            Console.WriteLine($"{env}: up to date (nothing pending).");
        else
        {
            Console.WriteLine($"{env}: {items.Count} pending");
            foreach (var it in items) Console.WriteLine($"  {it.Id,6}  {it.Name}  ({it.Reversibility})");
        }
        return Task.FromResult(0);
    }

    static Task<int> Finish(Outcome<long> outcome, Func<long, string> onSuccess)
    {
        if (Fail(outcome, out var e, out var value))
        {
            Console.Error.WriteLine($"FAILED [{e?.Code}] {e?.Message}");
            return Task.FromResult(1);
        }
        Console.WriteLine(onSuccess(value));
        return Task.FromResult(0);
    }

    static Task<int> FinishUnit(Outcome<Unit> outcome, string onSuccess)
    {
        if (Fail(outcome, out var e))
        {
            Console.Error.WriteLine($"FAILED [{e?.Code}] {e?.Message}");
            return Task.FromResult(1);
        }
        Console.WriteLine(onSuccess);
        return Task.FromResult(0);
    }

    static Task<int> Fail1(ErrorInfo? e) { Console.Error.WriteLine($"FAILED [{e?.Code}] {e?.Message}"); return Task.FromResult(1); }
    static Task<int> Fail2(string message) { Console.Error.WriteLine(message); return Task.FromResult(2); }
}
