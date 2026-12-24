using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftEntity.Model;
using ShiftSoftware.ShiftEntity.Model.Validation;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Localization;

/// <summary>
/// Checks the DataAnnotations of every <see cref="IShiftEntityValidatable"/> argument, as ShiftEntity's validation filter
/// does, but in the request's language and in a <see cref="RefusedAnswer"/>: 400 with "Model Validation Error" as its message,
/// and under it one message per field, its <c>For</c> the field's name and its title the field's name in that language.
/// </summary>
/// <remarks>
/// The checks run as <see cref="Validator"/> runs them: each property, <see cref="RequiredAttribute"/> first and the
/// others only when the value is there; then, when the properties pass, the attributes on the type and
/// <see cref="IValidatableObject"/>. A member that wraps its value is checked on the wrapped value. The common attributes
/// say their texts from the package's resource with the field's name; a text the host wrote on an attribute, or one an
/// attribute the package does not know gives, is looked up as it was written.
/// </remarks>
internal sealed class AuthValidationEndpointFilter : IEndpointFilter
{
    public const string Title = "Model Validation Error";

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        foreach (var argument in context.Arguments)
        {
            if (argument is not IShiftEntityValidatable request)
                continue;

            var texts = context.HttpContext.RequestServices.GetService<ShiftAuthLocalizer>() ?? new ShiftAuthLocalizer();

            var errors = Check(request, context.HttpContext.RequestServices, texts);

            if (errors.Count == 0)
                continue;

            var message = new Message
            {
                Title = texts[Title],
                SubMessages = errors
                    .GroupBy(x => x.Member)
                    .Select(x => new Message
                    {
                        Title = x.First().Field,
                        For = x.Key,
                        SubMessages = x.Select(e => new Message { Title = e.Text }).ToList(),
                    })
                    .ToList(),
            };

            var refusal = new ShiftEntityException(
                message,
                StatusCodes.Status400BadRequest,
                AuthFailure.Additional(AuthResultCode.InvalidRequest));

            return AuthEndpointResult<object>.Refused(refusal).ToHttp();
        }

        return await next(context);
    }

    internal static List<(string Member, string Field, string Text)> Check(object request, IServiceProvider services, ShiftAuthLocalizer texts)
    {
        var errors = new List<(string Member, string Field, string Text)>();

        foreach (PropertyDescriptor property in TypeDescriptor.GetProperties(request.GetType()))
        {
            var attributes = property.Attributes.OfType<ValidationAttribute>().ToList();

            if (attributes.Count == 0)
                continue;

            var value = property.GetValue(request);

            if (value is IValidationValueWrapper wrapper && !wrapper.TryGetValidationValue(out value))
                continue;

            var key = property.Attributes.OfType<DisplayAttribute>().FirstOrDefault()?.GetName() ?? property.Name;
            var field = texts[key].Value;

            var memberContext = new ValidationContext(request, services, null)
            {
                MemberName = property.Name,
                DisplayName = field,
            };

            var required = attributes.OfType<RequiredAttribute>().FirstOrDefault();

            if (required?.GetValidationResult(value, memberContext) is { } missing)
            {
                errors.Add((property.Name, field, TextOf(required, missing, value, field, texts)));

                continue;
            }

            foreach (var attribute in attributes.Where(x => x is not RequiredAttribute))
            {
                if (attribute.GetValidationResult(value, memberContext) is { } failed)
                    errors.Add((property.Name, field, TextOf(attribute, failed, value, field, texts)));
            }
        }

        if (errors.Count > 0)
            return errors;

        var context = new ValidationContext(request, services, null);
        var results = new List<ValidationResult>();

        var typeAttributes = TypeDescriptor.GetAttributes(request.GetType()).OfType<ValidationAttribute>();

        if (Validator.TryValidateValue(request, context, results, typeAttributes) && request is IValidatableObject validatable)
            results.AddRange(validatable.Validate(context).Where(x => x != ValidationResult.Success));

        foreach (var result in results)
        {
            var text = texts[result.ErrorMessage ?? ""].Value;

            foreach (var member in result.MemberNames.DefaultIfEmpty(""))
                errors.Add((member, member.Length == 0 ? "" : texts[member].Value, text));
        }

        return errors;
    }

    private static string TextOf(ValidationAttribute attribute, ValidationResult result, object? value, string field, ShiftAuthLocalizer texts)
    {
        // A text the host wrote on the attribute is the host's.
        if (attribute.ErrorMessage is not null || attribute.ErrorMessageResourceType is not null)
            return texts[result.ErrorMessage ?? ""];

        return attribute switch
        {
            RequiredAttribute => texts["{0} is required.", field],
            MaxLengthAttribute x when value is string => texts["{0} can be at most {1} characters long.", field, x.Length],
            MinLengthAttribute x when value is string => texts["{0} must be at least {1} characters long.", field, x.Length],
            StringLengthAttribute { MinimumLength: > 0 } x => texts["{0} must be between {1} and {2} characters long.", field, x.MinimumLength, x.MaximumLength],
            StringLengthAttribute x => texts["{0} can be at most {1} characters long.", field, x.MaximumLength],
            EmailAddressAttribute => texts["{0} is not a valid email address.", field],
            PhoneAttribute => texts["{0} is not a valid phone number.", field],
            RegularExpressionAttribute => texts["{0} is not valid.", field],
            RangeAttribute x => texts["{0} must be between {1} and {2}.", field, x.Minimum, x.Maximum],
            _ => texts[result.ErrorMessage ?? ""],
        };
    }
}
