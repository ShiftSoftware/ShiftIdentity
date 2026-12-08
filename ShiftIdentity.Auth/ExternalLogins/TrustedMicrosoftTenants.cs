namespace ShiftSoftware.ShiftIdentity.Auth.ExternalLogins;

/// <summary>A Microsoft tenant the host trusts, as the host configures it.</summary>
public sealed class TrustedMicrosoftTenantOptions
{
    /// <summary>The tenant's ID (a GUID), from its Entra ID overview. Never the personal-account tenant.</summary>
    public string? TenantId { get; set; }

    /// <summary>The email domains, such as <c>example.com</c>, whose accounts sign in only through this tenant.</summary>
    public IList<string> Domains { get; set; } = [];

    /// <summary>The tenant enforces its own MFA, so its sign-ins are not asked for the host's.</summary>
    public bool SkipMfa { get; set; }
}

/// <summary>A trusted Microsoft tenant: its ID, the email domains held to it (lower case), and whether its sign-ins skip the host's MFA.</summary>
public sealed record TrustedMicrosoftTenant(string ID, IReadOnlyList<string> Domains, bool SkipMfa);

/// <summary>
/// The host's trusted Microsoft tenants. An account whose email is on a tenant's domain is meant to sign in only with
/// Microsoft through that tenant (the host's admission applies that rule); a sign-in from a tenant with
/// <see cref="TrustedMicrosoftTenant.SkipMfa"/> is not asked for the host's MFA. Built once and validated at startup.
/// </summary>
public sealed class TrustedMicrosoftTenants
{
    /// <summary>No trusted tenant: the default, and what a host that never configures any has.</summary>
    public static readonly TrustedMicrosoftTenants None = new([]);

    private readonly Dictionary<string, TrustedMicrosoftTenant> byDomain = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TrustedMicrosoftTenant> byID = new(StringComparer.OrdinalIgnoreCase);

    private TrustedMicrosoftTenants(IEnumerable<TrustedMicrosoftTenant> tenants)
    {
        foreach (var tenant in tenants)
        {
            byID.Add(tenant.ID, tenant);

            foreach (var domain in tenant.Domains)
                byDomain.Add(domain, tenant);
        }
    }

    /// <summary>Whether any tenant is trusted.</summary>
    public bool Any => byID.Count > 0;

    /// <summary>Every domain held to a tenant, sorted, for the login screen.</summary>
    public IReadOnlyList<string> Domains => byDomain.Keys.Order(StringComparer.OrdinalIgnoreCase).ToArray();

    /// <summary>The tenant an email's domain is held to, or null. The match is exact and in any case; a subdomain does not match.</summary>
    public TrustedMicrosoftTenant? ForEmail(string? email)
    {
        if (byDomain.Count == 0 || email is null)
            return null;

        var trimmed = email.Trim();
        var at = trimmed.LastIndexOf('@');

        return at > 0 && byDomain.TryGetValue(trimmed[(at + 1)..], out var tenant) ? tenant : null;
    }

    /// <summary>The trusted tenant with this ID, or null.</summary>
    public TrustedMicrosoftTenant? Find(string? tenantID) =>
        tenantID is not null && byID.TryGetValue(tenantID, out var tenant) ? tenant : null;

    /// <summary>
    /// Validates the tenants and builds the set. A malformed tenant ID, the personal-account tenant, a tenant named twice,
    /// a malformed or repeated domain, or a tenant with no domain throws <paramref name="invalid"/>'s exception, so a
    /// mistake fails at startup rather than letting a password back in for a domain.
    /// </summary>
    /// <param name="tenants">The configured tenants; none gives <see cref="None"/>.</param>
    /// <param name="invalid">Makes the exception for a requirement that is not met; the host adds the name of its setting.</param>
    public static TrustedMicrosoftTenants Create(IEnumerable<TrustedMicrosoftTenantOptions?>? tenants, Func<string, Exception> invalid)
    {
        ArgumentNullException.ThrowIfNull(invalid);

        var configured = tenants?.ToList() ?? [];

        if (configured.Count == 0)
            return None;

        var result = new List<TrustedMicrosoftTenant>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var domains = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var settings in configured)
        {
            if (settings is null || !Guid.TryParse(settings.TenantId?.Trim(), out var id))
                throw invalid("must give each tenant its TenantId: the Directory (tenant) ID GUID from its Entra ID overview.");

            var tenantID = id.ToString("D");

            if (tenantID == MicrosoftLogin.ConsumerTenant)
                throw invalid("cannot trust the personal Microsoft account tenant: anyone can make a personal account on any address.");

            if (!ids.Add(tenantID))
                throw invalid($"names the tenant {tenantID} twice.");

            var own = new List<string>();

            foreach (var value in settings.Domains ?? [])
            {
                var domain = value?.Trim().TrimStart('@') ?? "";

                if (!IsDomain(domain))
                    throw invalid($"has the domain '{value}' on the tenant {tenantID}. A domain is the part of an email after @, such as example.com.");

                if (!domains.Add(domain))
                    throw invalid($"names the domain {domain} more than once. A domain belongs to one tenant.");

                own.Add(domain.ToLowerInvariant());
            }

            if (own.Count == 0)
                throw invalid($"must give the tenant {tenantID} at least one email domain.");

            result.Add(new(tenantID, own.AsReadOnly(), settings.SkipMfa));
        }

        return new(result);
    }

    private static bool IsDomain(string value) =>
        value.Length is > 2 and <= 253 &&
        value.Contains('.') &&
        !value.StartsWith('.') &&
        !value.EndsWith('.') &&
        !value.Contains("..") &&
        value.All(x => char.IsAsciiLetterOrDigit(x) || x is '.' or '-');
}
