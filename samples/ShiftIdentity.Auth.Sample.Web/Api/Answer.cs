using ShiftSoftware.ShiftEntity.Model;
using System.Net;
using System.Text.Json;

namespace ShiftIdentity.Auth.Sample.Web.Api;

/// <summary>What the API said to a request, ready for a page to show.</summary>
public record Answer
{
    /// <summary>Null when the API could not be reached.</summary>
    public HttpStatusCode? Status { get; init; }

    public bool Succeeded { get; init; }

    /// <summary>Why it was refused, in words for a person.</summary>
    public string Title { get; init; } = "";

    /// <summary>Why it was refused, as a fixed name for the program.</summary>
    public string? Code { get; init; }

    /// <summary>What is wrong with each field of the request, by the field's name.</summary>
    public IReadOnlyDictionary<string, string> Errors { get; init; } = new Dictionary<string, string>();

    /// <summary>When a new code can be asked for, on a refusal to send one.</summary>
    public DateTimeOffset? ResendAfter { get; init; }

    /// <summary>What is wrong with the first of these fields that has an error.</summary>
    public string? ErrorOf(params string[] fields)
    {
        return fields.Select(x => Errors.GetValueOrDefault(x)).FirstOrDefault(x => x is not null);
    }
}

/// <inheritdoc />
/// <typeparam name="T">What a success carries.</typeparam>
public sealed record Answer<T> : Answer
{
    public T? Entity { get; init; }

    /// <summary>The same refusal, as the answer to another request.</summary>
    public Answer<TOther> Refused<TOther>()
    {
        return new()
        {
            Status = Status,
            Title = Title,
            Code = Code,
            Errors = Errors,
            ResendAfter = ResendAfter,
        };
    }

    public static Answer<T> Unreachable()
    {
        return new() { Title = "The server cannot be reached. Check your connection and try again." };
    }

    public static Answer<T> SignedOut()
    {
        return new() { Status = HttpStatusCode.BadRequest, Code = "SessionUnknown", Title = "Sign in again." };
    }

    public static Answer<T> From(HttpStatusCode status, ShiftEntityResponse<T>? body)
    {
        // A page of something in front of the API is no answer of the API, whatever its status.
        var succeeded = (int)status is >= 200 and < 300 && body is not null;

        return new()
        {
            Status = status,
            Succeeded = succeeded,
            Entity = body is null ? default : body.Entity,
            Title = body?.Message?.Title ?? (succeeded ? "" : "Something went wrong. Try again."),
            Code = Additional(body, "Code")?.GetString(),
            Errors = ErrorsIn(body?.Message),
            ResendAfter = Additional(body, "ResendAfter")?.GetDateTimeOffset(),
        };
    }

    private static JsonElement? Additional(ShiftEntityResponse? body, string key)
    {
        return body?.Additional?.GetValueOrDefault(key) as JsonElement?;
    }

    // A message about a field names it in For, and has the text in a message below it.
    private static Dictionary<string, string> ErrorsIn(Message? message)
    {
        return (message?.SubMessages ?? [])
            .Where(x => x.For is not null)
            .DistinctBy(x => x.For)
            .ToDictionary(x => x.For!, x => x.SubMessages?.FirstOrDefault()?.Title ?? x.Title, StringComparer.OrdinalIgnoreCase);
    }
}
