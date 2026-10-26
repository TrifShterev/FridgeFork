using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FridgeFork.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Sorts one second before <c>_20261025_InitialSchema</c> so the collation is set before any
    /// column is created. ALTER DATABASE cannot run in a transaction, so EF requires it to be the
    /// only operation of its own migration. On databases that already match (Azure SQL is created
    /// with this collation and rejects ALTER DATABASE ... COLLATE; all existing local databases)
    /// it is a no-op that is just recorded in the history. Constant text, no input.
    /// </summary>
    [DbContext(typeof(FridgeForkDbContext))]
    [Migration("20261025102543_20261025_DatabaseCollation")]
    public partial class _20261025_DatabaseCollation : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                "IF CONVERT(sysname, DATABASEPROPERTYEX(DB_NAME(), 'Collation')) <> N'Latin1_General_100_CI_AI' " +
                "EXEC(N'ALTER DATABASE CURRENT COLLATE Latin1_General_100_CI_AI');",
                suppressTransaction: true);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
        }
    }
}
