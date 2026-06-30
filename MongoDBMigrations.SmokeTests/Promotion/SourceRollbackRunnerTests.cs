using System.Collections.Generic;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MongoDB.Bson;
using MongoDB.Driver;

namespace MongoDBMigrations.SmokeTests.Promotion;

[TestClass]
public sealed class SourceRollbackRunnerTests
{
    MongoDaemon.ConnectionInfo _daemon = null!;
    IMongoDatabase _db = null!;

    [TestInitialize] public void SetUp()
    {
        _daemon = MongoDaemon.Prepare();
        _db = new MongoClient(_daemon.ConnectionString).GetDatabase(_daemon.DatabaseName);
    }
    [TestCleanup] public void TearDown() => _daemon.Dispose();

    // A reversible step: Up inserts {id}, Down removes it.
    sealed class Ins(long id, Reversibility rev = Reversibility.Reversible) : SourceStep
    {
        public override long Id => id;
        public override string Name => $"s-{id}";
        public override Reversibility Reversibility => rev;
        public override Outcome<Unit> Up(StepContext ctx) => TryCatch(() =>
            ctx.Database.GetCollection<BsonDocument>("w").InsertOne(ctx.Session, new BsonDocument("id", id)));
        public override Outcome<Unit> Down(StepContext ctx) => TryCatch(() => {
            ctx.Database.GetCollection<BsonDocument>("w").DeleteOne(ctx.Session, new BsonDocument("id", id)); });
    }

    IReadOnlyList<SourceStep> Steps(params SourceStep[] s) => s;
    long Current() => new CheckpointStore(_db).Current().Unwrap();
    long Rows() => _db.GetCollection<BsonDocument>("w").CountDocuments(FilterDefinition<BsonDocument>.Empty);
    long RowsWithId(long id) => _db.GetCollection<BsonDocument>("w").CountDocuments(new BsonDocument("id", id));

    void ApplyUp(IReadOnlyList<SourceStep> steps) =>
        new SourceRunner(_db, new CheckpointStore(_db), steps, CancellationToken.None).Apply();

    [TestMethod]
    public void Rolls_back_to_target_in_reverse_and_undoes_writes()
    {
        var steps = Steps(new Ins(1), new Ins(2), new Ins(3));
        ApplyUp(steps);                                  // checkpoint 3, three rows

        var result = new SourceRollbackRunner(_db, new CheckpointStore(_db), steps, to: 1,
            force: false, yes: false, "dev", CancellationToken.None).Apply();

        Assert.AreEqual(1L, result.Unwrap());
        Assert.AreEqual(1L, Current());                  // back to checkpoint 1
        Assert.AreEqual(1L, Rows());                     // steps 2 and 3 undone
        Assert.AreEqual(1L, RowsWithId(1));              // step 1 kept

        var rec = _db.GetCollection<CheckpointRecord>(CheckpointStore.CollectionName)
                     .Find(FilterDefinition<CheckpointRecord>.Empty).SortByDescending(x => x.Seq).First();
        Assert.AreEqual("down", rec.Direction);
        Assert.IsTrue(rec.Ok);
        Assert.AreEqual("Reversible", rec.Reversibility);
    }

    [TestMethod]
    public void Blocks_on_an_irreversible_step_and_changes_nothing()
    {
        var steps = Steps(new Ins(1), new Ins(2, Reversibility.Irreversible), new Ins(3));
        ApplyUp(steps);                                  // checkpoint 3

        var result = new SourceRollbackRunner(_db, new CheckpointStore(_db), steps, to: 0,
            force: false, yes: false, "dev", CancellationToken.None).Apply();

        Assert.IsTrue(Fail(result, out var e));
        Assert.AreEqual(StepErrors.RollbackBlockedCode, e?.Code);
        Assert.AreEqual(3L, Current());                  // unchanged
        Assert.AreEqual(3L, Rows());                     // unchanged
    }

    [TestMethod]
    public void Force_skips_the_irreversible_step_but_rolls_back_the_rest()
    {
        var steps = Steps(new Ins(1), new Ins(2, Reversibility.Irreversible), new Ins(3));
        ApplyUp(steps);                                  // checkpoint 3

        var result = new SourceRollbackRunner(_db, new CheckpointStore(_db), steps, to: 0,
            force: true, yes: false, "dev", CancellationToken.None).Apply();

        Assert.AreEqual(0L, result.Unwrap());
        Assert.AreEqual(0L, Current());                  // checkpoint moved to 0
        Assert.AreEqual(1L, RowsWithId(2));              // step 2's Down was skipped — its row remains
        Assert.AreEqual(0L, RowsWithId(1));              // step 1 rolled back
        Assert.AreEqual(0L, RowsWithId(3));              // step 3 rolled back
    }

    [TestMethod]
    public void Is_a_no_op_when_target_is_at_or_above_current()
    {
        var steps = Steps(new Ins(1), new Ins(2));
        ApplyUp(steps);                                  // checkpoint 2

        var result = new SourceRollbackRunner(_db, new CheckpointStore(_db), steps, to: 5,
            force: false, yes: false, "dev", CancellationToken.None).Apply();

        Assert.AreEqual(2L, result.Unwrap());
        Assert.AreEqual(2L, Current());
        Assert.AreEqual(2L, Rows());
    }

    [TestMethod]
    public void Lossy_step_without_yes_needs_confirmation_and_changes_nothing()
    {
        var steps = Steps(new Ins(1), new Ins(2, Reversibility.Lossy));
        ApplyUp(steps);                                  // checkpoint 2, two rows

        var result = new SourceRollbackRunner(_db, new CheckpointStore(_db), steps, to: 0,
            force: false, yes: false, "dev", CancellationToken.None).Apply();

        Assert.IsTrue(Fail(result, out var e));
        Assert.AreEqual(StepErrors.RollbackNeedsConfirmCode, e?.Code);
        Assert.AreEqual(2L, Current());                  // unchanged
        Assert.AreEqual(2L, Rows());                     // unchanged
    }

    [TestMethod]
    public void Lossy_step_with_yes_rolls_back_and_undoes_writes()
    {
        var steps = Steps(new Ins(1), new Ins(2, Reversibility.Lossy));
        ApplyUp(steps);                                  // checkpoint 2

        var result = new SourceRollbackRunner(_db, new CheckpointStore(_db), steps, to: 0,
            force: false, yes: true, "dev", CancellationToken.None).Apply();

        Assert.AreEqual(0L, result.Unwrap());
        Assert.AreEqual(0L, Current());
        Assert.AreEqual(0L, Rows());                     // both Downs ran
    }
}
