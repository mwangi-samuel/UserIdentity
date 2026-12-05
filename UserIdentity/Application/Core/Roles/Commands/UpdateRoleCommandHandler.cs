using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using PolyzenKit.Application.Core;
using PolyzenKit.Application.Core.Interfaces;
using PolyzenKit.Common.Exceptions;
using PolyzenKit.Common.Extensions;
using PolyzenKit.Common.Settings;
using PolyzenKit.Domain.Entities;
using UserIdentity.Application.Core.Roles.Shared;
using UserIdentity.Application.Core.Roles.ViewModels;
using UserIdentity.Common.Errors;
using UserIdentity.Domain.Roles;
using UserIdentity.Persistence.Repositories.InviteCodes;

namespace UserIdentity.Application.Core.Roles.Commands;

public record UpdateRoleCommand : RoleInput, IBaseCommand
{
    [JsonIgnore]
    public string RoleId { get; internal set; } = string.Empty;

    [JsonIgnore]
    public string? AppName { get; internal set; }
}

public class UpdateRoleCommandHandler(
    RoleManager<IdentityRole> roleManager,
    IInviteCodeRepository inviteCodeRepository,
    IOptions<RoleSettings> roleSettingsOptions,
    TimeProvider timeProvider
) : IUpdateItemCommandHandler<UpdateRoleCommand, RoleViewModel>
{
    private readonly RoleSettings _roleSettings = roleSettingsOptions.Value;
    private readonly RoleManager<IdentityRole> _roleManager = roleManager;
    private readonly IInviteCodeRepository _inviteCodeRepository = inviteCodeRepository;
    private readonly TimeProvider _timeProvider = timeProvider;

    public async Task<RoleViewModel> UpdateItemAsync(
        UpdateRoleCommand command,
        string userId,
        CancellationToken cancellationToken = default
    )
    {
        var role = await AppRoleNames.GetAppRoleAsync(_roleManager, command.RoleId, command.AppName);

        var roleName = command.RoleName.TrimAndLowerInvariant();

        if (command.AppName is not null && !AppRoleNames.IsAppRole(roleName, command.AppName))
            throw new InvalidDataException(ErrorMessages.Roles.NameOutsideApp(AppRoleNames.Prefix(command.AppName)));

        if (command.AppName is not null)
        {
            var isAdminRole = AppRoleNames.IsAppAdminRole(role.Name, command.AppName, _roleSettings);
            var becomesAdminRole = AppRoleNames.IsAppAdminRole(roleName, command.AppName, _roleSettings);

            if (isAdminRole || becomesAdminRole)
                throw new IllegalOperationException(ErrorMessages.Roles.AdminRoleNotManaged);
        }

        var unusedInviteCodes = await _inviteCodeRepository.GetUnusedEntityItemsByRoleAsync(role.Name!, cancellationToken);

        foreach (var inviteCode in unusedInviteCodes)
        {
            inviteCode.Role = roleName;
            inviteCode.UpdateEntityAuditFields(userId, _timeProvider.GetUtcNow().UtcDateTime);

            _inviteCodeRepository.UpdateEntityItem(inviteCode);
        }

        role.Name = roleName;

        var updateRoleResult = await _roleManager.UpdateAsync(role);

        if (!updateRoleResult.Succeeded)
            throw new RecordUpdateException($"Role {command.RoleId} wasn't updated");

        return new RoleViewModel
        {
            Role = new RoleDto { Id = role.Id, Name = role.Name },
        };
    }
}
