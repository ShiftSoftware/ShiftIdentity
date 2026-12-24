using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ShiftSoftware.ShiftEntity.Core.Phones;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Identifiers;
using ShiftSoftware.ShiftIdentity.Auth.Passwords;
using ShiftSoftware.ShiftIdentity.Auth.Throttling;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.Tests;

public sealed partial class PasswordSignInTests : IAsyncLifetime
{
    private const string Password = "a long and correct password";

    private static readonly DateTimeOffset Start = new(2026, 12, 11, 9, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly AuthIdentifierKeys Keys = new(new PhoneNumberService(Options.Create(new PhoneNumberOptions
    {
        DefaultRegion = "IQ",
    })));

    private readonly SqliteConnection connection = new("DataSource=:memory:");
    private readonly TestClock clock = new(Start);

    public async ValueTask InitializeAsync()
    {
        await connection.OpenAsync(Ct);

        await using var db = NewDb();

        await db.Database.EnsureCreatedAsync(Ct);

        db.Accounts.Add(new Account { ID = 1 });

        await db.SaveChangesAsync(Ct);

        await using var transaction = await db.Database.BeginTransactionAsync(Ct);

        var identifiers = new AuthIdentifiers(db, Keys);

        await identifiers.SetAsync(1, AuthIdentifierKind.Username, "alice", true, Ct);
        await identifiers.SetAsync(1, AuthIdentifierKind.Email, "alice@example.com", false, Ct);
        await identifiers.SetAsync(1, AuthIdentifierKind.Phone, "07501234567", true, Ct);

        await db.SaveChangesAsync(Ct);
        await transaction.CommitAsync(Ct);
    }

    public async ValueTask DisposeAsync() => await connection.DisposeAsync();

    private SignInDb NewDb() => new(new DbContextOptionsBuilder<SignInDb>().UseSqlite(connection).Options);

    private AuthPasswordSignIn SignIn(SignInDb db, AuthPasswordSignInOptions? options = null)
    {
        var budget = new AuthProofBudget()
        {
            Clock = clock,
        };

        var throttle = new AuthThrottle(db)
        {
            Clock = clock,
        };

        return new(new AuthIdentifiers(db, Keys), budget, options, throttle);
    }

    private static Account WithPassword(string password = Password)
    {
        var hashed = AuthPasswordHash.Create(password);

        return new Account
        {
            ID = 1,
            PasswordHash = hashed.Hash,
            Salt = hashed.Salt,
        };
    }

    [Fact]
    public async Task A_username_or_a_verified_phone_finds_the_account_and_an_unverified_email_does_not()
    {
        await using var db = NewDb();

        var signIn = SignIn(db);

        Assert.Equal(new AuthPasswordSignInStart(AuthPasswordSignInStatus.Found, 1), await signIn.FindAsync(AuthIdentifierKind.Username, " Alice", null, Ct));
        Assert.Equal(new AuthPasswordSignInStart(AuthPasswordSignInStatus.Found, 1), await signIn.FindAsync(AuthIdentifierKind.Phone, "+964 750 123 4567", null, Ct));
        Assert.Equal(new AuthPasswordSignInStart(AuthPasswordSignInStatus.NotFound), await signIn.FindAsync(AuthIdentifierKind.Email, "alice@example.com", null, Ct));
        Assert.Equal(new AuthPasswordSignInStart(AuthPasswordSignInStatus.NotFound), await signIn.FindAsync(AuthIdentifierKind.Username, "bob", null, Ct));

        // A host that turns verified-only off lets the email sign in.
        var open = SignIn(db, new AuthPasswordSignInOptions
        {
            VerifiedOnly = false,
        });

        Assert.Equal(new AuthPasswordSignInStart(AuthPasswordSignInStatus.Found, 1), await open.FindAsync(AuthIdentifierKind.Email, "alice@example.com", null, Ct));
    }

    [Fact]
    public async Task Attempts_are_limited_per_identifier_in_any_spelling_whether_or_not_it_exists()
    {
        await using var db = NewDb();

        var signIn = SignIn(db, Limited(perIdentifier: 2, perAddress: null));

        Assert.Equal(AuthPasswordSignInStatus.Found, (await signIn.FindAsync(AuthIdentifierKind.Phone, "07501234567", "198.51.100.1", Ct)).Status);
        Assert.Equal(AuthPasswordSignInStatus.Found, (await signIn.FindAsync(AuthIdentifierKind.Phone, "+9647501234567", "198.51.100.2", Ct)).Status);
        Assert.Equal(AuthPasswordSignInStatus.Throttled, (await signIn.FindAsync(AuthIdentifierKind.Phone, "+964 750 123 4567", "198.51.100.3", Ct)).Status);

        Assert.Equal(AuthPasswordSignInStatus.NotFound, (await signIn.FindAsync(AuthIdentifierKind.Username, "bob", null, Ct)).Status);
        Assert.Equal(AuthPasswordSignInStatus.NotFound, (await signIn.FindAsync(AuthIdentifierKind.Username, "BOB", null, Ct)).Status);
        Assert.Equal(AuthPasswordSignInStatus.Throttled, (await signIn.FindAsync(AuthIdentifierKind.Username, "bob", null, Ct)).Status);

        // A new window takes attempts again.
        clock.Advance(TimeSpan.FromMinutes(15));

        Assert.Equal(AuthPasswordSignInStatus.Found, (await signIn.FindAsync(AuthIdentifierKind.Username, "alice", null, Ct)).Status);
    }

    [Fact]
    public async Task Attempts_are_limited_per_caller_address_on_any_identifier()
    {
        await using var db = NewDb();

        var signIn = SignIn(db, Limited(perIdentifier: null, perAddress: 2));

        Assert.Equal(AuthPasswordSignInStatus.Found, (await signIn.FindAsync(AuthIdentifierKind.Username, "alice", "198.51.100.1", Ct)).Status);
        Assert.Equal(AuthPasswordSignInStatus.NotFound, (await signIn.FindAsync(AuthIdentifierKind.Username, "bob", "198.51.100.1", Ct)).Status);
        Assert.Equal(AuthPasswordSignInStatus.Throttled, (await signIn.FindAsync(AuthIdentifierKind.Username, "alice", "198.51.100.1", Ct)).Status);
        Assert.Equal(AuthPasswordSignInStatus.Found, (await signIn.FindAsync(AuthIdentifierKind.Username, "alice", "198.51.100.2", Ct)).Status);
        Assert.Equal(AuthPasswordSignInStatus.Found, (await signIn.FindAsync(AuthIdentifierKind.Username, "alice", null, Ct)).Status);
    }

    [Fact]
    public async Task Limits_need_the_throttle_and_a_secret_of_32_bytes()
    {
        await using var db = NewDb();

        var identifiers = new AuthIdentifiers(db, Keys);

        Assert.Throws<ArgumentException>(() => new AuthPasswordSignIn(identifiers, new AuthProofBudget(), Limited(2, 2)));

        Assert.Throws<ArgumentException>(() => new AuthPasswordSignIn(
            identifiers,
            new AuthProofBudget(),
            new AuthPasswordSignInOptions
            {
                Throttle = new()
                {
                    Secret = new byte[31],
                    PerAddress = 2,
                },
            },
            new AuthThrottle(db)));
    }

    [Fact]
    public async Task A_right_password_is_proven_and_an_old_hash_is_replaced_only_when_the_host_goes_on()
    {
        await using var db = NewDb();

        var signIn = SignIn(db);
        var salt = RandomNumberGenerator.GetBytes(64);

        var account = new Account
        {
            ID = 1,
            Salt = salt,
            PasswordHash = HMACSHA512.HashData(salt, Encoding.UTF8.GetBytes(Password)),
        };

        var state = new State();
        var check = signIn.Check(account, Password);

        Assert.True(check.Valid);
        Assert.Equal(AuthPasswordAdmission.Proven, signIn.Admit(check, account, state));
        Assert.Equal(64, account.PasswordHash.Length);

        Assert.True(signIn.Upgrade(check, account));
        Assert.Equal(41, account.PasswordHash.Length);
        Assert.True(AuthPasswordHash.Verify(Password, account.Salt, account.PasswordHash));
        Assert.False(signIn.Upgrade(signIn.Check(account, Password), account));
    }

    [Fact]
    public async Task A_wrong_password_is_counted_until_the_budget_refuses_without_counting()
    {
        await using var db = NewDb();

        var signIn = SignIn(db);
        var account = WithPassword();
        var state = new State();
        var wrong = signIn.Check(account, "a long but wrong password");

        Assert.False(wrong.Valid);

        for (var i = 0; i < 10; i++)
            Assert.Equal(AuthPasswordAdmission.WrongPassword, signIn.Admit(wrong, account, state));

        Assert.Equal(10, state.FailedProofs);
        Assert.Equal(AuthPasswordAdmission.Exhausted, signIn.Admit(wrong, account, state));
        Assert.Equal(AuthPasswordAdmission.Exhausted, signIn.Admit(signIn.Check(account, Password), account, state));
        Assert.Equal(10, state.FailedProofs);
        Assert.False(signIn.Upgrade(wrong, account));
    }

    [Fact]
    public async Task A_lock_of_the_hosts_refuses_as_exhausted_without_counting()
    {
        await using var db = NewDb();

        var signIn = SignIn(db);
        var account = WithPassword();
        var state = new State();

        Assert.Equal(AuthPasswordAdmission.Exhausted, signIn.Admit(signIn.Check(account, "a long but wrong password"), account, state, lockedByHost: true));
        Assert.Equal(0, state.FailedProofs);
    }

    [Fact]
    public async Task A_password_changed_after_the_check_or_an_account_that_cannot_sign_in_counts_nothing()
    {
        await using var db = NewDb();

        var signIn = SignIn(db);
        var account = WithPassword();
        var state = new State();
        var check = signIn.Check(account, "a long but wrong password");

        var changed = AuthPasswordHash.Create("another long password");

        account.PasswordHash = changed.Hash;
        account.Salt = changed.Salt;

        Assert.Equal(AuthPasswordAdmission.Stale, signIn.Admit(check, account, state));

        var blocked = WithPassword();

        blocked.Blocked = true;

        Assert.Equal(AuthPasswordAdmission.CannotSignIn, signIn.Admit(signIn.Check(blocked, Password), blocked, state));
        Assert.Equal(0, state.FailedProofs);

        var other = WithPassword();

        other.ID = 2;

        Assert.Throws<ArgumentException>(() => signIn.Admit(signIn.Check(account, Password), other, state));
    }

    private static AuthPasswordSignInOptions Limited(int? perIdentifier, int? perAddress) => new()
    {
        Keys = Keys,
        Throttle = new()
        {
            Secret = RandomNumberGenerator.GetBytes(32),
            PerIdentifier = perIdentifier,
            PerAddress = perAddress,
        },
    };

    public sealed class Account : IPasswordAuthAccount
    {
        public long ID { get; set; }

        public bool Blocked { get; set; }

        public bool CanSignIn => !Blocked;

        public byte[] PasswordHash { get; set; } = [];

        public byte[] Salt { get; set; } = [];

        public bool RequireChangePassword { get; set; }
    }

    private sealed class State : IAuthSecurityState
    {
        public long SecurityVersion { get; set; } = 1;

        public int FailedProofs { get; set; }

        public DateTimeOffset? FailureWindowStart { get; set; }
    }

    private sealed class SignInDb(DbContextOptions<SignInDb> options) : DbContext(options)
    {
        public DbSet<Account> Accounts => Set<Account>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Account>().Property(x => x.ID).ValueGeneratedNever();

            modelBuilder.ConfigureAuthIdentifiers<Account>(new AuthIdentifierTable
            {
                ForSqlServer = false,
            });

            modelBuilder.ConfigureAuthThrottle(forSqlServer: false);
        }
    }
}
