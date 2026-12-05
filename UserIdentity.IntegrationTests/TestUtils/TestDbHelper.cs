using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using PolyzenKit.Common.Settings;
using PolyzenKit.Common.Utilities;
using PolyzenKit.Domain.Entities.RegisteredApps;
using PolyzenKit.Infrastructure.Security.Tokens;
using UserIdentity.Common.Enums;
using UserIdentity.Domain.AccountLimitEvents;
using UserIdentity.Domain.EmailChanges;
using UserIdentity.Domain.InviteCodes;
using UserIdentity.Domain.LoginTickets;
using UserIdentity.Domain.PasswordResets;
using UserIdentity.Domain.RefreshTokens;
using UserIdentity.Domain.StepUps;
using UserIdentity.Domain.UserRegisteredApps;
using UserIdentity.Domain.Users;
using UserIdentity.Domain.WaitLists;
using UserIdentity.Persistence;

namespace UserIdentity.IntegrationTests.TestUtils;

public sealed class TestDbHelper(
    IConfiguration configuration,
    AppDbContext appDbContext,
    UserManager<IdentityUser> userManager,
    RoleManager<IdentityRole> roleManager
)
{
    private readonly string _currentAppNameNormalized = "testapp";
    private readonly RoleSettings _roleSettings = configuration.GetSetting<RoleSettings>();
    private readonly AppDbContext _appDbContext = appDbContext;
    private readonly UserManager<IdentityUser> _userManager = userManager;
    private readonly RoleManager<IdentityRole> _roleManager = roleManager;
    private readonly TokenFactory _tokenFactory = new();

    public string DefaultRole => $"{_currentAppNameNormalized}{Separators.ServiceRole}{TestingWebAppFactory.DefaultRole}";
    public HashSet<string> AdminRoles =>
        [.. _roleSettings.AdminRoles.Split(',').Select(r => $"{_currentAppNameNormalized}{Separators.ServiceRole}{r.Trim()}")];

    #region IdentityUser Related
    public IdentityUser CreateIdentityUser()
    {
        DeleteIdentityUser(UserSettingHelper.UserId);

        var user = new IdentityUser
        {
            UserName = UserSettingHelper.UserName,
            PhoneNumber = UserSettingHelper.PhoneNumber,
            Id = UserSettingHelper.UserId,
            Email = UserSettingHelper.UserEmail,
            EmailConfirmed = true,
            NormalizedEmail = UserSettingHelper.UserEmail.ToUpperInvariant(),
            NormalizedUserName = UserSettingHelper.UserName.ToUpperInvariant(),
            ConcurrencyStamp = DateTime.Now.Ticks.ToString(CultureInfo.InvariantCulture),
        };

        user.PasswordHash = new PasswordHasher<IdentityUser>().HashPassword(user, UserSettingHelper.UserPassword);

        _appDbContext.Users.Add(user);
        _appDbContext.SaveChanges();

        return user;
    }

    public void UpdateIdentityUser(IdentityUser user)
    {
        _appDbContext.Users.Update(user);
        _appDbContext.SaveChanges();
    }

    public int CountIdentityUsers() => _appDbContext.Users.AsNoTracking().Count();

    public IdentityUser? GetIdentityUser(string userId) => _appDbContext.Users.FirstOrDefault(u => u.Id == userId);

    public IdentityUser? GetIdentityUserWithNoTracking(string userId) =>
        _appDbContext.Users.AsNoTracking().FirstOrDefault(u => u.Id == userId);

    public void DeleteIdentityUser(string userId)
    {
        var user = GetIdentityUser(userId);

        if (user != null)
        {
            _appDbContext.Users.Remove(user);
            _appDbContext.SaveChanges();
        }
    }

    #endregion

    #region IndentityRole Related
    public IdentityRole CreateIdentityRole(string roleName)
    {
        DeleteIdnetityRole(roleName);
        var role = new IdentityRole { Name = roleName, NormalizedName = roleName.ToUpperInvariant() };

        _appDbContext.Roles.Add(role);
        _appDbContext.SaveChanges();

        return role;
    }

    public void UpdateIdentityRole(IdentityRole role)
    {
        _appDbContext.Roles.Update(role);
        _appDbContext.SaveChanges();
    }

    public IdentityRole? GetIdentityRole(string roleName) => _appDbContext.Roles.FirstOrDefault(r => r.Name != null && r.Name == roleName);

    public void DeleteIdnetityRole(string roleName)
    {
        var role = GetIdentityRole(roleName);

        if (role != null)
        {
            _appDbContext.Remove(role);
            _appDbContext.SaveChanges();
        }
    }

    #endregion

    #region IdentityUserRole Related
    public IdentityUserRole<string> CreateIdentityUserRole(string roleName, string userId)
    {
        var existingRole = GetIdentityRole(roleName) ?? throw new ArgumentNullException(nameof(roleName));
        var existingUser = GetIdentityUser(userId) ?? throw new ArgumentNullException(nameof(userId));

        var userRole = new IdentityUserRole<string> { RoleId = existingRole.Id, UserId = existingUser.Id };

        _appDbContext.UserRoles.Add(userRole);
        _appDbContext.SaveChanges();

        return userRole;
    }

    public IdentityUserRole<string> ConfigureIdentityUserAsAdmin() => CreateIdentityUserRole(AdminRoles.First(), UserSettingHelper.UserId);

    public IdentityUserRole<string> ConfigureIdentityUserAsGlobalAdmin()
    {
        CreateIdentityRole(_roleSettings.GlobalAdminRole);
        return CreateIdentityUserRole(_roleSettings.GlobalAdminRole, UserSettingHelper.UserId);
    }

    public IdentityUserRole<string>? GetIdentityUserRole(string roleName, string userId)
    {
        var role = GetIdentityRole(roleName);
        if (role != null)
        {
            return _appDbContext.UserRoles.FirstOrDefault(ur => ur.UserId == userId && ur.RoleId == role.Id);
        }

        return null;
    }

    public void DeleteIdentityUserRole(string roleName, string userId)
    {
        var userRole = GetIdentityUserRole(roleName, userId);

        if (userRole != null)
        {
            _appDbContext.Remove(userRole);
            _appDbContext.SaveChanges();
        }
    }

    #endregion

    #region UserEntity Related
    public UserEntity CreateUserEntity()
    {
        DeleteUserEntity(UserSettingHelper.UserId);

        var user = new UserEntity
        {
            Id = UserSettingHelper.UserId.ToString(),
            FirstName = UserSettingHelper.FirstName,
            LastName = UserSettingHelper.LastName,
            CreatedBy = UserSettingHelper.UserId.ToString(),
            CreatedAt = DateTime.UtcNow,
            UpdatedBy = UserSettingHelper.UserId.ToString(),
            UpdatedAt = DateTime.UtcNow,
        };

        _appDbContext.AppUser.Add(user);
        _appDbContext.SaveChanges();

        CreateUserRegisteredApp(user.Id);

        return user;
    }

    public string CreateUserOfApp(string appName, string userName = "other.app.user")
    {
        var email = $"{userName}@example.com";
        var user = new IdentityUser
        {
            Id = Guid.CreateVersion7().ToString(),
            UserName = userName,
            NormalizedUserName = userName.ToUpperInvariant(),
            Email = email,
            NormalizedEmail = email.ToUpperInvariant(),
        };

        _appDbContext.Users.Add(user);
        _appDbContext.AppUser.Add(
            new UserEntity
            {
                Id = user.Id,
                FirstName = "Other",
                CreatedBy = user.Id,
                CreatedAt = DateTime.UtcNow,
                UpdatedBy = user.Id,
                UpdatedAt = DateTime.UtcNow,
            }
        );
        _appDbContext.SaveChanges();

        CreateUserRegisteredApp(user.Id, appName);

        return user.Id;
    }

    public UserEntity? GetUserEntity(string userId) => _appDbContext.AppUser.FirstOrDefault(x => x.Id == userId);

    public UserEntity? GetUserEntityWithNoTracking(string userId) =>
        _appDbContext.AppUser.AsNoTracking().FirstOrDefault(x => x.Id == userId);

    public void UpdateUserEntity(UserEntity user)
    {
        _appDbContext.AppUser.Update(user);
        _appDbContext.SaveChanges();
    }

    public void DeleteUserEntity(string userId)
    {
        var user = GetUserEntity(userId);

        if (user != null)
        {
            _appDbContext.AppUser.Remove(user);
            _appDbContext.SaveChanges();
        }
    }

    #endregion

    #region UserRegisteredAppEntity Related
    public UserRegisteredAppEntity CreateUserRegisteredApp(string userId, string? appName = null)
    {
        var app = _appDbContext.RegisteredApp.Single(a => a.AppName == (appName ?? _currentAppNameNormalized));

        var entity = new UserRegisteredAppEntity
        {
            UserId = userId,
            AppId = app.Id,
            CreatedBy = userId,
            CreatedAt = DateTime.UtcNow,
            UpdatedBy = userId,
            UpdatedAt = DateTime.UtcNow,
        };

        _appDbContext.UserRegisteredApp.Add(entity);
        _appDbContext.SaveChanges();

        return entity;
    }

    #endregion

    #region RefreshTokenEntity Related
    public RefreshTokenEntity CreateRefreshTokenEntity()
    {
        DeleteRefreshTokenEntity(UserSettingHelper.UserId);

        var refreshToken = new RefreshTokenEntity
        {
            Id = Guid.CreateVersion7(),
            UserId = UserSettingHelper.UserId.ToString(),
            AppId = _appDbContext.RegisteredApp.Single(a => a.AppName == _currentAppNameNormalized).Id,
            Token = RandomStrings.Generate(32),
            CreatedBy = UserSettingHelper.UserId.ToString(),
            CreatedAt = DateTime.UtcNow,
            UpdatedBy = UserSettingHelper.UserId.ToString(),
            UpdatedAt = DateTime.UtcNow,
        };

        _appDbContext.RefreshToken.Add(refreshToken);
        _appDbContext.SaveChanges();

        return refreshToken;
    }

    public RefreshTokenEntity CreateRefreshTokenEntity(string userId)
    {
        var refreshToken = new RefreshTokenEntity
        {
            Id = Guid.CreateVersion7(),
            UserId = userId,
            AppId = _appDbContext.RegisteredApp.Single(a => a.AppName == _currentAppNameNormalized).Id,
            Token = RandomStrings.Generate(32),
            Expires = DateTime.UtcNow.AddDays(1),
            CreatedBy = userId,
            CreatedAt = DateTime.UtcNow,
            UpdatedBy = userId,
            UpdatedAt = DateTime.UtcNow,
        };

        _appDbContext.RefreshToken.Add(refreshToken);
        _appDbContext.SaveChanges();

        return refreshToken;
    }

    public RefreshTokenEntity? GetRefreshTokenEntity(string userId) => _appDbContext.RefreshToken.FirstOrDefault(r => r.UserId == userId);

    public List<RefreshTokenEntity> GetRefreshTokenEntitiesWithNoTracking(string userId) =>
        [.. _appDbContext.RefreshToken.AsNoTracking().Where(r => r.UserId == userId)];

    public void ExpireRefreshTokenEntities(string userId)
    {
        foreach (var refreshToken in _appDbContext.RefreshToken.Where(r => r.UserId == userId))
            refreshToken.Expires = DateTime.UtcNow.AddMinutes(-1);

        _appDbContext.SaveChanges();
    }

    public void DeleteRefreshTokenEntity(string userId)
    {
        var refreshToken = GetRefreshTokenEntity(userId);

        if (refreshToken != null)
        {
            _appDbContext.RefreshToken.Remove(refreshToken);
            _appDbContext.SaveChanges();
        }
    }

    #endregion

    #region PasswordResetEntity Related
    public PasswordResetEntity CreatePasswordResetEntity(string resetRequestId, bool applied = false, DateTime? expires = null)
    {
        var entity = new PasswordResetEntity
        {
            Id = Guid.CreateVersion7(),
            RequestId = _tokenFactory.HashToken(resetRequestId),
            AppId = _appDbContext.RegisteredApp.Single(a => a.AppName == _currentAppNameNormalized).Id,
            UserId = UserSettingHelper.UserId,
            Expires = expires ?? DateTime.UtcNow.AddMinutes(15),
            Applied = applied,
            CreatedBy = UserSettingHelper.UserId,
            CreatedAt = DateTime.UtcNow,
            UpdatedBy = UserSettingHelper.UserId,
            UpdatedAt = DateTime.UtcNow,
        };

        _appDbContext.PasswordReset.Add(entity);
        _appDbContext.SaveChanges();

        return entity;
    }

    public int CountLoginTicketEntities(string userId) => _appDbContext.LoginTicket.AsNoTracking().Count(x => x.UserId == userId);

    public List<LoginTicketEntity> GetLoginTicketEntitiesWithNoTracking(string userId) =>
        [.. _appDbContext.LoginTicket.AsNoTracking().Where(x => x.UserId == userId)];

    public List<StepUpEntity> GetStepUpEntitiesWithNoTracking(string userId) =>
        [.. _appDbContext.StepUp.AsNoTracking().Where(x => x.UserId == userId)];

    public string CreateStepUpTicket(string userId, string appName = "TestApp")
    {
        var ticket = _tokenFactory.GenerateToken();

        _appDbContext.StepUp.Add(
            new StepUpEntity
            {
                Id = Guid.CreateVersion7(),
                UserId = userId,
                AppId = GetRegisteredAppEntityByAppName(appName).Id,
                Ticket = _tokenFactory.HashToken(ticket),
                Expires = DateTime.UtcNow.AddMinutes(5),
                CreatedBy = userId,
                CreatedAt = DateTime.UtcNow,
            }
        );
        _appDbContext.SaveChanges();

        return ticket;
    }

    public void ExpireStepUpEntities(string userId)
    {
        foreach (var stepUp in _appDbContext.StepUp.Where(x => x.UserId == userId))
            stepUp.Expires = DateTime.UtcNow.AddMinutes(-1);

        _appDbContext.SaveChanges();
    }

    public int CountPasswordResetEntities(string userId) => _appDbContext.PasswordReset.AsNoTracking().Count(x => x.UserId == userId);

    public PasswordResetEntity? GetPasswordResetEntityWithNoTracking(string userId) =>
        _appDbContext.PasswordReset.AsNoTracking().Where(x => x.UserId == userId).OrderByDescending(x => x.CreatedAt).FirstOrDefault();

    #endregion

    #region RegisteredAppEntity Related

    public RegisteredAppEntity GetRegisteredAppEntityByAppName(string appName)
    {
        return _appDbContext.RegisteredApp.Where(a => a.AppName == appName).SingleOrDefault()
            ?? throw new InvalidOperationException("No related registered app exists");
    }

    #endregion

    #region InviteCodeEntity Related
    public InviteCodeEntity CreateInviteCodeEntity(
        string userEmail,
        string appName,
        string? inviteCode = null,
        bool applied = false,
        string? role = null,
        DateTime? createdAt = null
    )
    {
        DeleteInviteCodeEntityByEmail(userEmail);

        var registeredApp = GetRegisteredAppEntityByAppName(appName);

        var entity = new InviteCodeEntity
        {
            InviteCode = inviteCode ?? RandomStrings.Generate(8).ToUpperInvariant(),
            UserEmail = userEmail,
            AppId = registeredApp.Id,
            Applied = applied,
            Role = role,
            CreatedBy = UserSettingHelper.UserId,
            CreatedAt = createdAt ?? DateTime.UtcNow,
            UpdatedBy = UserSettingHelper.UserId,
            UpdatedAt = DateTime.UtcNow,
            IsDeleted = false,
        };

        _appDbContext.InviteCode.Add(entity);
        _appDbContext.SaveChanges();

        return entity;
    }

    public InviteCodeEntity? GetInviteCodeEntity(long id) => _appDbContext.InviteCode.FirstOrDefault(x => x.Id == id);

    public InviteCodeEntity? GetInviteCodeEntityWithNoTracking(long id) =>
        _appDbContext.InviteCode.AsNoTracking().FirstOrDefault(x => x.Id == id);

    public InviteCodeEntity? GetInviteCodeEntityByEmail(string userEmail) =>
        _appDbContext.InviteCode.FirstOrDefault(x => x.UserEmail == userEmail);

    public void DeleteInviteCodeEntity(long id)
    {
        var entity = GetInviteCodeEntity(id);

        if (entity != null)
        {
            _appDbContext.InviteCode.Remove(entity);
            _appDbContext.SaveChanges();
        }
    }

    public void DeleteInviteCodeEntityByEmail(string userEmail)
    {
        var entity = GetInviteCodeEntityByEmail(userEmail);

        if (entity != null)
        {
            _appDbContext.InviteCode.Remove(entity);
            _appDbContext.SaveChanges();
        }
    }

    #endregion

    #region WaitListEntity Related
    public WaitListEntity CreateWaitListEntity(string userEmail, string appName)
    {
        DeleteWaitListEntityByEmail(userEmail);

        var registeredApp = GetRegisteredAppEntityByAppName(appName);

        var entity = new WaitListEntity
        {
            UserEmail = userEmail,
            AppId = registeredApp.Id,
            CreatedBy = UserSettingHelper.UserId,
            CreatedAt = DateTime.UtcNow,
            UpdatedBy = UserSettingHelper.UserId,
            UpdatedAt = DateTime.UtcNow,
            IsDeleted = false,
        };

        _appDbContext.WaitList.Add(entity);
        _appDbContext.SaveChanges();

        return entity;
    }

    public WaitListEntity? GetWaitListEntity(long id) => _appDbContext.WaitList.FirstOrDefault(x => x.Id == id);

    public WaitListEntity? GetWaitListEntityByEmail(string userEmail) =>
        _appDbContext.WaitList.FirstOrDefault(x => x.UserEmail == userEmail);

    public void DeleteWaitListEntity(long id)
    {
        var entity = GetWaitListEntity(id);

        if (entity != null)
        {
            _appDbContext.WaitList.Remove(entity);
            _appDbContext.SaveChanges();
        }
    }

    public void DeleteWaitListEntityByEmail(string userEmail)
    {
        var entity = GetWaitListEntityByEmail(userEmail);

        if (entity != null)
        {
            _appDbContext.WaitList.Remove(entity);
            _appDbContext.SaveChanges();
        }
    }

    #endregion

    #region Two-step sign-in Related

    public void SetTwoFactorMethod(string userId, TwoFactorMethod? method)
    {
        var userDetails = _appDbContext.AppUser.Single(x => x.Id == userId);
        userDetails.TwoFactorMethod = method;

        var user = _appDbContext.Users.Single(x => x.Id == userId);
        user.TwoFactorEnabled = method is not null;

        _appDbContext.SaveChanges();
    }

    public TwoFactorMethod? GetTwoFactorMethod(string userId) =>
        _appDbContext.AppUser.AsNoTracking().Single(x => x.Id == userId).TwoFactorMethod;

    public List<IdentityUserToken<string>> GetUserTokensWithNoTracking(string userId) =>
        [.. _appDbContext.UserTokens.AsNoTracking().Where(x => x.UserId == userId)];

    public int CountAccountLimitEvents(string userId, AccountLimitKind kind) =>
        _appDbContext.AccountLimitEvent.AsNoTracking().Count(x => x.UserId == userId && x.Kind == kind);

    public void CreateAccountLimitEvents(string userId, AccountLimitKind kind, int count)
    {
        _appDbContext.AccountLimitEvent.AddRange(
            Enumerable
                .Range(0, count)
                .Select(index => new AccountLimitEventEntity
                {
                    Id = Guid.CreateVersion7(),
                    UserId = userId,
                    Kind = kind,
                    CreatedAt = DateTime.UtcNow.AddMinutes(-index - 1),
                })
        );
        _appDbContext.SaveChanges();
    }

    public EmailChangeEntity? GetEmailChangeEntityWithNoTracking(string userId) =>
        _appDbContext.EmailChange.AsNoTracking().FirstOrDefault(x => x.UserId == userId);

    #endregion

    #region OutboxMessageEntity Related

    public int CountOutboxMessages() => _appDbContext.OutboxMessage.AsNoTracking().Count();

    #endregion

    #region  Helper Methods
    public bool? UpdateRoleClaim(string roleName, string scopeClaim)
    {
        var role = GetIdentityRole(roleName) ?? throw new ArgumentNullException(nameof(roleName));

        var roleClaim = new Claim(JwtCustomClaimNames.Scope, scopeClaim);

        var result = _roleManager.AddClaimAsync(role, roleClaim);

        return result.Result.Succeeded;
    }

    public List<string> GetRoleClaims(string roleName)
    {
        var role = GetIdentityRole(roleName) ?? throw new ArgumentNullException(nameof(roleName));

        return [.. _roleManager.GetClaimsAsync(role).Result.Select(c => c.Value)];
    }

    public void SeedDatabase()
    {
        var identityUser = CreateIdentityUser();
        CreateIdentityRole(DefaultRole);
        CreateIdentityUserRole(DefaultRole, identityUser.Id);
        CreateUserEntity();
        CreateRefreshTokenEntity();
    }
    #endregion
}
