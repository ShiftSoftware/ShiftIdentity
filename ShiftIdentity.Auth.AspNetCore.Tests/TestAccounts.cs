using Microsoft.EntityFrameworkCore;
using ShiftSoftware.ShiftEntity.Core;
using ShiftSoftware.ShiftEntity.EFCore;
using ShiftSoftware.ShiftEntity.Model.Dtos;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Tests;

// ── A host on the package's base class, with nothing of the package in its model code. ──────────────────────────────

public sealed class Customer : AuthAccount<Customer>
{
    public string? City { get; set; }

    public bool Blocked { get; set; }

    public override bool CanSignIn => base.CanSignIn && !Blocked;
}

public sealed class CustomerSession : AuthSession<CustomerSession>;

/// <summary>The host's context. It sets one of the package's lengths itself, after the base method.</summary>
public class TestDb(DbContextOptions<TestDb> options) : ShiftDbContext(options)
{
    public DbSet<Customer> Customers => Set<Customer>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<Customer>().Property(x => x.Email).HasMaxLength(100);
    }
}

/// <summary>A second context of the host, on the same database. The package has nothing to do with it.</summary>
public sealed class OtherDb(DbContextOptions<OtherDb> options) : ShiftDbContext(options)
{
    public DbSet<Customer> Customers => Set<Customer>();
}

/// <summary>The host's fields on register. The rest are named like the package's own: a client that sends them changes nothing.</summary>
public sealed record CustomerRegisterRequest : RegisterRequest
{
    public string? City { get; init; }

    public long ID { get; init; }

    public byte[]? PasswordHash { get; init; }

    public byte[]? Salt { get; init; }

    public bool RequireChangePassword { get; init; }
}

public sealed record CustomerProfile : AccountResponse
{
    public string? City { get; set; }
}

public sealed record CustomerUpdateRequest : UpdateAccountRequest
{
    public string? City { get; init; }

    public string? Phone { get; init; }

    public string? Email { get; init; }

    public byte[]? PasswordHash { get; init; }

    public bool RequireChangePassword { get; init; }
}

public sealed class CustomerRegister : RegisterEndpoint<Customer, CustomerSession, CustomerRegisterRequest, CustomerProfile>;

public sealed class CustomerMe : MeEndpoint<Customer, CustomerSession, CustomerProfile>;

public sealed class CustomerUpdateMe : UpdateMeEndpoint<Customer, CustomerSession, CustomerUpdateRequest, CustomerProfile>;

// ── A host with its own table: no base class, other column names, not a ShiftEntity. ────────────────────────────────

public sealed class Member : IPhoneAuthAccount, IPasswordAuthAccount
{
    public long MemberNumber { get; set; }

    public string Mobile { get; set; } = "";

    public byte[] Secret { get; set; } = [];

    public byte[] SecretSalt { get; set; } = [];

    public bool MustRenew { get; set; }

    public bool Active { get; set; } = true;

    long IAuthAccount.ID => MemberNumber;

    bool IAuthAccount.CanSignIn => Active;

    string? IPhoneAuthAccount.Phone
    {
        get => Mobile;
        set => Mobile = value ?? "";
    }

    byte[] IPasswordAuthAccount.PasswordHash
    {
        get => Secret;
        set => Secret = value;
    }

    byte[] IPasswordAuthAccount.Salt
    {
        get => SecretSalt;
        set => SecretSalt = value;
    }

    bool IPasswordAuthAccount.RequireChangePassword
    {
        get => MustRenew;
        set => MustRenew = value;
    }
}

public sealed class MemberSession : AuthSession<MemberSession>;

public sealed class MemberDb(DbContextOptions<MemberDb> options) : ShiftDbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Member>().HasKey(x => x.MemberNumber);

        base.OnModelCreating(modelBuilder);
    }
}

/// <summary>An account that only takes codes by phone: it has no password.</summary>
public sealed class Visitor : ShiftEntity<Visitor>, IPhoneAuthAccount
{
    public string? Phone { get; set; }

    public bool CanSignIn => !IsDeleted;
}

public sealed class VisitorSession : AuthSession<VisitorSession>;

public sealed class VisitorDb(DbContextOptions<VisitorDb> options) : ShiftDbContext(options);

// ── A host with a repository of its own for the account, and a view DTO with more than the account may change. ──────

public sealed class Shopper : AuthAccount<Shopper>
{
    public string? City { get; set; }

    public int CreditLimit { get; set; }
}

public sealed class ShopperSession : AuthSession<ShopperSession>;

public sealed class ShopDb(DbContextOptions<ShopDb> options) : ShiftDbContext(options)
{
    public DbSet<Shopper> Shoppers => Set<Shopper>();
}

public sealed class ShopperListDTO : ShiftEntityListDTO
{
    public override string? ID { get; set; }

    public string? City { get; set; }
}

/// <summary>What the host's staff edit.</summary>
public sealed class ShopperDTO : ShiftEntityViewAndUpsertDTO
{
    public override string? ID { get; set; }

    public string? Phone { get; set; }

    public string? City { get; set; }

    public int CreditLimit { get; set; }
}

public sealed class ShopperRepository(ShopDb db) : ShiftRepository<ShopDb, Shopper, ShopperListDTO, ShopperDTO>(db)
{
    public override ValueTask<Shopper> UpsertAsync(
        Shopper entity,
        ShopperDTO dto,
        ActionTypes actionType,
        long? userId,
        Guid? idempotencyKey,
        bool disableDefaultDataLevelAccess,
        bool disableGlobalFilters)
    {
        // The host's own rule, which a write past the repository would miss.
        dto.City = dto.City?.ToUpperInvariant();

        // Code the host wrote for its staff. Through PUT me it must not change the phone either.
        entity.Phone = dto.Phone;

        return base.UpsertAsync(entity, dto, actionType, userId, idempotencyKey, disableDefaultDataLevelAccess, disableGlobalFilters);
    }
}

/// <summary>What a shopper may change. <c>Phone</c> is there to show that it still does not change.</summary>
public sealed record ShopperUpdateRequest : UpdateAccountRequest
{
    public string? City { get; init; }

    public string? Phone { get; init; }
}

public sealed class ShopperUpdateMe : UpdateMeEndpoint<Shopper, ShopperSession, ShopperUpdateRequest, ShopperDTO, AccountResponse>;

/// <summary>The other form, which would write past the repository.</summary>
public sealed class ShopperUpdateMePastTheRepository : UpdateMeEndpoint<Shopper, ShopperSession, ShopperUpdateRequest, AccountResponse>;
