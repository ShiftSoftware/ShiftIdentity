using ShiftMapper;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.Tests;

/// <summary>
/// How the ready-made endpoints will map a host's own request, account and answer types: ShiftMapper markers on an
/// endpoint base class declare the maps when a host closes the class, with nothing else written; the package's rules
/// keep the members it owns out of every map; a host's <c>CreateMap</c> replaces one pair and the rules still hold.
/// The base class here stands in for the endpoint classes the endpoints package will have.
/// </summary>
public sealed class AutomaticMappingTests
{
    private static readonly IMapper Mapper = global::ShiftMapper.Mapper.Create(typeof(AutomaticMappingTests).Assembly);

    [Fact]
    public void A_host_that_closes_the_endpoint_gets_both_maps_with_nothing_written()
    {
        Assert.True(Mapper.CanMap(typeof(CustomerRegisterRequest), typeof(Customer)));
        Assert.True(Mapper.CanMap(typeof(Customer), typeof(CustomerProfile)));
    }

    [Fact]
    public void The_extra_fields_go_from_the_request_onto_the_account_and_from_the_account_into_the_answer()
    {
        var customer = Mapper.Map<CustomerRegisterRequest, Customer>(new()
        {
            Phone = "+15550100",
            Password = "secret-enough",
            City = "Erbil",
            PreferredLanguage = "ku",
        });

        Assert.Equal(("Erbil", "ku"), (customer.City, customer.PreferredLanguage));

        customer.ID = 7;
        customer.Phone = "+15550100";

        var profile = Answer<CustomerProfile>(customer);

        Assert.Equal(("7", "+15550100", "Erbil", "ku"), (profile.ID, profile.Phone, profile.City, profile.PreferredLanguage));
    }

    [Fact]
    public void A_request_never_writes_the_members_the_package_owns()
    {
        var customer = Mapper.Map<CustomerRegisterRequest, Customer>(new()
        {
            Phone = "+15550100",
            Password = "secret-enough",
            ID = 42,
            PasswordHash = [1, 2, 3],
            Salt = [4, 5, 6],
            RequireChangePassword = true,
        });

        Assert.Equal(
            (0L, (string?)null, 0, 0, false),
            (customer.ID, customer.Phone, customer.PasswordHash.Length, customer.Salt.Length, customer.RequireChangePassword));
    }

    [Fact]
    public void An_answer_never_carries_the_password_hash_even_when_its_type_has_the_member()
    {
        var customer = new Customer { ID = 7, PasswordHash = [1, 2, 3], Salt = [4, 5, 6] };

        var profile = Mapper.Map<Customer, LeakyProfile>(customer);

        Assert.Equal(((byte[]?)null, (byte[]?)null), (profile.PasswordHash, profile.Salt));
    }

    [Fact]
    public void A_host_create_map_replaces_one_pair_and_the_other_stays_automatic()
    {
        var customer = new Customer { ID = 7, City = "Erbil" };

        Assert.Equal("ERBIL", Answer<CustomizedProfile>(customer).City);
        Assert.Equal("Erbil", Mapper.Map<CustomizedRequest, Customer>(new() { Password = "x", City = "Erbil" }).City);
    }

    [Fact]
    public void A_host_create_map_for_the_request_still_never_writes_the_members_the_package_owns()
    {
        var customer = Mapper.Map<GuardedRequest, Customer>(new()
        {
            Password = "x",
            City = " Erbil ",
            ID = 42,
            PasswordHash = [1, 2, 3],
            RequireChangePassword = true,
        });

        Assert.Equal(("Erbil", 0L, 0, false), (customer.City, customer.ID, customer.PasswordHash.Length, customer.RequireChangePassword));
    }

    // What the endpoint does with an answer: the mapped extras, then the members the package owns, from the interfaces.
    private static TResponse Answer<TResponse>(Customer customer)
        where TResponse : AccountResponse
    {
        var response = Mapper.Map<Customer, TResponse>(customer);

        response.ID = customer.ID.ToString();
        response.Phone = customer.Phone;

        return response;
    }

    // ── The package's side: what the endpoints package will carry. ──────────────────────────────────────────────────

    /// <summary>
    /// Stands in for the register endpoint's base class. The request map is declared as the reverse of an account →
    /// request map, so an account column the request does not carry stays quiet (SM0006) instead of warning.
    /// </summary>
    [ShiftMapperDeclaresMap("TAccount", "TRequest", Reverse = true, Rules = typeof(AuthConversions))]
    [ShiftMapperDeclaresMap("TAccount", "TResponse", Rules = typeof(AuthConversions))]
    public abstract class RegisterEndpointShape<TAccount, TRequest, TResponse>
        where TAccount : class, IAuthAccount
        where TRequest : RegisterRequest
        where TResponse : AccountResponse;

    /// <summary>
    /// The members the package owns. It sets them itself (the identifier through its own checks, the password through
    /// the password service, the ID through the database), so no map writes them, and no map reads the password hash.
    /// </summary>
    public sealed class AuthConversions : ShiftMapperConversions
    {
        public AuthConversions()
        {
            IgnoreMember<IAuthAccount>(x => x.ID, MemberRole.Destination);
            IgnoreMember<IPasswordAuthAccount>(x => x.PasswordHash);
            IgnoreMember<IPasswordAuthAccount>(x => x.Salt);
            IgnoreMember<IPasswordAuthAccount>(x => x.RequireChangePassword, MemberRole.Destination);
            IgnoreMember<IPhoneAuthAccount>(x => x.Phone, MemberRole.Destination);
            IgnoreMember<IEmailAuthAccount>(x => x.Email, MemberRole.Destination);

            IgnoreMember<RegisterRequest>(x => x.Phone);
            IgnoreMember<RegisterRequest>(x => x.Email);
            IgnoreMember<RegisterRequest>(x => x.Password);
            IgnoreMember<RegisterRequest>(x => x.Code);

            IgnoreMember<AccountResponse>(x => x.ID, MemberRole.Destination);
            IgnoreMember<AccountResponse>(x => x.Phone, MemberRole.Destination);
            IgnoreMember<AccountResponse>(x => x.Email, MemberRole.Destination);
        }
    }

    // ── The host's side: its account, its types, one class per endpoint it extends. ──────────────────────────────

    public sealed class Customer : IPhoneAuthAccount, IPasswordAuthAccount
    {
        public long ID { get; set; }

        public string? Phone { get; set; }

        public byte[] PasswordHash { get; set; } = [];

        public byte[] Salt { get; set; } = [];

        public bool RequireChangePassword { get; set; }

        public bool CanSignIn => true;

        public string? City { get; set; }

        public string PreferredLanguage { get; set; } = "en";
    }

    // A request with members named like the package's own: a client that sends them changes nothing.
    public sealed record CustomerRegisterRequest : RegisterRequest
    {
        public string? City { get; init; }

        public string PreferredLanguage { get; init; } = "en";

        public long ID { get; init; }

        public byte[]? PasswordHash { get; init; }

        public byte[]? Salt { get; init; }

        public bool RequireChangePassword { get; init; }
    }

    public sealed record CustomerProfile : AccountResponse
    {
        public string? City { get; set; }

        public string PreferredLanguage { get; set; } = "";
    }

    public sealed class CustomerRegister : RegisterEndpointShape<Customer, CustomerRegisterRequest, CustomerProfile>;

    public sealed record LeakyProfile : AccountResponse
    {
        public byte[]? PasswordHash { get; set; }

        public byte[]? Salt { get; set; }
    }

    public sealed class LeakyRegister : RegisterEndpointShape<Customer, CustomerRegisterRequest, LeakyProfile>;

    public sealed record CustomizedRequest : RegisterRequest
    {
        public string? City { get; init; }
    }

    public sealed record CustomizedProfile : AccountResponse
    {
        public string? City { get; set; }
    }

    public sealed class CustomizedRegister : RegisterEndpointShape<Customer, CustomizedRequest, CustomizedProfile>;

    public sealed record GuardedRequest : RegisterRequest
    {
        public string? City { get; init; }

        public long ID { get; init; }

        public byte[]? PasswordHash { get; init; }

        public bool RequireChangePassword { get; init; }
    }

    public sealed class GuardedRegister : RegisterEndpointShape<Customer, GuardedRequest, CustomizedProfile>;

    /// <summary>The host's one mapper class: a <c>CreateMap</c> only for the pairs it customizes.</summary>
    public sealed class CustomerMapper : ShiftMapperBase
    {
        public CustomerMapper()
        {
            CreateMap<Customer, CustomizedProfile>()
                .ForMember(d => d.City, o => o.MapFrom(s => s.City == null ? null : s.City.ToUpperInvariant()));

            CreateMap<Customer, GuardedRequest>()
                .ReverseMap()
                .ForMember(d => d.City, o => o.MapFrom(s => s.City == null ? null : s.City.Trim()));
        }
    }
}
