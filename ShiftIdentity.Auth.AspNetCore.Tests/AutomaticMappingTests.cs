using ShiftMapper;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Tests;

/// <summary>
/// How a host's own request, account and answer types are mapped: closing an endpoint class declares the maps with
/// nothing else written, the package's rules keep the members it owns out of every map, and a host's <c>CreateMap</c>
/// replaces one pair with the rules still holding.
/// </summary>
public sealed class AutomaticMappingTests
{
    private static readonly IMapper Mapper = global::ShiftMapper.Mapper.Create(typeof(AutomaticMappingTests).Assembly);

    [Theory]
    [InlineData(typeof(CustomerRegisterRequest), typeof(Customer))]
    [InlineData(typeof(Customer), typeof(CustomerProfile))]
    [InlineData(typeof(CustomerUpdateRequest), typeof(Customer))]
    [InlineData(typeof(ShopperUpdateRequest), typeof(ShopperDTO))]
    public void A_host_that_closes_an_endpoint_gets_its_maps_with_nothing_written(Type source, Type destination)
    {
        Assert.True(Mapper.CanMap(source, destination));
    }

    [Fact]
    public void A_request_never_writes_the_members_the_package_owns()
    {
        var customer = Mapper.Map<CustomerRegisterRequest, Customer>(new()
        {
            Phone = "+15550100",
            Email = "a@example.com",
            Password = "secret-enough",
            City = "Erbil",
            ID = 42,
            PasswordHash = [1, 2, 3],
            Salt = [4, 5, 6],
            RequireChangePassword = true,
        });

        Assert.Equal(
            ("Erbil", 0L, (string?)null, (string?)null, 0, 0, false),
            (customer.City, customer.ID, customer.Phone, customer.Email, customer.PasswordHash.Length, customer.Salt.Length, customer.RequireChangePassword));
    }

    [Fact]
    public void An_answer_never_carries_the_password_hash_even_when_its_type_has_the_member()
    {
        var customer = new Customer { PasswordHash = [1, 2, 3], Salt = [4, 5, 6] };

        var profile = Mapper.Map<Customer, LeakyProfile>(customer);

        Assert.Equal(((byte[]?)null, (byte[]?)null), (profile.PasswordHash, profile.Salt));
    }

    [Fact]
    public void A_host_create_map_replaces_one_pair_and_the_other_stays_automatic()
    {
        var customer = new Customer { City = "Erbil" };

        Assert.Equal("ERBIL", Mapper.Map<Customer, CustomizedProfile>(customer).City);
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
            RequireChangePassword = true,
        });

        Assert.Equal(("Erbil", 0L, false), (customer.City, customer.ID, customer.RequireChangePassword));
    }

    [Fact]
    public void The_hosts_other_maps_keep_every_field_but_the_password_hash()
    {
        // Named like the package's, on types that have nothing to do with it.
        var row = Mapper.Map<Delivery, DeliveryRow>(new()
        {
            Phone = "+15550100",
            Email = "a@example.com",
            Password = "door code",
            Code = "1234",
            PasswordHash = [1, 2, 3],
        });

        Assert.Equal(
            ("+15550100", "a@example.com", "door code", "1234", 3),
            (row.Phone, row.Email, row.Password, row.Code, row.PasswordHash!.Length));

        // The account in a map of the host's own: its phone and email are there to read, its hash is not.
        var export = Mapper.Map<Customer, CustomerExport>(new()
        {
            Phone = "+15550100",
            Email = "a@example.com",
            City = "Erbil",
            PasswordHash = [1, 2, 3],
        });

        Assert.Equal(
            ("+15550100", "a@example.com", "Erbil", (byte[]?)null),
            (export.Phone, export.Email, export.City, export.PasswordHash));
    }

    public sealed class Delivery
    {
        public string? Phone { get; set; }

        public string? Email { get; set; }

        public string? Password { get; set; }

        public string? Code { get; set; }

        public byte[]? PasswordHash { get; set; }
    }

    public sealed class DeliveryRow
    {
        public string? Phone { get; set; }

        public string? Email { get; set; }

        public string? Password { get; set; }

        public string? Code { get; set; }

        public byte[]? PasswordHash { get; set; }
    }

    public sealed class CustomerExport
    {
        public string? Phone { get; set; }

        public string? Email { get; set; }

        public string? City { get; set; }

        public byte[]? PasswordHash { get; set; }
    }

    public sealed record LeakyProfile : AccountResponse
    {
        public byte[]? PasswordHash { get; set; }

        public byte[]? Salt { get; set; }
    }

    public sealed class LeakyMe : MeEndpoint<Customer, CustomerSession, LeakyProfile>;

    public sealed record CustomizedRequest : RegisterRequest
    {
        public string? City { get; init; }
    }

    public sealed record CustomizedProfile : AccountResponse
    {
        public string? City { get; set; }
    }

    public sealed class CustomizedRegister : RegisterEndpoint<Customer, CustomerSession, CustomizedRequest, CustomizedProfile>;

    public sealed record GuardedRequest : RegisterRequest
    {
        public string? City { get; init; }

        public long ID { get; init; }

        public bool RequireChangePassword { get; init; }
    }

    public sealed class GuardedRegister : RegisterEndpoint<Customer, CustomerSession, GuardedRequest, CustomizedProfile>;

    /// <summary>The host's one mapper class: a <c>CreateMap</c> only for the pairs it customizes.</summary>
    public sealed class CustomerMapper : ShiftMapperBase
    {
        public CustomerMapper()
        {
            CreateMap<Customer, CustomizedProfile>()
                .ForMember(d => d.City, o => o.MapFrom(s => s.City == null ? null : s.City.ToUpperInvariant()));

            CreateMap<Delivery, DeliveryRow>();

            CreateMap<Customer, CustomerExport>();

            CreateMap<Customer, GuardedRequest>()
                .ReverseMap()
                .ForMember(d => d.City, o => o.MapFrom(s => s.City == null ? null : s.City.Trim()));
        }
    }
}
