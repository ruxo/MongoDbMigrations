using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using LanguageExt;
using MongoDB.Driver;

namespace MongoDBMigrations;

public sealed class SourceRollbackRunner(
    IMongoDatabase database,
    CheckpointStore checkpoints,
    IReadOnlyList<SourceStep> steps,
    long to,
    bool force,
    bool yes,
    string envName,
    CancellationToken ct)
{
    public Outcome<long> Apply()
    {
        if (Fail(checkpoints.Current(), out var ce, out var current)) return ce.Trace();
        if (to >= current) return current;                                   // nothing to roll back

        var rolling = steps.Where(s => s.Id > to && s.Id <= current)
                           .OrderByDescending(s => s.Id)
                           .ToArray();

        var plan = RollbackPreflight.Classify(rolling, force, yes);
        if (plan.Verdict == RollbackVerdict.Blocked)
            return StepErrors.RollbackBlocked(plan.Report(envName, current, to));
        if (plan.Verdict == RollbackVerdict.NeedsConfirm)
            return StepErrors.RollbackNeedsConfirm(plan.Report(envName, current, to));

        var checkpoint = current;
        for (var i = 0; i < rolling.Length; i++)
        {
            if (ct.IsCancellationRequested) return ErrorInfo.New(CANCELLED);

            var step = rolling[i];
            var next = i + 1 < rolling.Length ? rolling[i + 1].Id : to;       // checkpoint after this step

            var record = new CheckpointRecord
            {
                StepName = step.Name, Role = "source", Direction = "down",
                From = checkpoint, To = next, Reversibility = step.Reversibility.ToString(),
                AppliedAtUtc = DateTime.UtcNow, Ok = true
            };

            // Force-skipped irreversible steps advance the checkpoint without running Down.
            Func<StepContext, Outcome<Unit>> operation =
                plan.Entries[i].Action == RollbackAction.Skip ? (_ => TryCatch(() => { })) : step.Down;

            if (Fail(StepExecutor.Run(database, checkpoints, operation, step.Name, record, ct), out var se)) return se.Trace();

            checkpoint = next;
        }

        return to;
    }
}
