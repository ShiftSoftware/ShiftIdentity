using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftEntity.Core;
using ShiftSoftware.ShiftEntity.EFCore;
using ShiftSoftware.ShiftEntity.Model.Dtos;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Accounts;

/// <summary>How the endpoints' account store was chosen.</summary>
public enum AuthAccountStoreKind
{
    /// <summary>The class the host named with <c>UseAccountStore&lt;T&gt;()</c>.</summary>
    Named = 1,

    /// <summary>The host's own ShiftRepository for the account.</summary>
    HostRepository = 2,

    /// <summary>A plain ShiftRepository the package made, for a ShiftEntity account the host has no repository for.</summary>
    PlainRepository = 3,

    /// <summary>ShiftIdentity.Auth's EF store, for an account that is not a ShiftEntity.</summary>
    EntityFramework = 4,
}

/// <summary>
/// Chooses the account store once, the first time one is needed, from the services the host registered by then: the
/// class the host named; else the host's own repository for the account; else, for a ShiftEntity account, a plain
/// repository; else the EF store. Chosen late, so a host may register its repositories after the endpoints.
/// </summary>
internal sealed class AccountStoreSelection
{
    private readonly IServiceCollection services;
    private readonly Type dbContextType;
    private readonly Type accountType;
    private readonly Type? namedStore;
    private readonly Lazy<Choice> choice;

    public AccountStoreSelection(IServiceCollection services, Type dbContextType, Type accountType, Type? namedStore)
    {
        this.services = services;
        this.dbContextType = dbContextType;
        this.accountType = accountType;
        this.namedStore = namedStore;

        choice = new(Choose);
    }

    /// <summary>What was chosen; throws when the host's registrations are ambiguous or wrong.</summary>
    public AuthAccountStoreKind Kind => choice.Value.Kind;

    /// <summary>The repository class the store works through, when it works through one.</summary>
    public Type? RepositoryType => choice.Value.Repository;

    /// <summary>
    /// The view DTO of the host's own repository for the account, when the store works through one: the one chosen, or the
    /// one under a store the host named.
    /// </summary>
    public Type? ViewType => Kind switch
    {
        AuthAccountStoreKind.HostRepository => RepositoryBaseOf(RepositoryType!)!.GetGenericArguments()[3],
        AuthAccountStoreKind.Named => ViewTypeOf(namedStore!),
        _ => null,
    };

    public object Create(IServiceProvider provider)
    {
        return choice.Value.Create(provider);
    }

    private Choice Choose()
    {
        if (namedStore is not null)
        {
            return new(AuthAccountStoreKind.Named, null, provider => ActivatorUtilities.GetServiceOrCreateInstance(provider, namedStore));
        }

        var isShiftEntity = typeof(ShiftEntity<>).MakeGenericType(accountType).IsAssignableFrom(accountType);

        if (!isShiftEntity || !typeof(ShiftDbContext).IsAssignableFrom(dbContextType))
        {
            var store = typeof(AuthAccountStore<>).MakeGenericType(accountType);

            return new(AuthAccountStoreKind.EntityFramework, null,
                provider => Activator.CreateInstance(store, provider.GetRequiredService(dbContextType))!);
        }

        var repositories = services
            .SelectMany(x => new[] { x.ServiceType, x.ImplementationType })
            .OfType<Type>()
            .Where(x => x is { IsClass: true, IsAbstract: false, ContainsGenericParameters: false })
            .Distinct()
            .Select(x => (Type: x, Base: RepositoryBaseOf(x)))
            .Where(x => x.Base is not null && x.Base.GetGenericArguments()[1] == accountType)
            .ToList();

        if (repositories.Count > 1)
        {
            throw new InvalidOperationException(
                $"The auth endpoints found more than one repository for {accountType.Name} " +
                $"({string.Join(", ", repositories.Select(x => x.Type.Name))}). Name the account store with " +
                $"AddShiftAuthEndpoints(o => o.UseAccountStore<T>()).");
        }

        if (repositories.Count == 1)
        {
            var (repository, repositoryBase) = repositories[0];
            var arguments = repositoryBase!.GetGenericArguments();

            // The store must save on the same context as the sessions and the identifiers, so one request is one unit
            // of work.
            if (arguments[0] != dbContextType)
            {
                throw new InvalidOperationException(
                    $"{repository.Name} works on {arguments[0].Name}, but the auth endpoints were registered for " +
                    $"{dbContextType.Name}. Register them for the repository's context, or name the account store with " +
                    $"UseAccountStore<T>().");
            }

            var store = typeof(ShiftRepositoryAccountStore<,,>).MakeGenericType(accountType, arguments[2], arguments[3]);

            return new(AuthAccountStoreKind.HostRepository, repository,
                provider => Activator.CreateInstance(store, ActivatorUtilities.GetServiceOrCreateInstance(provider, repository))!);
        }

        var plain = typeof(ShiftRepository<,,,>).MakeGenericType(dbContextType, accountType, typeof(AccountRow), typeof(AccountRow));
        var plainStore = typeof(ShiftRepositoryAccountStore<,,>).MakeGenericType(accountType, typeof(AccountRow), typeof(AccountRow));

        return new(AuthAccountStoreKind.PlainRepository, plain,
            provider => Activator.CreateInstance(plainStore, ActivatorUtilities.CreateInstance(provider, plain))!);
    }

    private static Type? ViewTypeOf(Type store)
    {
        for (var walk = store; walk is not null; walk = walk.BaseType)
        {
            if (walk.IsGenericType && walk.GetGenericTypeDefinition() == typeof(ShiftRepositoryAccountStore<,,>))
                return walk.GetGenericArguments()[2];
        }

        return null;
    }

    private static Type? RepositoryBaseOf(Type type)
    {
        for (var walk = type; walk is not null; walk = walk.BaseType)
        {
            if (walk.IsGenericType && walk.GetGenericTypeDefinition() == typeof(ShiftRepository<,,,>))
                return walk;
        }

        return null;
    }

    private sealed record Choice(AuthAccountStoreKind Kind, Type? Repository, Func<IServiceProvider, object> Create);

    // The plain repository's list and view types. It is used to find, add and save only, so nothing is ever mapped to
    // them and no map is declared for them.
    internal sealed class AccountRow : ShiftEntityDTOBase
    {
        public override string? ID { get; set; }
    }
}
