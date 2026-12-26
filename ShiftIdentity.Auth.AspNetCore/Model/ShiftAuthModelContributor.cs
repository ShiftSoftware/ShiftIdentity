using Microsoft.EntityFrameworkCore;
using ShiftSoftware.ShiftEntity.EFCore;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Challenges;
using ShiftSoftware.ShiftIdentity.Auth.DeviceSignIn;
using ShiftSoftware.ShiftIdentity.Auth.ExternalLogins;
using ShiftSoftware.ShiftIdentity.Auth.Identifiers;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;
using ShiftSoftware.ShiftIdentity.Auth.Throttling;
using System.Reflection;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Model;

/// <summary>
/// Puts the package's tables, and the columns of an account on <see cref="AuthAccount{T}"/>, into the model of the one
/// context the endpoints were registered for. ShiftEntity runs it inside <c>base.OnModelCreating</c>, so what the host
/// sets after that call wins.
/// </summary>
internal sealed class ShiftAuthModelContributor<TDbContext, TAccount, TSession> : IModelBuildingContributor
    where TDbContext : DbContext
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>
{
    private static readonly MethodInfo ConfigureAccountMethod = typeof(AuthAccountModel)
        .GetMethod(nameof(AuthAccountModel.ConfigureAuthAccount))!;

    private readonly ShiftAuthTables tables;
    private readonly bool providers;
    private readonly bool devices;

    /// <param name="tables">The tables' names.</param>
    /// <param name="providers">Whether an account may sign in with a provider, which needs a table more.</param>
    /// <param name="devices">Whether a device may be signed in with a code, which needs one too.</param>
    public ShiftAuthModelContributor(ShiftAuthTables tables, bool providers, bool devices)
    {
        this.tables = tables;
        this.providers = providers;
        this.devices = devices;
    }

    // ShiftEntity calls the overload with the context; without one there is no telling whose model this is.
    public void Configure(ModelBuilder modelBuilder)
    {
    }

    public void Configure(ModelBuilder modelBuilder, ShiftDbContext context)
    {
        if (context is not TDbContext)
            return;

        var sqlServer = context.Database.ProviderName == "Microsoft.EntityFrameworkCore.SqlServer";

        // An account on the interfaces alone has the host's own columns, and the host's own configuration.
        if (typeof(AuthAccount<>).IsSelfBaseOf(typeof(TAccount)))
            ConfigureAccountMethod.MakeGenericMethod(typeof(TAccount)).Invoke(null, [modelBuilder]);

        modelBuilder.ConfigureAuthSessions<TSession, TAccount>(new()
        {
            Name = tables.Sessions,
            Schema = tables.Schema,
            ForSqlServer = sqlServer,
        });

        modelBuilder.ConfigureAuthIdentifiers<TAccount>(new()
        {
            Name = tables.Identifiers,
            Schema = tables.Schema,
            ForSqlServer = sqlServer,
        });

        modelBuilder.ConfigureAuthSecurityStates<TAccount>(new()
        {
            Name = tables.SecurityStates,
            Schema = tables.Schema,
            ForSqlServer = sqlServer,
        });

        modelBuilder.ConfigureAuthChallenges(new()
        {
            Name = tables.Challenges,
            Schema = tables.Schema,
            ForSqlServer = sqlServer,
        });

        modelBuilder.ConfigureAuthThrottle(tables.Throttle, tables.Schema, sqlServer);

        if (providers)
        {
            modelBuilder.ConfigureAuthProviderLinks<TAccount>(new()
            {
                Name = tables.ProviderLinks,
                Schema = tables.Schema,
                RequireEmail = false,
                ForSqlServer = sqlServer,
            });
        }

        if (devices)
        {
            modelBuilder.ConfigureAuthDeviceSignIns<TAccount>(new()
            {
                Name = tables.DeviceSignIns,
                Schema = tables.Schema,
                ForSqlServer = sqlServer,
            });
        }
    }
}

internal static class GenericTypes
{
    /// <summary>Whether <paramref name="type"/> derives from <paramref name="definition"/> closed over itself.</summary>
    public static bool IsSelfBaseOf(this Type definition, Type type)
    {
        for (var walk = type.BaseType; walk is not null; walk = walk.BaseType)
        {
            if (walk.IsGenericType && walk.GetGenericTypeDefinition() == definition)
                return walk.GetGenericArguments()[0] == type;
        }

        return false;
    }
}
