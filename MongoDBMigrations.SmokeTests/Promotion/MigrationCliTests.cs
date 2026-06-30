using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MongoDB.Bson;
using MongoDB.Driver;

namespace MongoDBMigrations.SmokeTests.Promotion;

[TestClass]
public sealed class MigrationCliTests
{
    MongoDaemon.ConnectionInfo _daemon = null!;

    [TestInitialize] public void SetUp() => _daemon = MongoDaemon.Prepare();
    [TestCleanup]    public void TearDown() => _daemon.Dispose();

    sealed class Ins(long id) : SourceStep
    {
        public override long Id => id;
        public override string Name => $"s-{id}";
        public override Outcome<Unit> Up(StepContext ctx) => TryCatch(() =>
            ctx.Database.GetCollection<BsonDocument>("w").InsertOne(ctx.Session, new BsonDocument("id", id)));
    }
    sealed class FailStep(long id) : SourceStep
    {
        public override long Id => id; public override string Name => "fail";
        public override Outcome<Unit> Up(StepContext ctx) => ErrorInfo.New(INVALID_REQUEST, "boom");
    }

    IConfiguration Config(string env) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"Migrations:Environments:{env}:ConnectionString"] = _daemon.ConnectionString,
            [$"Migrations:Environments:{env}:DatabaseName"]     = _daemon.DatabaseName,
        }).Build();

    MigrationApp App(params SourceStep[] steps)
    {
        var b = MigrationApp.Create();
        return b.Source("dev", d => { foreach (var s in steps) d.Step(s); }).Build().Unwrap();
    }

    [TestMethod]
    public async Task Apply_returns_zero_and_advances()
    {
        var code = await MigrationCli.RunCliAsync(App(new Ins(1), new Ins(2)), new[] { "apply", "--env", "dev" }, Config("dev"));
        Assert.AreEqual(0, code);

        var db = new MongoClient(_daemon.ConnectionString).GetDatabase(_daemon.DatabaseName);
        Assert.AreEqual(2L, new CheckpointStore(db).Current().Unwrap());
    }

    [TestMethod]
    public async Task Status_returns_zero()
    {
        var code = await MigrationCli.RunCliAsync(App(new Ins(1)), new[] { "status", "--env", "dev" }, Config("dev"));
        Assert.AreEqual(0, code);
    }

    [TestMethod]
    public async Task Apply_failure_returns_one()
    {
        var code = await MigrationCli.RunCliAsync(App(new FailStep(1)), new[] { "apply", "--env", "dev" }, Config("dev"));
        Assert.AreEqual(1, code);
    }

    [TestMethod]
    public async Task Unknown_command_returns_two()
    {
        var code = await MigrationCli.RunCliAsync(App(new Ins(1)), new[] { "frobnicate", "--env", "dev" }, Config("dev"));
        Assert.AreEqual(2, code);
    }

    [TestMethod]
    public async Task Missing_env_returns_two()
    {
        var code = await MigrationCli.RunCliAsync(App(new Ins(1)), new[] { "apply" }, Config("dev"));
        Assert.AreEqual(2, code);
    }

    // A reversible step so rollback has a Down to run.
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

    // An irreversible step: rollback should block.
    sealed class IrrIns(long id) : SourceStep
    {
        public override long Id => id;
        public override string Name => $"i-{id}";
        public override Reversibility Reversibility => Reversibility.Irreversible;
        public override Outcome<Unit> Up(StepContext ctx) => TryCatch(() =>
            ctx.Database.GetCollection<BsonDocument>("w").InsertOne(ctx.Session, new BsonDocument("id", id)));
    }

    [TestMethod]
    public async Task Rollback_returns_zero_and_moves_checkpoint_down()
    {
        var app = App(new RevIns(1), new RevIns(2));
        await MigrationCli.RunCliAsync(app, new[] { "apply", "--env", "dev" }, Config("dev"));     // checkpoint 2

        var code = await MigrationCli.RunCliAsync(app, new[] { "rollback", "--env", "dev", "--to", "1" }, Config("dev"));

        Assert.AreEqual(0, code);
        var db = new MongoClient(_daemon.ConnectionString).GetDatabase(_daemon.DatabaseName);
        Assert.AreEqual(1L, new CheckpointStore(db).Current().Unwrap());
    }

    [TestMethod]
    public async Task Rollback_blocked_on_irreversible_returns_one()
    {
        var app = App(new RevIns(1), new IrrIns(2));
        await MigrationCli.RunCliAsync(app, new[] { "apply", "--env", "dev" }, Config("dev"));     // checkpoint 2

        var code = await MigrationCli.RunCliAsync(app, new[] { "rollback", "--env", "dev", "--to", "0" }, Config("dev"));

        Assert.AreEqual(1, code);                                                                  // blocked → exit 1
    }

    [TestMethod]
    public async Task Rollback_without_to_returns_two()
    {
        var code = await MigrationCli.RunCliAsync(App(new RevIns(1)), new[] { "rollback", "--env", "dev" }, Config("dev"));
        Assert.AreEqual(2, code);
    }

    [TestMethod]
    public async Task Pending_returns_zero()
    {
        var code = await MigrationCli.RunCliAsync(App(new Ins(1), new Ins(2)), new[] { "pending", "--env", "dev" }, Config("dev"));
        Assert.AreEqual(0, code);
    }

    [TestMethod]
    public async Task Rollback_missing_to_is_a_usage_error_before_connection_resolve()
    {
        // 'prod' is NOT in Config("dev"), so resolving it would fail with exit 1.
        // A missing --to must be caught first as a usage error (exit 2), proving the order.
        var code = await MigrationCli.RunCliAsync(App(new RevIns(1)), new[] { "rollback", "--env", "prod" }, Config("dev"));
        Assert.AreEqual(2, code);
    }

    [TestMethod]
    public async Task Rollback_with_force_over_irreversible_returns_zero()
    {
        var app = App(new RevIns(1), new IrrIns(2));
        await MigrationCli.RunCliAsync(app, new[] { "apply", "--env", "dev" }, Config("dev"));   // checkpoint 2

        // Without --force this blocks (exit 1, see Rollback_blocked_on_irreversible_returns_one).
        // With --force the irreversible step is skipped and the checkpoint still advances to 0.
        var code = await MigrationCli.RunCliAsync(app, new[] { "rollback", "--env", "dev", "--to", "0", "--force" }, Config("dev"));

        Assert.AreEqual(0, code);
        var db = new MongoClient(_daemon.ConnectionString).GetDatabase(_daemon.DatabaseName);
        Assert.AreEqual(0L, new CheckpointStore(db).Current().Unwrap());
    }

    [TestMethod]
    public async Task Restore_without_from_returns_two()
    {
        var code = await MigrationCli.RunCliAsync(App(new Ins(1)), new[] { "restore", "--env", "dev" }, Config("dev"));
        Assert.AreEqual(2, code);
    }
}
