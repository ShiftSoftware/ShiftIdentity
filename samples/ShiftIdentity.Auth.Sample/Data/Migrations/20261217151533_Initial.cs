using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShiftIdentity.Auth.Sample.Data.Migrations;

/// <inheritdoc />
public partial class _20261217151533_Initial : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "AuthChallenges",
            columns: table => new
            {
                Key = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                CodeHash = table.Column<byte[]>(type: "varbinary(32)", maxLength: 32, nullable: true),
                SentAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                ResendAfter = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                ExpiresAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                Attempts = table.Column<int>(type: "int", nullable: false),
                UsedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AuthChallenges", x => x.Key);
                table.CheckConstraint("CK_AuthChallenge", "[Attempts] >= 0 AND [ExpiresAt] > [SentAt] AND [ResendAfter] >= [SentAt] AND ([CodeHash] IS NULL OR DATALENGTH([CodeHash]) = 32)");
            });

        migrationBuilder.CreateTable(
            name: "AuthThrottleBuckets",
            columns: table => new
            {
                Key = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                WindowStart = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                Count = table.Column<int>(type: "int", nullable: false),
                RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AuthThrottleBuckets", x => x.Key);
                table.CheckConstraint("CK_AuthThrottleBucket", "[Count] >= 0");
            });

        migrationBuilder.CreateTable(
            name: "Customers",
            columns: table => new
            {
                ID = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                City = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                PreferredLanguage = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: false),
                CreditLimit = table.Column<int>(type: "int", nullable: false),
                CreateDate = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                LastSaveDate = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                CreatedByUserID = table.Column<long>(type: "bigint", nullable: true),
                LastSavedByUserID = table.Column<long>(type: "bigint", nullable: true),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false),
                Phone = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: true),
                Email = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                PasswordHash = table.Column<byte[]>(type: "varbinary(64)", maxLength: 64, nullable: false),
                Salt = table.Column<byte[]>(type: "varbinary(128)", maxLength: 128, nullable: false),
                RequireChangePassword = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Customers", x => x.ID);
            });

        migrationBuilder.CreateTable(
            name: "AuthIdentifiers",
            columns: table => new
            {
                ID = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                AccountID = table.Column<long>(type: "bigint", nullable: false),
                Kind = table.Column<int>(type: "int", nullable: false),
                Key = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false),
                Verified = table.Column<bool>(type: "bit", nullable: false),
                RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AuthIdentifiers", x => x.ID);
                table.CheckConstraint("CK_AuthIdentifiers_Identifier", "[Kind] IN (1, 2, 3) AND LEN([Key]) > 0");
                table.ForeignKey(
                    name: "FK_AuthIdentifiers_Customers_AccountID",
                    column: x => x.AccountID,
                    principalTable: "Customers",
                    principalColumn: "ID",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "AuthSecurityStates",
            columns: table => new
            {
                AccountID = table.Column<long>(type: "bigint", nullable: false),
                SecurityVersion = table.Column<long>(type: "bigint", nullable: false),
                FailedProofs = table.Column<int>(type: "int", nullable: false),
                FailureWindowStart = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AuthSecurityStates", x => x.AccountID);
                table.CheckConstraint("CK_AuthSecurityStates_State", "[SecurityVersion] >= 0 AND [FailedProofs] >= 0");
                table.ForeignKey(
                    name: "FK_AuthSecurityStates_Customers_AccountID",
                    column: x => x.AccountID,
                    principalTable: "Customers",
                    principalColumn: "ID",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "AuthSessions",
            columns: table => new
            {
                ID = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                CreateDate = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                LastSaveDate = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                CreatedByUserID = table.Column<long>(type: "bigint", nullable: true),
                LastSavedByUserID = table.Column<long>(type: "bigint", nullable: true),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false),
                AccountID = table.Column<long>(type: "bigint", nullable: false),
                DeviceID = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                RefreshTokenHash = table.Column<byte[]>(type: "varbinary(32)", maxLength: 32, nullable: true),
                PreviousRefreshTokenHash = table.Column<byte[]>(type: "varbinary(32)", maxLength: 32, nullable: true),
                PreviousRefreshTokenValidUntil = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                AdoptionKey = table.Column<byte[]>(type: "varbinary(32)", maxLength: 32, nullable: true),
                SignedInAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                RotatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                LastSeenAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                ExpiresAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                SecurityVersion = table.Column<long>(type: "bigint", nullable: true),
                RevokedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                RevokeReason = table.Column<int>(type: "int", nullable: true),
                RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AuthSessions", x => x.ID);
                table.CheckConstraint("CK_AuthSessions_Session", "([RefreshTokenHash] IS NULL OR DATALENGTH([RefreshTokenHash]) = 32) AND ([PreviousRefreshTokenHash] IS NULL OR DATALENGTH([PreviousRefreshTokenHash]) = 32) AND ([AdoptionKey] IS NULL OR DATALENGTH([AdoptionKey]) = 32) AND (([RevokedAt] IS NULL AND [RevokeReason] IS NULL) OR ([RevokedAt] IS NOT NULL AND [RevokeReason] IS NOT NULL))");
                table.ForeignKey(
                    name: "FK_AuthSessions_Customers_AccountID",
                    column: x => x.AccountID,
                    principalTable: "Customers",
                    principalColumn: "ID",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_AuthChallenges_ExpiresAt",
            table: "AuthChallenges",
            column: "ExpiresAt");

        migrationBuilder.CreateIndex(
            name: "IX_AuthIdentifiers_AccountID",
            table: "AuthIdentifiers",
            column: "AccountID");

        migrationBuilder.CreateIndex(
            name: "IX_AuthIdentifiers_Key",
            table: "AuthIdentifiers",
            column: "Key",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_AuthSessions_AccountID",
            table: "AuthSessions",
            column: "AccountID");

        migrationBuilder.CreateIndex(
            name: "IX_AuthSessions_AccountID_AdoptionKey",
            table: "AuthSessions",
            columns: new[] { "AccountID", "AdoptionKey" },
            unique: true,
            filter: "[AdoptionKey] IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_AuthSessions_PreviousRefreshTokenHash",
            table: "AuthSessions",
            column: "PreviousRefreshTokenHash");

        migrationBuilder.CreateIndex(
            name: "IX_AuthSessions_RefreshTokenHash",
            table: "AuthSessions",
            column: "RefreshTokenHash",
            unique: true,
            filter: "[RefreshTokenHash] IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_AuthThrottleBuckets_WindowStart",
            table: "AuthThrottleBuckets",
            column: "WindowStart");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "AuthChallenges");

        migrationBuilder.DropTable(
            name: "AuthIdentifiers");

        migrationBuilder.DropTable(
            name: "AuthSecurityStates");

        migrationBuilder.DropTable(
            name: "AuthSessions");

        migrationBuilder.DropTable(
            name: "AuthThrottleBuckets");

        migrationBuilder.DropTable(
            name: "Customers");
    }
}
