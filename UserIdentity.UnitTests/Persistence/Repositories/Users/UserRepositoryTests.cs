using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PolyzenKit.Common.Utilities;
using PolyzenKit.Domain.Entities.RegisteredApps;
using UserIdentity.Domain.AppSignInSettings;
using UserIdentity.Domain.UserRegisteredApps;
using UserIdentity.Domain.Users;
using UserIdentity.Persistence;
using UserIdentity.Persistence.Repositories.Users;
using Xunit;

namespace UserIdentity.UnitTests.Persistence.Repositories.Users;

public class UserRepositoryTests
{
    [Fact]
    public async Task CreateEntityItem_Persists_User()
    {
        // Arrange
        var context = AppDbContextTestFactory.GetAppDbContext();
        var repository = new UserRepository(context);
        var newUser = BuildUser();

        // Act
        repository.CreateEntityItem(newUser);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        // Assert
        var saved = await context.AppUser.SingleOrDefaultAsync(
            x => x.Id == newUser.Id,
            cancellationToken: TestContext.Current.CancellationToken
        );
        Assert.Equal(newUser.FirstName, saved!.FirstName);
    }

    [Fact]
    public async Task GetEntityItemAsync_Returns_User_When_Found()
    {
        // Arrange
        var context = AppDbContextTestFactory.GetAppDbContext();
        var repository = new UserRepository(context);
        var newUser = BuildUser();

        context.AppUser.Add(newUser);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        // Act
        var result = await repository.GetEntityItemAsync(newUser.Id, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(newUser.Id, result.Id);
    }

    [Fact]
    public async Task UpdateEntityItem_Updates_User()
    {
        // Arrange
        var context = AppDbContextTestFactory.GetAppDbContext();
        var repository = new UserRepository(context);
        var newUser = BuildUser();

        context.AppUser.Add(newUser);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        newUser.FirstName = "Updated";

        // Act
        repository.UpdateEntityItem(newUser);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        // Assert
        var saved = await context.AppUser.SingleAsync(x => x.Id == newUser.Id, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("Updated", saved.FirstName);
    }

    [Fact]
    public async Task GetUnconfirmedEntityItemsCreatedBeforeAsync_Returns_Only_Old_Users_Who_Never_Finished_Signing_Up()
    {
        // Arrange
        var now = DateTime.UtcNow;
        var context = AppDbContextTestFactory.GetAppDbContext();
        var oldUnconfirmed = BuildUser();
        var oldActivated = BuildUser();
        var freshUnconfirmed = BuildUser();
        oldUnconfirmed.CreatedAt = now.AddDays(-40);
        oldActivated.CreatedAt = now.AddDays(-40);
        oldActivated.ActivatedAt = now.AddDays(-39);
        freshUnconfirmed.CreatedAt = now;

        context.AppUser.AddRange(oldUnconfirmed, oldActivated, freshUnconfirmed);
        context.Users.AddRange(
            new IdentityUser { Id = oldUnconfirmed.Id, EmailConfirmed = false },
            new IdentityUser { Id = oldActivated.Id, EmailConfirmed = false },
            new IdentityUser { Id = freshUnconfirmed.Id, EmailConfirmed = false }
        );
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var repository = new UserRepository(context);

        // Act
        var result = await repository.GetUnconfirmedEntityItemsCreatedBeforeAsync(
            now.AddDays(-30),
            10,
            TestContext.Current.CancellationToken
        );

        // Assert
        var userIds = result.Select(e => e.Id);
        Assert.Equal([oldUnconfirmed.Id], userIds);
    }

    [Fact]
    public async Task GetUnconfirmedEntityItemsCreatedBeforeAsync_Leaves_Out_Users_Of_An_App_That_Does_Not_Require_Confirmation()
    {
        // Arrange
        var createdAt = DateTime.UtcNow.AddDays(-40);
        var context = AppDbContextTestFactory.GetAppDbContext();
        var confirmingApp = BuildApp(1, "ConfirmingApp");
        var openApp = BuildApp(2, "OpenApp");
        var unsetApp = BuildApp(3, "UnsetApp");
        var unsetAppUser = BuildUser();
        var confirmingAppUser = BuildUser();
        var openAppUser = BuildUser();
        var bothAppsUser = BuildUser();

        foreach (var user in new[] { confirmingAppUser, openAppUser, bothAppsUser, unsetAppUser })
        {
            user.CreatedAt = createdAt;
            context.AppUser.Add(user);
            context.Users.Add(new IdentityUser { Id = user.Id });
        }

        context.RegisteredApp.AddRange(confirmingApp, openApp, unsetApp);
        context.AppSignInSettings.AddRange(
            new AppSignInSettingsEntity { AppId = confirmingApp.Id, RequireConfirmedAccount = true },
            new AppSignInSettingsEntity { AppId = openApp.Id, RequireConfirmedAccount = false }
        );
        context.UserRegisteredApp.AddRange(
            new UserRegisteredAppEntity { UserId = confirmingAppUser.Id, AppId = confirmingApp.Id },
            new UserRegisteredAppEntity { UserId = openAppUser.Id, AppId = openApp.Id },
            new UserRegisteredAppEntity { UserId = bothAppsUser.Id, AppId = confirmingApp.Id },
            new UserRegisteredAppEntity { UserId = bothAppsUser.Id, AppId = openApp.Id },
            new UserRegisteredAppEntity { UserId = unsetAppUser.Id, AppId = unsetApp.Id }
        );
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var repository = new UserRepository(context);

        // Act
        var result = await repository.GetUnconfirmedEntityItemsCreatedBeforeAsync(
            DateTime.UtcNow.AddDays(-30),
            10,
            TestContext.Current.CancellationToken
        );

        // Assert
        var userIds = result.Select(e => e.Id);
        Assert.Equal([confirmingAppUser.Id], userIds);
    }

    [Fact]
    public async Task GetUserDtoAsync_Joins_The_Identity_User_And_Its_Details()
    {
        // Arrange
        var context = AppDbContextTestFactory.GetAppDbContext();
        var (user, details) = await SeedUserAsync(context, "TestApp");

        // Act
        var dto = await new UserRepository(context).GetUserDtoAsync(user.Id, "TestApp", TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(dto);
        Assert.Equal(user.Id, dto.Id);
        Assert.Equal(user.UserName, dto.UserName);
        Assert.Equal(user.Email, dto.Email);
        Assert.Equal(user.PhoneNumber, dto.PhoneNumber);
        Assert.Equal(details.FirstName, dto.FirstName);
        Assert.Equal(details.LastName, dto.LastName);
        Assert.Equal(details.CreatedBy, dto.CreatedBy);
        Assert.Equal(details.CreatedAt, dto.CreatedAt);
    }

    [Fact]
    public async Task GetUserDtoAsync_For_A_Deleted_App_Returns_Null()
    {
        // Arrange
        var context = AppDbContextTestFactory.GetAppDbContext();
        var (user, _) = await SeedUserAsync(context, "TestApp", appDeleted: true);

        // Act
        var dto = await new UserRepository(context).GetUserDtoAsync(user.Id, "TestApp", TestContext.Current.CancellationToken);

        // Assert
        Assert.Null(dto);
    }

    [Fact]
    public async Task GetUserDtoAsync_For_An_Unknown_User_Returns_Null()
    {
        // Arrange
        var context = AppDbContextTestFactory.GetAppDbContext();

        // Act
        var dto = await new UserRepository(context).GetUserDtoAsync(Guid.NewGuid().ToString(), null, TestContext.Current.CancellationToken);

        // Assert
        Assert.Null(dto);
    }

    private static async Task<(IdentityUser User, UserEntity Details)> SeedUserAsync(
        AppDbContext context,
        string appName,
        bool appDeleted = false
    )
    {
        var user = new IdentityUser
        {
            Id = Guid.NewGuid().ToString(),
            UserName = "test.user",
            Email = "test.user@example.com",
            PhoneNumber = "0712345678",
        };
        var details = BuildUser();
        details.Id = user.Id;
        details.CreatedBy = user.Id;
        details.CreatedAt = DateTime.UtcNow;

        var app = new RegisteredAppEntity
        {
            Id = 1,
            AppName = appName,
            AppSecretKey = "secret-key",
            BaseUrl = "https://app.test",
            IsDeleted = appDeleted,
        };

        context.Users.Add(user);
        context.AppUser.Add(details);
        context.RegisteredApp.Add(app);
        context.UserRegisteredApp.Add(new UserRegisteredAppEntity { UserId = user.Id, AppId = app.Id });
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        return (user, details);
    }

    private static RegisteredAppEntity BuildApp(int id, string appName) =>
        new()
        {
            Id = id,
            AppName = appName,
            BaseUrl = "https://app.test",
        };

    private static UserEntity BuildUser()
    {
        return new UserEntity
        {
            Id = Guid.NewGuid().ToString(),
            FirstName = RandomStrings.Generate(12),
            LastName = RandomStrings.Generate(8),
        };
    }
}
