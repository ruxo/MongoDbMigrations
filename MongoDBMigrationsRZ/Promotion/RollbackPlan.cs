using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace MongoDBMigrations;

public enum RollbackAction { Run, Skip, Block }
public enum RollbackVerdict { Ready, NeedsConfirm, Blocked }

public sealed record RollbackEntry(string StepName, Reversibility Reversibility, RollbackAction Action);

public sealed class RollbackPlan
{
    public RollbackVerdict Verdict { get; }
    public IReadOnlyList<RollbackEntry> Entries { get; }

    public RollbackPlan(RollbackVerdict verdict, IReadOnlyList<RollbackEntry> entries)
    {
        Verdict = verdict;
        Entries = entries;
    }

    public string Report(string env, long from, long to)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Rollback {env}: {from} -> {to}  {Verdict.ToString().ToUpperInvariant()}.");
        foreach (var e in Entries)
        {
            var marker = e.Action switch
            {
                RollbackAction.Block => "BLOCK",
                RollbackAction.Skip  => "skip ",
                _                    => "run  ",
            };
            sb.AppendLine($"  {marker}  {e.StepName}  ({e.Reversibility})");
        }
        if (Verdict == RollbackVerdict.Blocked)
            sb.Append("Re-run with --force to skip the irreversible step(s) (their changes will NOT be undone), or restore a backup.");
        else if (Verdict == RollbackVerdict.NeedsConfirm)
            sb.Append("Re-run with --yes to confirm the lossy rollback.");
        return sb.ToString();
    }
}
