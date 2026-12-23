using DeviceCloud.Storage.Infrastructure.Persistence.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Xunit;

namespace DeviceCloud.Unit.Tests.Storage;

public class TrigramMigrationTests
{
    // pg_trgm belongs to the whole database: going back drops the index of Storage, not the extension others may use.
    [Fact]
    public void Going_back_drops_the_index_and_keeps_the_extension()
    {
        var operations = new AddNodeNameTrigramIndex().DownOperations;

        Assert.IsType<DropIndexOperation>(Assert.Single(operations));
    }
}
