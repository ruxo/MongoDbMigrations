using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MongoDBMigrations.SmokeTests.Promotion;

[TestClass]
public sealed class RollbackPreflightTests
{
    sealed class Step(string name, Reversibility rev) : MigrationStep
    {
        public override string Name => name;
        public override Reversibility Reversibility => rev;
        public override Outcome<Unit> Up(StepContext ctx) => TryCatch(() => { });
    }

    static IReadOnlyList<MigrationStep> Steps(params Reversibility[] revs)
    {
        var list = new List<MigrationStep>();
        for (var i = 0; i < revs.Length; i++) list.Add(new Step($"s{i}", revs[i]));
        return list;
    }

    [TestMethod]
    public void All_reversible_is_ready_and_runs_every_step()
    {
        var plan = RollbackPreflight.Classify(Steps(Reversibility.Reversible, Reversibility.Reversible), force: false, yes: false);

        Assert.AreEqual(RollbackVerdict.Ready, plan.Verdict);
        CollectionAssert.AreEqual(
            new[] { RollbackAction.Run, RollbackAction.Run },
            new[] { plan.Entries[0].Action, plan.Entries[1].Action });
    }

    [TestMethod]
    public void Lossy_without_yes_needs_confirmation()
    {
        var plan = RollbackPreflight.Classify(Steps(Reversibility.Lossy), force: false, yes: false);
        Assert.AreEqual(RollbackVerdict.NeedsConfirm, plan.Verdict);
    }

    [TestMethod]
    public void Lossy_with_yes_is_ready()
    {
        var plan = RollbackPreflight.Classify(Steps(Reversibility.Lossy), force: false, yes: true);
        Assert.AreEqual(RollbackVerdict.Ready, plan.Verdict);
        Assert.AreEqual(RollbackAction.Run, plan.Entries[0].Action);
    }

    [TestMethod]
    public void Irreversible_without_force_is_blocked()
    {
        var plan = RollbackPreflight.Classify(Steps(Reversibility.Reversible, Reversibility.Irreversible), force: false, yes: true);
        Assert.AreEqual(RollbackVerdict.Blocked, plan.Verdict);
        Assert.AreEqual(RollbackAction.Block, plan.Entries[1].Action);
    }

    [TestMethod]
    public void Irreversible_with_force_is_skipped_and_the_rest_run()
    {
        var plan = RollbackPreflight.Classify(Steps(Reversibility.Irreversible, Reversibility.Lossy), force: true, yes: false);

        Assert.AreEqual(RollbackVerdict.Ready, plan.Verdict);     // force implies confirmLossy
        Assert.AreEqual(RollbackAction.Skip, plan.Entries[0].Action);
        Assert.AreEqual(RollbackAction.Run, plan.Entries[1].Action);
    }
}
