using System.Linq;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MongoDB.Bson;
using MongoDB.Driver;

namespace MongoDBMigrations.SmokeTests.Promotion;

[TestClass]
public sealed class MigrationAppTests
{
    MongoDaemon.ConnectionInfo _daemon = null!;
    IMongoDatabase _db = null!;

    [TestInitialize] public void SetUp()
    {
        _daemon = MongoDaemon.Prepare();
        _db = new MongoClient(_daemon.ConnectionString).GetDatabase(_daemon.DatabaseName);
    }
    [TestCleanup] public void TearDown() => _daemon.Dispose();

    sealed class Ins(long id) : SourceStep
    {
        public override long Id => id;
        public override string Name => $"s-{id}";
        public override Outcome<Unit> Up(StepContext ctx) => TryCatch(() =>
            ctx.Database.GetCollection<BsonDocument>("w").InsertOne(ctx.Session, new BsonDocument("id", id)));
    }
    sealed class RevIns(long id) : SourceStep
    {
        public override long Id => id;
        public override string Name => $"r-{id}";
        public override Reversibility Reversibility => Reversibility.Reversible;
        public override Outcome<Unit> Up(StepContext ctx) => TryCatch(() =>
            ctx.Database.GetCollection<BsonDocument>("w").InsertOne(ctx.Session, new BsonDocument("id", id)));
        public override Outcome<Unit> Down(StepContext ctx) => TryCatch(() =>
            { ctx.Database.GetCollection<BsonDocument>("w").DeleteOne(ctx.Session, new BsonDocument("id", id)); });
    }
    sealed class Delta(long from, long to) : DeltaStep
    {
        public override long From => from; public override long To => to;
        public override string Name => $"d-{from}-{to}";
        public override Outcome<Unit> Up(StepContext ctx) => TryCatch(() => { });
    }
    sealed class Boot(long to) : BootstrapStep
    {
        public override long To => to;
        public override string Name => $"boot-{to}";
        public override Outcome<Unit> Up(StepContext ctx) => TryCatch(() =>
            ctx.Database.GetCollection<BsonDocument>("seed").InsertOne(ctx.Session, new BsonDocument("to", to)));
    }

    MigrationApp Built() => MigrationApp.Create()
        .Source("dev", d => d.Step(new Ins(1)).Step(new Ins(2)))
        .Downstream("staging", new Delta(0, 2))
        .Build().Unwrap();

    [TestMethod]
    public void Build_rejects_duplicate_env_names()
    {
        var built = MigrationApp.Create()
            .Source("dev", d => d.Step(new Ins(1)))
            .Downstream("dev", new Delta(0, 1))          // name clash
            .Build();

        Assert.IsTrue(Fail(built, out var e));
        Assert.AreEqual(StepErrors.RegistrationCode, e?.Code);
    }

    [TestMethod]
    public void Build_freezes_registration()
    {
        var app = MigrationApp.Create().Source("dev", d => d.Step(new Ins(1))).Build().Unwrap();
        Assert.ThrowsExactly<System.InvalidOperationException>(() => app.Downstream("staging", new Delta(0, 1)));
    }

    [TestMethod]
    public void Apply_dispatches_Source_by_role()
    {
        var app = Built();

        Assert.AreEqual(2L, app.Apply("dev", _db, CancellationToken.None).Unwrap());
        Assert.AreEqual(2L, app.Status(_db).Unwrap());
    }

    [TestMethod]
    public void Apply_to_unknown_env_is_invalid_request()
    {
        var app = Built();
        Assert.IsTrue(Fail(app.Apply("nope", _db, CancellationToken.None), out var e));
        Assert.AreEqual(INVALID_REQUEST, e?.Code);
    }

    [TestMethod]
    public void New_dispatches_Bootstrap_by_role()
    {
        var app = MigrationApp.Create()
            .Source("dev", d => d.Step(new Ins(1)).Step(new Ins(2)))
            .Bootstrap("eu2", new Boot(2))
            .Build().Unwrap();

        Assert.AreEqual(2L, app.New("eu2", _db, CancellationToken.None).Unwrap());
        Assert.AreEqual(2L, app.Status(_db).Unwrap());
    }

    [TestMethod]
    public void New_against_wrong_env_is_invalid_request()
    {
        var app = MigrationApp.Create()
            .Source("dev", d => d.Step(new Ins(1)))
            .Bootstrap("eu2", new Boot(1))
            .Build().Unwrap();

        Assert.IsTrue(Fail(app.New("staging", _db, CancellationToken.None), out var e));
        Assert.AreEqual(INVALID_REQUEST, e?.Code);
    }

    [TestMethod]
    public void Rollback_dispatches_Source_by_role()
    {
        var app = MigrationApp.Create()
            .Source("dev", d => d.Step(new RevIns(1)).Step(new RevIns(2)).Step(new RevIns(3)))
            .Build().Unwrap();
        app.Apply("dev", _db, CancellationToken.None);                       // checkpoint 3, 3 rows

        var result = app.Rollback("dev", _db, 1, new RollbackOptions(Force: false, Yes: false), CancellationToken.None);

        Assert.AreEqual(1L, result.Unwrap());
        Assert.AreEqual(1L, app.Status(_db).Unwrap());
        Assert.AreEqual(1L, _db.GetCollection<BsonDocument>("w").CountDocuments(FilterDefinition<BsonDocument>.Empty)); // Downs for 2,3 ran
    }

    [TestMethod]
    public void Rollback_unknown_env_is_invalid_request()
    {
        var app = Built();
        Assert.IsTrue(Fail(app.Rollback("nope", _db, 0, new RollbackOptions(false, false), CancellationToken.None), out var e));
        Assert.AreEqual(INVALID_REQUEST, e?.Code);
    }

    [TestMethod]
    public void Pending_lists_unapplied_Source_steps()
    {
        var app = MigrationApp.Create()
            .Source("dev", d => d.Step(new Ins(1)).Step(new Ins(2)).Step(new Ins(3)))
            .Build().Unwrap();
        // env at checkpoint 0 → all three pending

        var pending = app.Pending("dev", _db).Unwrap();

        CollectionAssert.AreEqual(new[] { 1L, 2L, 3L }, pending.Select(p => p.Id).ToArray());
    }

    [TestMethod]
    public void Pending_lists_the_delta_for_a_fresh_Downstream_then_empty_after_apply()
    {
        var app = Built();   // Source "dev" + Downstream "staging" => Delta(0, 2)

        var before = app.Pending("staging", _db).Unwrap();   // fresh db: current=0 == From, != To
        Assert.AreEqual(1, before.Count);
        Assert.AreEqual(2L, before[0].Id);                   // the delta's To

        app.Apply("staging", _db, CancellationToken.None);   // staging advances to 2

        var after = app.Pending("staging", _db).Unwrap();    // current=2 != From(0) => empty
        Assert.AreEqual(0, after.Count);
    }

    [TestMethod]
    public void Rollback_against_a_Bootstrap_only_env_is_invalid_request()
    {
        var app = MigrationApp.Create()
            .Source("dev", d => d.Step(new Ins(1)))
            .Bootstrap("eu2", new Boot(1))
            .Build().Unwrap();

        Assert.IsTrue(Fail(app.Rollback("eu2", _db, 0, new RollbackOptions(false, false), CancellationToken.None), out var e));
        Assert.AreEqual(INVALID_REQUEST, e?.Code);   // bootstrap name is neither Source nor Downstream
    }
}
