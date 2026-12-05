using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using PolyzenKit.Application.Core;
using PolyzenKit.Application.Core.Interfaces;
using PolyzenKit.Application.Core.RegisteredApps.Queries;
using PolyzenKit.Application.Core.RegisteredApps.ViewModels;
using PolyzenKit.Application.Interfaces;
using PolyzenKit.Persistence.Repositories;
using UserIdentity.Application.Core.Tokens.Shared;
using UserIdentity.Application.Core.Tokens.ViewModels;
using UserIdentity.Application.Core.TwoFactor.Queries;
using UserIdentity.Application.Core.TwoFactor.ViewModels;
using UserIdentity.Application.Core.Users.Shared;
using UserIdentity.Domain.RefreshTokens;
using UserIdentity.Persistence.Repositories.RefreshTokens;

namespace UserIdentity.Application.Core.Tokens.Commands;

public record ExchangeRefreshTokenCommand : IBaseCommand
{
    [Required]
    public string AccessToken { get; init; } = null!;

    [Required]
    public string RefreshToken { get; init; } = null!;

    [JsonIgnore]
    public RequestContext RequestContext { get; internal set; } = new();
}

public class ExchangeRefreshTokenCommandHandler(
    IOptions<RefreshTokenSettings> refreshTokenSettingsOptions,
    IJwtTokenHandler jwtTokenHandler,
    ITokenFactory tokenFactory,
    IUnitOfWork unitOfWork,
    IRefreshTokenRepository refreshTokenRepository,
    TimeProvider timeProvider,
    UserManager<IdentityUser> userManager,
    IGetItemQueryHandler<GetRegisteredAppQuery, RegisteredAppViewModel> getRegisteredAppHandler,
    IGetItemQueryHandler<GetTwoFactorStatusQuery, TwoFactorStatusViewModel> getTwoFactorStatusQueryHandler,
    ICreateItemCommandHandler<CreateAccessTokenCommand, AccessTokenViewModel> createAccessTokenCommandHandler
)
    : BaseAuditableItemCommandHandler<Guid, RefreshTokenEntity, IRefreshTokenRepository>(unitOfWork, refreshTokenRepository, timeProvider),
        IUpdateItemCommandHandler<ExchangeRefreshTokenCommand, ExchangeRefreshTokenViewModel>
{
    private readonly RefreshTokenSettings _refreshTokenSettings = refreshTokenSettingsOptions.Value;
    private readonly IJwtTokenHandler _jwtTokenHandler = jwtTokenHandler;
    private readonly ITokenFactory _tokenFactory = tokenFactory;
    private readonly UserManager<IdentityUser> _userManager = userManager;
    private readonly IGetItemQueryHandler<GetRegisteredAppQuery, RegisteredAppViewModel> _getRegisteredAppHandler = getRegisteredAppHandler;

    private readonly IGetItemQueryHandler<GetTwoFactorStatusQuery, TwoFactorStatusViewModel> _getTwoFactorStatusQueryHandler =
        getTwoFactorStatusQueryHandler;

    private readonly ICreateItemCommandHandler<CreateAccessTokenCommand, AccessTokenViewModel> _createAccessTokenCommandHandler =
        createAccessTokenCommandHandler;

    public async Task<ExchangeRefreshTokenViewModel> UpdateItemAsync(
        ExchangeRefreshTokenCommand command,
        string userId,
        CancellationToken cancellationToken = default
    )
    {
        // The access token being exchanged is expected to have expired, so only its signature and claims are validated
        var tokenValidationResult = await _jwtTokenHandler.ValidateTokenAsync(command.AccessToken, validateLifetime: false);

        var tokenUserId = _jwtTokenHandler.ResolveTokenValue<string?>(tokenValidationResult, JwtRegisteredClaimNames.Sub);
        var azp = _jwtTokenHandler.ResolveTokenValue<string?>(tokenValidationResult, JwtRegisteredClaimNames.Azp);
        var sessionId = _jwtTokenHandler.ResolveTokenValue<string?>(tokenValidationResult, JwtRegisteredClaimNames.Sid);

        if (tokenUserId == null || azp == null)
            throw new SecurityTokenException("Invalid access token provided");

        var requestRefreshTokenHash = _tokenFactory.HashToken(command.RefreshToken);

        var existing = await Repository.GetEntityForAppAsync(tokenUserId, requestRefreshTokenHash, azp, cancellationToken);

        if (existing is null)
        {
            var reusedSession = Guid.TryParse(sessionId, out var reusedSessionId)
                ? await Repository.GetEntityAsync(tokenUserId, reusedSessionId, cancellationToken)
                : null;

            if (reusedSession is not null)
                await RemoveRefreshTokenAsync(reusedSession, cancellationToken);

            throw new SecurityTokenException("Invalid refresh token provided");
        }

        (var existingEntity, var isForApp) = existing.Value;

        if (existingEntity.Expires <= TimeProvider.GetUtcNow().UtcDateTime)
        {
            await RemoveRefreshTokenAsync(existingEntity, cancellationToken);

            throw new SecurityTokenException("Expired refresh token provided");
        }

        if (!isForApp)
        {
            await RemoveRefreshTokenAsync(existingEntity, cancellationToken);

            throw new SecurityTokenException("Invalid refresh token provided");
        }

        var registeredAppViewModel = await _getRegisteredAppHandler.GetItemAsync(
            new GetRegisteredAppQuery { AppName = azp },
            cancellationToken
        );
        var registeredApp = registeredAppViewModel.RegisteredApp;

        var twoFactorStatus = await _getTwoFactorStatusQueryHandler.GetItemAsync(
            new GetTwoFactorStatusQuery(tokenUserId, registeredApp),
            cancellationToken
        );

        if (twoFactorStatus.Required && twoFactorStatus.Method is null)
        {
            await RemoveRefreshTokenAsync(existingEntity, cancellationToken);

            throw new SecurityTokenException("Two-step sign-in is required and not set up");
        }

        var user = await _userManager.FindByIdAsync(tokenUserId) ?? throw new SecurityTokenException("Invalid access token provided");

        var accessToken = await _createAccessTokenCommandHandler.CreateItemAsync(
            new CreateAccessTokenCommand(tokenUserId, user.UserName!, azp, existingEntity.Id),
            tokenUserId,
            cancellationToken
        );

        var updateRefreshToken = _tokenFactory.GenerateToken();
        var now = TimeProvider.GetUtcNow().UtcDateTime;

        existingEntity.Token = _tokenFactory.HashToken(updateRefreshToken);
        existingEntity.Expires = new[]
        {
            now.AddSeconds(_refreshTokenSettings.ValidForSeconds),
            (existingEntity.CreatedAt ?? now).AddSeconds(_refreshTokenSettings.SessionLifetimeSeconds),
        }.Min();
        existingEntity.IpAddress = command.RequestContext.IpAddress;
        existingEntity.Device = command.RequestContext.Device;
        existingEntity.Version = Guid.NewGuid();

        await UpdateEntityItemAsync(existingEntity, tokenUserId, cancellationToken);

        return new ExchangeRefreshTokenViewModel
        {
            UserToken = new UserTokenDto { AccessToken = accessToken.AccessToken, RefreshToken = updateRefreshToken },
        };
    }

    private async Task RemoveRefreshTokenAsync(RefreshTokenEntity refreshTokenEntity, CancellationToken cancellationToken)
    {
        Repository.RemoveEntityItem(refreshTokenEntity);

        await UnitOfWork.SaveChangesAsync(cancellationToken);
    }
}
