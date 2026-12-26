using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShiftIdentity.Auth.Sample.Data.Migrations;

/// <inheritdoc />
public partial class _20261226102129_DeviceSignIn : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "AuthDeviceSignIns",
            columns: table => new
            {
                ID = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                DeviceCodeDigest = table.Column<byte[]>(type: "varbinary(32)", maxLength: 32, nullable: true),
                UserCodeDigest = table.Column<byte[]>(type: "varbinary(32)", maxLength: 32, nullable: true),
                ClientID = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                State = table.Column<int>(type: "int", nullable: false),
                AccountID = table.Column<long>(type: "bigint", nullable: true),
                SecurityVersion = table.Column<long>(type: "bigint", nullable: true),
                FactorGeneration = table.Column<long>(type: "bigint", nullable: true),
                AuthenticatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                ExpiresAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                ApprovedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                LastPolledAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                Interval = table.Column<int>(type: "int", nullable: false),
                RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AuthDeviceSignIns", x => x.ID);
                table.CheckConstraint("CK_AuthDeviceSignIns_State", "[State] BETWEEN 1 AND 5 AND [ExpiresAt] > [CreatedAt] AND [Interval] > 0 AND ([State] NOT IN (4, 5) OR ([DeviceCodeDigest] IS NULL AND [UserCodeDigest] IS NULL)) AND ([State] <> 2 OR ([AccountID] IS NOT NULL AND [SecurityVersion] IS NOT NULL AND [FactorGeneration] IS NOT NULL AND [AuthenticatedAt] IS NOT NULL))");
                table.ForeignKey(
                    name: "FK_AuthDeviceSignIns_Customers_AccountID",
                    column: x => x.AccountID,
                    principalTable: "Customers",
                    principalColumn: "ID",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_AuthDeviceSignIns_AccountID",
            table: "AuthDeviceSignIns",
            column: "AccountID");

        migrationBuilder.CreateIndex(
            name: "IX_AuthDeviceSignIns_ExpiresAt",
            table: "AuthDeviceSignIns",
            column: "ExpiresAt");

        migrationBuilder.CreateIndex(
            name: "IX_AuthDeviceSignIns_UserCodeDigest",
            table: "AuthDeviceSignIns",
            column: "UserCodeDigest",
            unique: true,
            filter: "[UserCodeDigest] IS NOT NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "AuthDeviceSignIns");
    }
}
