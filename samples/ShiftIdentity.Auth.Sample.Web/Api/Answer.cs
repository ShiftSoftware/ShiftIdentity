using ShiftSoftware.ShiftEntity.Model;
using System.Net;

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
    public string? Reason { get; init; }

    /// <summary>What a screen that waits for its approval does next: <c>authorization_pending</c>, <c>slow_down</c> and so on.</summary>
    public string? Error { get; init; }

    /// <summary>What is wrong with each field of the request, by the field's name.</summary>
    public IReadOnlyDictionary<string, string> Errors { get; init; } = new Dictionary<string, string>();

    /// <summary>When a new code can be asked for, on a refusal to send one.</summary>
    public DateTimeOffset? ResendAfter { get; init; }

    /// <summary>The session is over: only a new sign-in helps.</summary>
    public bool SaysSignInAgain => Reason is "SessionUnknown" or "SessionEnded" or "SessionOutdated";

    /// <summary>The steps took too long, or the account changed meanwhile: they start again from the first.</summary>
    public bool SaysStartAgain => Status == HttpStatusCode.Unauthorized || Reason is "StepUnknown" or "StepExpired" or "StepOutdated";

    /// <summary>What is wrong with the first of these fields that has an error.</summary>
    public string? ErrorOf(params string[] fields)
    {
        return fields.Select(x => Errors.GetValueOrDefault(x)).FirstOrDefault(x => x is not null);
    }
}

/// <summary>A refusal, as the API writes it.</summary>
public record Refusal(string? Reason, string? Error, Message? Message, DateTimeOffset? ResendAfter);

/// <inheritdoc />
/// <typeparam name="T">What a success carries.</typeparam>
public sealed record Answer<T> : Answer
    where T : class
{
    public T? Body { get; init; }

    /// <summary>The same refusal, as the answer to another request.</summary>
    public Answer<TOther> Refused<TOther>()
        where TOther : class
    {
        return new()
        {
            Status = Status,
            Title = Title,
            Reason = Reason,
            Error = Error,
            Errors = Errors,
            ResendAfter = ResendAfter,
        };
    }

    public static Answer<T> Good(HttpStatusCode status, T body)
    {
        return new() { Status = status, Succeeded = true, Body = body };
    }

    /// <summary>A refusal; without a body it did not come from the API, but from something in front of it.</summary>
    public static Answer<T> Bad(HttpStatusCode status, Refusal? refusal)
    {
        return new()
        {
            Status = status,
            Title = refusal?.Message?.Title ?? "Something went wrong. Try again.",
            Reason = refusal?.Reason,
            Error = refusal?.Error,
            Errors = ErrorsIn(refusal?.Message),
            ResendAfter = refusal?.ResendAfter,
        };
    }

    public static Answer<T> Unreachable()
    {
        return new() { Title = "The server cannot be reached. Check your connection and try again." };
    }

    /// <summary>What this app itself has to say about an answer.</summary>
    public static Answer<T> Say(string title) => new() { Title = title };

    public static Answer<T> SignedOut()
    {
        return new() { Status = HttpStatusCode.BadRequest, Reason = "SessionUnknown", Title = "Sign in again." };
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
