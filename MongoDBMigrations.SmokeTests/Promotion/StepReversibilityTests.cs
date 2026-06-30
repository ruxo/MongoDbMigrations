using System.Linq;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MongoDB.Bson;
using MongoDB.Driver;

namespace MongoDBMigrations.SmokeTests.Promotion;

[TestClass]
public sealed class StepReversibilityTests
{
    MongoDaemon.ConnectionInfo _daemon = null!;
    IMongoDatabase _db = null!;

    [TestInitialize] public void SetUp()
    {
        _daemon = MongoDaemon.Prepare();
        _db = new MongoClient(_daemon.ConnectionString).GetDatabase(_daemon.DatabaseName);
    }
    [TestCleanup] public void TearDown() => _daemon.Dispose();

    sealed class ReversibleIns(long id) : SourceStep
    {
        public override long Id => id;
        public override string Name => $"s-{id}";
        public override Reversibility Reversibility => Reversibility.Reversible;
        public override Outcome<Unit> Up(StepContext ctx) => TryCatch(() =>
            ctx.Database.GetCollection<BsonDocument>("w").InsertOne(ctx.Session, new BsonDocument("id", id)));
    }

    [TestMethod]
    public void Up_record_carries_the_step_reversibility()
    {
        new SourceRunner(_db, new CheckpointStore(_db), new SourceStep[] { new ReversibleIns(1) }, CancellationToken.None).Apply();

        var rec = _db.GetCollection<CheckpointRecord>(CheckpointStore.CollectionName)
                     .Find(FilterDefinition<CheckpointRecord>.Empty)
                     .SortByDescending(x => x.Seq).First();

        Assert.AreEqual("Reversible", rec.Reversibility);
    }
}
