using PolyzenKit.Application.Core;
using PolyzenKit.Application.Core.Interfaces;
using PolyzenKit.Application.Interfaces;
using PolyzenKit.Common.Exceptions;
using PolyzenKit.Persistence.Repositories;
using UserIdentity.Application.Core.TwoFactor.ViewModels;
using UserIdentity.Common.Errors;
using UserIdentity.Domain.StepUps;
using UserIdentity.Persistence.Repositories.StepUps;

namespace UserIdentity.Application.Core.TwoFactor.Queries;

public record GetStepUpQuery(string? Ticket, string UserId, int AppId) : IBaseQuery;

public class GetStepUpQueryHandler(ITokenFactory tokenFactory, IStepUpRepository stepUpRepository, TimeProvider timeProvider)
    : IGetItemQueryHandler<GetStepUpQuery, StepUpViewModel>
{
    private readonly ITokenFactory _tokenFactory = tokenFactory;
    private readonly IStepUpRepository _stepUpRepository = stepUpRepository;
    private readonly TimeProvider _timeProvider = timeProvider;

    public async Task<StepUpViewModel> GetItemAsync(GetStepUpQuery query, CancellationToken cancellationToken = default)
    {
        var stepUp =
            (
                string.IsNullOrWhiteSpace(query.Ticket)
                    ? null
                    : await _stepUpRepository.GetEntityByAlternateIdAsync(
                        new StepUpEntity { Ticket = _tokenFactory.HashToken(query.Ticket), AppId = query.AppId },
                        QueryCondition.MayOrMayNotExist,
                        cancellationToken
                    )
            ) ?? throw new IllegalOperationException(ErrorMessages.TwoFactor.ConfirmFirst);
        var isOtherUsers = stepUp.UserId != query.UserId;
        var isExpired = stepUp.Expires <= _timeProvider.GetUtcNow().UtcDateTime;

        if (isOtherUsers || isExpired)
            throw new IllegalOperationException(ErrorMessages.TwoFactor.ConfirmFirst);

        return new StepUpViewModel { Ticket = query.Ticket!, ExpiresAt = stepUp.Expires };
    }
}
