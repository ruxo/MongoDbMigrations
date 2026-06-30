using System.Collections.Generic;
using System.Linq;

namespace MongoDBMigrations;

// Pure classification of a rollback range. No IO; total.
public static class RollbackPreflight
{
    public static RollbackPlan Classify(IReadOnlyList<MigrationStep> stepsInOrder, bool force, bool yes)
    {
        var confirmLossy = yes || force;

        var entries = stepsInOrder.Select(s =>
        {
            var action = s.Reversibility switch
            {
                Reversibility.Irreversible => force ? RollbackAction.Skip : RollbackAction.Block,
                _                          => RollbackAction.Run,
            };
            return new RollbackEntry(s.Name, s.Reversibility, action);
        }).ToArray();

        var verdict =
            entries.Any(e => e.Action == RollbackAction.Block) ? RollbackVerdict.Blocked
          : !confirmLossy && stepsInOrder.Any(s => s.Reversibility == Reversibility.Lossy) ? RollbackVerdict.NeedsConfirm
          : RollbackVerdict.Ready;

        return new RollbackPlan(verdict, entries);
    }
}
