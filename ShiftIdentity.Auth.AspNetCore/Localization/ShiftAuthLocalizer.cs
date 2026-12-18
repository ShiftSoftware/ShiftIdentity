using Microsoft.Extensions.Localization;
using System.Globalization;
using System.Reflection;
using System.Resources;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Localization;

/// <summary>
/// The endpoints' texts in the request's language: <see cref="CultureInfo.CurrentUICulture"/>, which the host's request
/// localization sets (<c>app.UseRequestLocalization</c>).
/// </summary>
/// <remarks>
/// <para>
/// A text is looked up in the host's resource (<see cref="ShiftAuthOptions{TAccount}.LocalizationResource"/>) and then in
/// the package's, one culture at a time from the most specific (<c>ar-IQ</c>, then <c>ar</c>, then the neutral texts).
/// So a host that changes one English text keeps the package's Arabic for it, and a host that adds a language needs only
/// the texts it has. A text found in neither is answered as it was written.
/// </para>
/// <para>
/// The keys are the English texts, as in the other ShiftSoftwareLocalization resources, and a field's key is its name.
/// The package's endpoints say every text through this class; a host's endpoint or override takes it from the services
/// to say its own texts the same way: <c>localizer["Welcome back."]</c>.
/// </para>
/// </remarks>
public sealed class ShiftAuthLocalizer : IStringLocalizer
{
    private readonly ResourceManager[] resources;

    /// <summary>The package's texts, after the host's when <paramref name="hostResource"/> is given.</summary>
    /// <param name="hostResource">
    /// A class with a resx of the same name and namespace beside it, or the class Visual Studio writes for a resx.
    /// </param>
    public ShiftAuthLocalizer(Type? hostResource = null)
    {
        var package = ShiftSoftwareLocalization.Auth.Resource.ResourceManager;

        resources = hostResource is null
            ? [package]
            : [ResourceManagerOf(hostResource), package];
    }

    /// <inheritdoc />
    public LocalizedString this[string name]
    {
        get
        {
            var value = Find(name);

            return new(name, value ?? name, resourceNotFound: value is null);
        }
    }

    /// <inheritdoc />
    public LocalizedString this[string name, params object[] arguments]
    {
        get
        {
            var value = Find(name);

            return new(name, string.Format(CultureInfo.CurrentCulture, value ?? name, arguments), resourceNotFound: value is null);
        }
    }

    /// <inheritdoc />
    public IEnumerable<LocalizedString> GetAllStrings(bool includeParentCultures)
    {
        var names = resources
            .SelectMany(x => x.GetResourceSet(CultureInfo.InvariantCulture, createIfNotExists: true, tryParents: false)!
                .Cast<System.Collections.DictionaryEntry>()
                .Select(entry => (string)entry.Key))
            .Distinct(StringComparer.Ordinal);

        foreach (var name in names)
            yield return this[name];
    }

    private string? Find(string name)
    {
        for (var culture = CultureInfo.CurrentUICulture; ; culture = culture.Parent)
        {
            foreach (var resource in resources)
            {
                var value = resource.GetResourceSet(culture, createIfNotExists: true, tryParents: false)?.GetString(name);

                if (value is not null)
                    return value;
            }

            if (culture.Equals(CultureInfo.InvariantCulture))
                return null;
        }
    }

    // The class Visual Studio writes for a resx has the manager as a static property, which knows where the resx went;
    // any other class names a resx of its own name beside it.
    private static ResourceManager ResourceManagerOf(Type type)
    {
        var property = type.GetProperty("ResourceManager", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);

        var manager = property?.PropertyType == typeof(ResourceManager)
            ? (ResourceManager)property.GetValue(null)!
            : new ResourceManager(type);

        try
        {
            if (manager.GetResourceSet(CultureInfo.InvariantCulture, createIfNotExists: true, tryParents: false) is not null)
                return manager;
        }
        catch (MissingManifestResourceException)
        {
        }

        throw new InvalidOperationException(
            $"The localization resource {type.FullName} has no texts: no resource named {manager.BaseName} is in " +
            $"{type.Assembly.GetName().Name}. Give the class a resx of the same name in the same folder and namespace " +
            "(Texts.cs beside Texts.resx), or name the class Visual Studio writes for the resx.");
    }
}
