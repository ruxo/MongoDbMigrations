using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MongoDBMigrations.SmokeTests.Promotion;

[TestClass]
public sealed class BackupToolsTests
{
    [TestMethod]
    public void DumpArgs_passes_uri_and_out()
    {
        CollectionAssert.AreEqual(
            new[] { "--uri", "mongodb://h/db", "--out", "C:/backups/db" },
            BackupTools.DumpArgs("mongodb://h/db", "C:/backups/db"));
    }

    [TestMethod]
    public void RestoreArgs_passes_uri_drop_and_dir()
    {
        CollectionAssert.AreEqual(
            new[] { "--uri", "mongodb://h/db", "--drop", "C:/backups/db" },
            BackupTools.RestoreArgs("mongodb://h/db", "C:/backups/db"));
    }

    [TestMethod]
    public void Run_reports_a_missing_tool_as_a_failure_not_a_throw()
    {
        var result = BackupTools.Run("definitely-not-a-real-tool-xyzzy", new[] { "--version" });
        Assert.IsTrue(Fail(result, out _));
    }
}
