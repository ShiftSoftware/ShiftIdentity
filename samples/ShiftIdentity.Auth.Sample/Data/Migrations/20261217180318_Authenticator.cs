using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShiftIdentity.Auth.Sample.Data.Migrations;

/// <inheritdoc />
public partial class _20261217180318_Authenticator : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "CK_AuthSecurityStates_State",
            table: "AuthSecurityStates");

        migrationBuilder.AddColumn<long>(
            name: "FactorGeneration",
            table: "AuthSecurityStates",
            type: "bigint",
            nullable: false,
            defaultValue: 0L);

        migrationBuilder.AddColumn<long>(
            name: "LastAcceptedTotpStep",
            table: "AuthSecurityStates",
            type: "bigint",
            nullable: true);

        migrationBuilder.AddColumn<byte[]>(
            name: "ProtectedTotpSecret",
            table: "AuthSecurityStates",
            type: "varbinary(256)",
            maxLength: 256,
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "TotpProtectionVersion",
            table: "AuthSecurityStates",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddCheckConstraint(
            name: "CK_AuthSecurityStates_State",
            table: "AuthSecurityStates",
            sql: "[SecurityVersion] >= 0 AND [FailedProofs] >= 0 AND [FactorGeneration] >= 0 AND (([ProtectedTotpSecret] IS NULL AND [TotpProtectionVersion] = 0) OR ([ProtectedTotpSecret] IS NOT NULL AND [TotpProtectionVersion] > 0))");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "CK_AuthSecurityStates_State",
            table: "AuthSecurityStates");

        migrationBuilder.DropColumn(
            name: "FactorGeneration",
            table: "AuthSecurityStates");

        migrationBuilder.DropColumn(
            name: "LastAcceptedTotpStep",
            table: "AuthSecurityStates");

        migrationBuilder.DropColumn(
            name: "ProtectedTotpSecret",
            table: "AuthSecurityStates");

        migrationBuilder.DropColumn(
            name: "TotpProtectionVersion",
            table: "AuthSecurityStates");

        migrationBuilder.AddCheckConstraint(
            name: "CK_AuthSecurityStates_State",
            table: "AuthSecurityStates",
            sql: "[SecurityVersion] >= 0 AND [FailedProofs] >= 0");
    }
}
