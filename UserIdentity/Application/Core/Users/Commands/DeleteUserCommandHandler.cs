using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using PolyzenKit.Application.Core;
using PolyzenKit.Application.Core.Interfaces;
using PolyzenKit.Application.Core.Messages.Commands;
using PolyzenKit.Application.Core.Messages.ViewModels;
using PolyzenKit.Common.Exceptions;
using PolyzenKit.Common.Extensions;
using PolyzenKit.Common.Settings;
using PolyzenKit.Domain.Entities.RegisteredApps;
using PolyzenKit.Persistence.Repositories;
using UserIdentity.Application.Core.AccountLimits.ViewModels;
using UserIdentity.Application.Core.TwoFactor.Queries;
using UserIdentity.Application.Core.TwoFactor.ViewModels;
using UserIdentity.Application.Core.Users.Shared;
using UserIdentity.Common.Errors;
using UserIdentity.Persistence.Repositories.InviteCodes;
using UserIdentity.Persistence.Repositories.UserRegisteredApps;
using UserIdentity.Persistence.Repositories.Users;
using UserIdentity.Persistence.Repositories.WaitLists;

namespace UserIdentity.Application.Core.Users.Commands;

public record DeleteUserCommand : IBaseCommand
{
    [JsonIgnore]
    public string UserId { get; internal set; } = string.Empty;

    [JsonIgnore]
    public RegisteredAppDto RegisteredApp { get; internal set; } = null!;

    [JsonIgnore]
    public UserChanger Changer { get; internal set; } = null!;

    [JsonIgnore]
    public int ChangerAppId { get; internal set; }

    [JsonIgnore]
    public RequestContext RequestContext { get; internal set; } = new();

    public string? Password { get; init; }

    public string? Ticket { get; init; }
}

public class DeleteUserCommandHandler(
    IOptions<RoleSettings> roleSettingsOptions,
    UserManager<IdentityUser> userManager,
    IUnitOfWork unitOfWork,
    IUserRepository userRepository,
    IUserRegisteredAppRepository userRegisteredAppRepository,
    IInviteCodeRepository inviteCodeRepository,
    IWaitListRepository waitListRepository,
    IGetItemQueryHandler<GetStepUpQuery, StepUpViewModel> getStepUpQueryHandler,
    ICreateItemCommandHandler<RecordFailedSignInCommand, AccountLimitViewModel> recordFailedSignInCommandHandler,
    ICreateItemCommandHandler<CreateOutboxMessageCommand, OutboxMessageViewModel> createOutboxMessageCommandHandler,
    TimeProvider timeProvider
) : IDeleteItemCommandHandler<DeleteUserCommand, DeleteRecordViewModel>
{
    private readonly RoleSettings _roleSettings = roleSettingsOptions.Value;
    private readonly UserManager<IdentityUser> _userManager = userManager;
    private readonly IUnitOfWork _unitOfWork = unitOfWork;
    private readonly IUserRepository _userRepository = userRepository;
    private readonly IUserRegisteredAppRepository _userRegisteredAppRepository = userRegisteredAppRepository;
    private readonly IInviteCodeRepository _inviteCodeRepository = inviteCodeRepository;
    private readonly IWaitListRepository _waitListRepository = waitListRepository;
    private readonly IGetItemQueryHandler<GetStepUpQuery, StepUpViewModel> _getStepUpQueryHandler = getStepUpQueryHandler;
    private readonly ICreateItemCommandHandler<RecordFailedSignInCommand, AccountLimitViewModel> _recordFailedSignInCommandHandler =
        recordFailedSignInCommandHandler;
    private readonly ICreateItemCommandHandler<CreateOutboxMessageCommand, OutboxMessageViewModel> _createOutboxMessageCommandHandler =
        createOutboxMessageCommandHandler;
    private readonly TimeProvider _timeProvider = timeProvider;

    public async Task<DeleteRecordViewModel> DeleteItemAsync(
        DeleteUserCommand command,
        string userId,
        CancellationToken cancellationToken = default
    )
    {
        var appName = command.RegisteredApp.AppName;
        var existingUser = await _userManager.FindByIdAsync(command.UserId);

        var user = await UserChangeAccess.EnsureAllowedAsync(
            _userManager,
            _userRegisteredAppRepository,
            _roleSettings,
            existingUser,
            command.UserId,
            appName,
            command.Changer,
            cancellationToken
        );

        var now = _timeProvider.GetUtcNow().UtcDateTime;

        if (command.Changer.IsUser(user.Id))
        {
            if (string.IsNullOrWhiteSpace(command.Password))
                throw new InvalidDataException(ErrorMessages.Users.PasswordRequiredToDeleteAccount);

            await PasswordCheck.EnsureAsync(_userManager, _recordFailedSignInCommandHandler, user, command.Password, cancellationToken);
        }
        else
            await _getStepUpQueryHandler.GetItemAsync(
                new GetStepUpQuery(command.Ticket, command.Changer.UserId, command.ChangerAppId),
                cancellationToken
            );

        var globalAdminRole = _roleSettings.GlobalAdminRole.TrimAndLowerInvariant();

        var isGlobalAdmin = await _userManager.IsInRoleAsync(user, globalAdminRole);

        if (isGlobalAdmin)
        {
            var globalAdmins = await _userManager.GetUsersInRoleAsync(globalAdminRole);

            if (globalAdmins.Count == 1)
                throw new IllegalOperationException(ErrorMessages.Users.LastGlobalAdmin);
        }

        var userDetails = await _userRepository.GetEntityItemAsync(user.Id, cancellationToken);

        await _unitOfWork.BeginTransactionAsync(cancellationToken);

        try
        {
            await _inviteCodeRepository.DeleteEntityItemsForUserAsync(user.Id, cancellationToken);
            await _waitListRepository.DeleteEntityItemsForUserAsync(user.Id, cancellationToken);

            var accountDeletionNotice = UserMessages.AccountDeletion(
                user,
                userDetails,
                appName,
                command.Changer.NoticeContext(user.Id, command.RequestContext),
                now
            );

            await _createOutboxMessageCommandHandler.CreateItemAsync(
                new CreateOutboxMessageCommand(UserMessages.UserDeleted, accountDeletionNotice),
                userId,
                cancellationToken
            );

            await _unitOfWork.SaveChangesAsync(cancellationToken);

            var deleteResult = await _userManager.DeleteAsync(user);
            IdentityResults.EnsureSucceeded(deleteResult);

            await _unitOfWork.CommitTransactionAsync(cancellationToken);
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync(CancellationToken.None);
            throw;
        }

        return new DeleteRecordViewModel();
    }
}
