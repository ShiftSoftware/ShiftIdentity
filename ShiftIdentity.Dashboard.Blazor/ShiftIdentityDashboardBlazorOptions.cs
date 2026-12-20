using ShiftSoftware.ShiftEntity.Model;
using ShiftSoftware.ShiftIdentity.Core;

namespace ShiftSoftware.ShiftIdentity.Dashboard.Blazor;

public class ShiftIdentityDashboardBlazorOptions
{
    internal Dictionary<string, CustomFieldBase> CompanyBranchCustomFields = new();
    internal Dictionary<string, CustomFieldBase> CompanyCustomFields = new();
    internal List<string> CompanyBranchPhoneTags = new();
    internal List<string> CompanyBranchEmailTags = new();
    internal List<string> TeamTags = new();

    public string Title { get; set; } = default!;
    public string LogoPath { get; set; } = default!;
    public ShiftIdentityHostingTypes ShiftIdentityHostingType { get; set; }


    public string BaseAddress { get; set; } = default!;

    public ShiftIdentityDashboardRoutes DashboardRoutes { get; set; } = new ShiftIdentityDashboardRoutes();

    public DayOfWeek WeekStart { get; set; } = DayOfWeek.Saturday;

    public Func<Task>? DynamicTypeAuthActionExpander { get; set; }

    /// <summary>
    /// Always true. Sign-in, the code page for apps and the self-service security screens always use the flows
    /// under <c>api/identity/v2</c>, so the identity API must register the authority. A host that still sets this
    /// gets a compile error that tells it to delete the line.
    /// </summary>
    [Obsolete("v2 is always on. Delete this line and the `ShiftIdentityAuthority` setting.", error: true)]
    public bool StagedAuthority
    {
        get => true;
        set { }
    }

    /// <summary>
    /// Serves the UI preview pages under <c>Identity/Preview</c>: the screens a user reaches from an email link,
    /// rendered in each of their states against an in-memory authority, for design iteration. Off by default; a host
    /// turns it on in Development only.
    /// </summary>
    public bool EnablePreviewPages { get; set; }

    /// <summary>
    /// Signs in on Login JS's auth pages instead of the Blazor pages: the login, the code page for apps, device
    /// sign-in, and the reset and verification pages. The host serves the page at those addresses: an ASP.NET host calls
    /// <c>MapShiftIdentityAuthPages()</c>, and Azure Static Web Apps rewrite them to
    /// <c>_content/ShiftSoftware.ShiftIdentity.Dashboard.Blazor/auth/index.html</c>. Where the host serves the app instead,
    /// the Blazor page shows. Sessions carry over both ways: both keep the session in the same place.
    /// </summary>
    public bool UseLoginJsAuthPages { get; set; }

    /// <summary>
    /// Link to a help guide for signing in, for example a PDF. The login page shows it only after a sign-in attempt
    /// fails, inside the error message. Use an absolute URL, or a path to a file the host serves from its
    /// <c>wwwroot</c> (for example <c>guides/sign-in.pdf</c>, resolved against the app's base address). When it is
    /// not set, no link is shown.
    /// </summary>
    public string? LoginHelpGuideUrl { get; set; }

    /// <summary>
    /// Link to a help guide for the profile page: password change, authenticator set-up and similar actions. The
    /// profile page always shows it. It takes the same forms as <see cref="LoginHelpGuideUrl"/> and can point to the
    /// same document. When it is not set, no link is shown.
    /// </summary>
    public string? ProfileHelpGuideUrl { get; set; }

    public ShiftIdentityDashboardBlazorOptions AddCompanyBranchPhoneTag(string tag)
    {
        this.CompanyBranchPhoneTags.Add(tag);

        return this;
    }

    public ShiftIdentityDashboardBlazorOptions AddCompanyBranchEmailTag(string tag)
    {
        this.CompanyBranchEmailTags.Add(tag);

        return this;
    }

    public ShiftIdentityDashboardBlazorOptions AddTeamTag(string tag)
    {
        this.TeamTags.Add(tag);

        return this;
    }

    public ShiftIdentityDashboardBlazorOptions AddCompanyBranchCustomField(string fieldName, string displayName,
        bool isPassword = false, bool isEncrypted = false)
    {
        this.CompanyBranchCustomFields.Add(fieldName, new CustomFieldBase(displayName ?? fieldName, isPassword, isEncrypted));
        return this;
    }

    public ShiftIdentityDashboardBlazorOptions AddCompanyBranchCustomField(string fieldName,
        bool isPassword = false, bool isEncrypted = false)
    {
        this.CompanyBranchCustomFields.Add(fieldName, new CustomFieldBase(fieldName, isPassword, isEncrypted));
        return this;
    }

    public ShiftIdentityDashboardBlazorOptions AddCompanyCustomField(string fieldName, string displayName,
        bool isPassword = false, bool isEncrypted = false)
    {
        this.CompanyCustomFields.Add(fieldName, new CustomFieldBase(displayName ?? fieldName, isPassword, isEncrypted));
        return this;
    }

    public ShiftIdentityDashboardBlazorOptions AddCompanyCustomField(string fieldName,
        bool isPassword = false, bool isEncrypted = false)
    {
        this.CompanyCustomFields.Add(fieldName, new CustomFieldBase(fieldName, isPassword, isEncrypted));
        return this;
    }
}
