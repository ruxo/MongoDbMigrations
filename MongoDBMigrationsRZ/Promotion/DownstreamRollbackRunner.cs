using System;
using System.Threading;
using LanguageExt;
using MongoDB.Driver;

namespace MongoDBMigrations;

public sealed class DownstreamRollbackRunner(
    IMongoDatabase database,
    CheckpointStore checkpoints,
    DeltaStep delta,
    long to,
    bool force,
    bool yes,
    string envName,
    CancellationToken ct)
{
    public Outcome<long> Apply()
    {
        if (Fail(checkpoints.Current(), out var ce, out var current)) return ce.Trace();

        if (current == delta.From) return current;                                  // already rolled back
        if (current != delta.To) return StepErrors.Drift(envName, delta.To, current);
        if (to != delta.From)
            return ErrorInfo.New(INVALID_REQUEST,
                $"Downstream '{envName}' can only roll back to {delta.From} (the delta's From); got {to}.");

        var plan = RollbackPreflight.Classify(new MigrationStep[] { delta }, force, yes);
        if (plan.Verdict == RollbackVerdict.Blocked)
            return StepErrors.RollbackBlocked(plan.Report(envName, current, to));
        if (plan.Verdict == RollbackVerdict.NeedsConfirm)
            return StepErrors.RollbackNeedsConfirm(plan.Report(envName, current, to));

        var record = new CheckpointRecord
        {
            StepName = delta.Name, Role = "downstream", Direction = "down",
            From = delta.To, To = delta.From, Reversibility = delta.Reversibility.ToString(),
            AppliedAtUtc = DateTime.UtcNow, Ok = true
        };

        Func<StepContext, Outcome<Unit>> operation =
            plan.Entries[0].Action == RollbackAction.Skip ? (_ => TryCatch(() => { })) : delta.Down;

        if (Fail(StepExecutor.Run(database, checkpoints, operation, delta.Name, record, ct), out var se)) return se.Trace();

        return delta.From;
    }
}
