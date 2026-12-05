using System.ComponentModel.DataAnnotations;

namespace UserIdentity.Application.Core.Tokens.Shared;

public sealed class RefreshTokenSettings : IValidatableObject
{
    [Range(1, int.MaxValue)]
    public required int ValidForSeconds { get; init; }

    [Range(1, int.MaxValue)]
    public required int SessionLifetimeSeconds { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (SessionLifetimeSeconds < ValidForSeconds)
            yield return new ValidationResult(
                $"The {nameof(SessionLifetimeSeconds)} field must be at least {nameof(ValidForSeconds)}.",
                [nameof(SessionLifetimeSeconds)]
            );
    }
}
