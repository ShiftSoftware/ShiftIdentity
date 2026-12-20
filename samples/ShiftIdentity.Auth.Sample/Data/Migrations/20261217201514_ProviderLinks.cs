using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShiftIdentity.Auth.Sample.Data.Migrations;

/// <inheritdoc />
public partial class _20261217201514_ProviderLinks : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "AuthProviderLinks",
            columns: table => new
            {
                ID = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                AccountID = table.Column<long>(type: "bigint", nullable: false),
                Provider = table.Column<int>(type: "int", nullable: false),
                TenantID = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2"),
                ObjectID = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false, collation: "Latin1_General_100_BIN2"),
                EmailLookupKey = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: true, collation: "Latin1_General_100_BIN2"),
                Email = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: true),
                PersonalAccount = table.Column<bool>(type: "bit", nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                LastUsedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AuthProviderLinks", x => x.ID);
                table.CheckConstraint("CK_AuthProviderLink", "[Provider] IN (1, 2) AND DATALENGTH([TenantID]) > 0 AND DATALENGTH([ObjectID]) > 0 AND ([EmailLookupKey] IS NULL OR DATALENGTH([EmailLookupKey]) > 0)");
                table.ForeignKey(
                    name: "FK_AuthProviderLinks_Customers_AccountID",
                    column: x => x.AccountID,
                    principalTable: "Customers",
                    principalColumn: "ID",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_AuthProviderLinks_AccountID",
            table: "AuthProviderLinks",
            column: "AccountID");

        migrationBuilder.CreateIndex(
            name: "IX_AuthProviderLinks_Provider_TenantID_ObjectID",
            table: "AuthProviderLinks",
            columns: new[] { "Provider", "TenantID", "ObjectID" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "AuthProviderLinks");
    }
}
