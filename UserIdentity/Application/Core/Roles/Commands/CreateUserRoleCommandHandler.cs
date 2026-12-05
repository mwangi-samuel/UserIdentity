using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using PolyzenKit.Application.Core;
using PolyzenKit.Application.Core.Interfaces;
using PolyzenKit.Common.Exceptions;
using PolyzenKit.Common.Settings;
using UserIdentity.Application.Core.Roles.Queries;
using UserIdentity.Application.Core.Roles.Shared;
using UserIdentity.Application.Core.Roles.ViewModels;
using UserIdentity.Application.Core.TwoFactor.Queries;
using UserIdentity.Application.Core.TwoFactor.ViewModels;
using UserIdentity.Common.Errors;
using UserIdentity.Persistence.Repositories.UserRegisteredApps;

namespace UserIdentity.Application.Core.Roles.Commands;

public record CreateUserRoleCommand : IBaseCommand
{
    [Required]
    public string UserId { get; init; } = null!;

    [Required]
    public string RoleId { get; init; } = null!;

    [JsonIgnore]
    public string? AppName { get; internal set; }

    [JsonIgnore]
    public int ChangerAppId { get; internal set; }

    public string? Ticket { get; init; }
}

public class CreateUserRoleCommandHandler(
    RoleManager<IdentityRole> roleManager,
    UserManager<IdentityUser> userManager,
    IUserRegisteredAppRepository userRegisteredAppRepository,
    IGetItemsQueryHandler<GetUserRolesQuery, UserRolesViewModel> getUserRolesQueryHandler,
    IOptions<RoleSettings> roleSettingsOptions,
    IGetItemQueryHandler<GetStepUpQuery, StepUpViewModel> getStepUpQueryHandler
) : ICreateItemCommandHandler<CreateUserRoleCommand, UserRolesViewModel>
{
    private readonly IGetItemQueryHandler<GetStepUpQuery, StepUpViewModel> _getStepUpQueryHandler = getStepUpQueryHandler;
    private readonly RoleSettings _roleSettings = roleSettingsOptions.Value;
    private readonly RoleManager<IdentityRole> _roleManager = roleManager;
    private readonly UserManager<IdentityUser> _userManager = userManager;
    private readonly IUserRegisteredAppRepository _userRegisteredAppRepository = userRegisteredAppRepository;
    private readonly IGetItemsQueryHandler<GetUserRolesQuery, UserRolesViewModel> _getUserRolesQueryHandler = getUserRolesQueryHandler;

    public async Task<UserRolesViewModel> CreateItemAsync(
        CreateUserRoleCommand command,
        string userId,
        CancellationToken cancellationToken = default
    )
    {
        var user = await _userManager.FindByIdAsync(command.UserId) ?? throw NoRecordException.ForIdentifier(command.UserId);

        if (command.AppName is not null)
        {
            var isRegisteredForApp = await _userRegisteredAppRepository.IsUserRegisteredForAppAsync(
                command.UserId,
                command.AppName,
                cancellationToken
            );

            if (!isRegisteredForApp)
                throw NoRecordException.ForIdentifier(command.UserId);
        }

        var role = await AppRoleNames.GetAppRoleAsync(_roleManager, command.RoleId, command.AppName);

        if (command.AppName is not null && AppRoleNames.IsAppAdminRole(role.Name, command.AppName, _roleSettings))
            throw new IllegalOperationException(ErrorMessages.Roles.AdminRoleNotManaged);

        await _getStepUpQueryHandler.GetItemAsync(new GetStepUpQuery(command.Ticket, userId, command.ChangerAppId), cancellationToken);

        var userRoleExists = await _userManager.IsInRoleAsync(user, role.Name!);

        if (userRoleExists)
            throw RecordExistsException.ForIdentifier(command.RoleId);

        var resultUserRole = await _userManager.AddToRoleAsync(user, role.Name!);

        if (!resultUserRole.Succeeded)
            throw new RecordCreationException($"Role {command.RoleId} wasn't added to user {command.UserId}");

        var resolvedRoles = await _getUserRolesQueryHandler.GetItemsAsync(
            new GetUserRolesQuery { UserId = command.UserId, AppName = command.AppName },
            cancellationToken
        );

        return resolvedRoles;
    }
}
