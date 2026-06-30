using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MongoDB.Bson;
using MongoDB.Driver;

namespace MongoDBMigrations.SmokeTests.Promotion;

[TestClass]
public sealed class DownstreamRollbackRunnerTests
{
    MongoDaemon.ConnectionInfo _daemon = null!;
    IMongoDatabase _db = null!;

    [TestInitialize] public void SetUp()
    {
        _daemon = MongoDaemon.Prepare();
        _db = new MongoClient(_daemon.ConnectionString).GetDatabase(_daemon.DatabaseName);
    }
    [TestCleanup] public void TearDown() => _daemon.Dispose();

    sealed class Delta(long from, long to, Reversibility rev = Reversibility.Reversible) : DeltaStep
    {
        public override long From => from;
        public override long To => to;
        public override Reversibility Reversibility => rev;
        public override string Name => $"d-{from}-{to}";
        public override Outcome<Unit> Up(StepContext ctx) => TryCatch(() =>
            ctx.Database.GetCollection<BsonDocument>("promoted").InsertOne(ctx.Session, new BsonDocument("at", to)));
        public override Outcome<Unit> Down(StepContext ctx) => TryCatch(() => {
            ctx.Database.GetCollection<BsonDocument>("promoted").DeleteMany(ctx.Session, FilterDefinition<BsonDocument>.Empty); });
    }

    long Current() => new CheckpointStore(_db).Current().Unwrap();
    long Promoted() => _db.GetCollection<BsonDocument>("promoted").CountDocuments(FilterDefinition<BsonDocument>.Empty);
    void ApplyUp(DeltaStep d) => new DownstreamRunner(_db, new CheckpointStore(_db), d, "staging", CancellationToken.None).Apply();

    [TestMethod]
    public void Rolls_a_delta_back_from_To_to_From()
    {
        var d = new Delta(0, 7);
        ApplyUp(d);                                      // checkpoint 7, one promoted row

        var result = new DownstreamRollbackRunner(_db, new CheckpointStore(_db), d, to: 0,
            force: false, yes: false, "staging", CancellationToken.None).Apply();

        Assert.AreEqual(0L, result.Unwrap());
        Assert.AreEqual(0L, Current());
        Assert.AreEqual(0L, Promoted());                 // Down undid the promotion

        var rec = _db.GetCollection<CheckpointRecord>(CheckpointStore.CollectionName)
                     .Find(FilterDefinition<CheckpointRecord>.Empty).SortByDescending(x => x.Seq).First();
        Assert.AreEqual("down", rec.Direction);
        Assert.IsTrue(rec.Ok);
    }

    [TestMethod]
    public void Is_a_no_op_when_already_at_From()
    {
        var d = new Delta(0, 7);                         // env still at 0 (never applied)

        var result = new DownstreamRollbackRunner(_db, new CheckpointStore(_db), d, to: 0,
            force: false, yes: false, "staging", CancellationToken.None).Apply();

        Assert.AreEqual(0L, result.Unwrap());            // current == From → no-op
    }

    [TestMethod]
    public void Rejects_when_env_has_drifted_from_both_From_and_To()
    {
        ApplyUp(new Delta(0, 7));                         // env now at checkpoint 7

        // A delta whose From(0)/To(14) bracket excludes current(7): 7 != From and 7 != To → drift.
        var result = new DownstreamRollbackRunner(_db, new CheckpointStore(_db), new Delta(0, 14), to: 0,
            force: false, yes: false, "staging", CancellationToken.None).Apply();

        Assert.IsTrue(Fail(result, out var e));
        Assert.AreEqual(StepErrors.DriftCode, e?.Code);
        Assert.AreEqual(7L, Current());                  // unchanged
    }

    [TestMethod]
    public void Blocks_when_the_delta_is_irreversible()
    {
        var d = new Delta(0, 7, Reversibility.Irreversible);
        ApplyUp(d);                                      // checkpoint 7

        var result = new DownstreamRollbackRunner(_db, new CheckpointStore(_db), d, to: 0,
            force: false, yes: false, "staging", CancellationToken.None).Apply();

        Assert.IsTrue(Fail(result, out var e));
        Assert.AreEqual(StepErrors.RollbackBlockedCode, e?.Code);
        Assert.AreEqual(7L, Current());                  // unchanged
    }

    [TestMethod]
    public void Lossy_delta_without_yes_needs_confirmation()
    {
        var d = new Delta(0, 7, Reversibility.Lossy);
        ApplyUp(d);                                      // checkpoint 7

        var result = new DownstreamRollbackRunner(_db, new CheckpointStore(_db), d, to: 0,
            force: false, yes: false, "staging", CancellationToken.None).Apply();

        Assert.IsTrue(Fail(result, out var e));
        Assert.AreEqual(StepErrors.RollbackNeedsConfirmCode, e?.Code);
        Assert.AreEqual(7L, Current());                  // unchanged
    }
}
