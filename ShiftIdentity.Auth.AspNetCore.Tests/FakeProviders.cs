using Microsoft.AspNetCore.WebUtilities;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Microsoft.Extensions.Primitives;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Tests;

/// <summary>
/// Google and Microsoft: their metadata, their keys and their token endpoints over HTTP, their tokens, and the page a browser signs
/// in on.
/// </summary>
internal sealed class FakeProviders : HttpMessageHandler
{
    public const string Server = "server-client";
    public const string Secret = "server-secret";
    public const string Nonce = "a-nonce-of-the-app";

    private readonly RsaSecurityKey key = new(RSA.Create(2048)) { KeyId = "provider-key" };

    // What each code was given for. A code is good once.
    private readonly Dictionary<string, (string Challenge, string RedirectUri, string IdToken)> codes = [];

    public List<string> Requests { get; } = [];

    public bool Down { get; set; }

    public string Google(string person, string email, bool verified = true, string audience = Server, string nonce = Nonce)
    {
        return Token("https://accounts.google.com", audience, new()
        {
            ["sub"] = person,
            ["email"] = email,
            ["email_verified"] = verified,
            ["nonce"] = nonce,
        });
    }

    public string Microsoft(string tenant, string email, string nonce = Nonce)
    {
        return Token($"https://login.microsoftonline.com/{tenant}/v2.0", Server, new()
        {
            ["tid"] = tenant,
            ["oid"] = "2c1d5b8e-3a4f-4b6c-8d9e-0a1b2c3d4e5f",
            ["email"] = email,
            ["nonce"] = nonce,
        });
    }

    /// <summary>
    /// The browser at the address of a start: the person signs in, and the provider sends the browser back. Answers the address it
    /// goes back to.
    /// </summary>
    /// <param name="url">The address at the provider.</param>
    /// <param name="idToken">Makes the token of the person, for the nonce of the address.</param>
    public string SignIn(string url, Func<string, string> idToken)
    {
        var query = QueryHelpers.ParseQuery(new Uri(url).Query);
        var code = "code-" + Guid.NewGuid().ToString("N");

        codes[code] = (query["code_challenge"]!, query["redirect_uri"]!, idToken(query["nonce"]!));

        return QueryHelpers.AddQueryString(query["redirect_uri"]!, new Dictionary<string, string?>
        {
            ["code"] = code,
            ["state"] = query["state"],
        });
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (Down)
            throw new HttpRequestException("No route to the provider.");

        Requests.Add(request.RequestUri!.ToString());

        if (request.Method == HttpMethod.Post)
            return Redeem(QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(cancellationToken)));

        var parameters = key.Rsa.ExportParameters(includePrivateParameters: false);

        object body = request.RequestUri.AbsolutePath == "/keys"
            ? new
            {
                keys = new[]
                {
                    new
                    {
                        kty = "RSA",
                        use = "sig",
                        kid = key.KeyId,
                        n = Base64UrlEncoder.Encode(parameters.Modulus),
                        e = Base64UrlEncoder.Encode(parameters.Exponent),
                    },
                },
            }
            : new { issuer = "https://provider.test", jwks_uri = "https://provider.test/keys" };

        return new(HttpStatusCode.OK) { Content = JsonContent.Create(body) };
    }

    // The factory owns the handlers it makes, and this one is the test's.
    protected override void Dispose(bool disposing)
    {
    }

    private HttpResponseMessage Redeem(Dictionary<string, StringValues> form)
    {
        var good = codes.Remove(form["code"].ToString(), out var given)
            && form["client_id"] == Server
            && form["client_secret"] == Secret
            && form["grant_type"] == "authorization_code"
            && form["redirect_uri"] == given.RedirectUri
            && WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"].ToString()))) == given.Challenge;

        return good
            ? new(HttpStatusCode.OK) { Content = JsonContent.Create(new { id_token = given.IdToken }) }
            : new(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new { error = "invalid_grant" }) };
    }

    private string Token(string issuer, string audience, Dictionary<string, object> claims)
    {
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            Claims = claims,
            IssuedAt = DateTime.UtcNow.AddMinutes(-1),
            NotBefore = DateTime.UtcNow.AddMinutes(-1),
            Expires = DateTime.UtcNow.AddMinutes(10),
            SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.RsaSha256),
        });
    }
}
