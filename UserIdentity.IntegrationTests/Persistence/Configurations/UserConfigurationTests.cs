using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UserIdentity.IntegrationTests.TestUtils;
using UserIdentity.Persistence;
using Xunit;

namespace UserIdentity.IntegrationTests.Persistence.Configurations;

public class UserConfigurationTests(TestingWebAppFactory testingWebAppFactory, ITestOutputHelper outputHelper)
    : BaseIntegrationTests(testingWebAppFactory, outputHelper)
{
    private readonly TestingWebAppFactory _testingWebAppFactory = testingWebAppFactory;

    [Fact]
    public async Task Deleting_An_Identity_User_Removes_Its_Details_App_Links_Refresh_Tokens_And_Reset_Requests()
    {
        // Arrange
        TestDbHelper.SeedDatabase();
        TestDbHelper.CreatePasswordResetEntity("reset-request-id");

        using var scope = _testingWebAppFactory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var userId = UserSettingHelper.UserId;

        var hadDetails = await context.AppUser.AnyAsync(details => details.Id == userId, TestContext.Current.CancellationToken);
        var hadAppLinks = await context.UserRegisteredApp.AnyAsync(
            registration => registration.UserId == userId,
            TestContext.Current.CancellationToken
        );
        var hadRefreshTokens = await context.RefreshToken.AnyAsync(token => token.UserId == userId, TestContext.Current.CancellationToken);
        var hadResetRequests = await context.PasswordReset.AnyAsync(reset => reset.UserId == userId, TestContext.Current.CancellationToken);

        Assert.True(hadDetails);
        Assert.True(hadAppLinks);
        Assert.True(hadRefreshTokens);
        Assert.True(hadResetRequests);

        // Act
        await context.Users.Where(user => user.Id == userId).ExecuteDeleteAsync(TestContext.Current.CancellationToken);

        // Assert
        var hasDetails = await context.AppUser.AnyAsync(details => details.Id == userId, TestContext.Current.CancellationToken);
        var hasAppLinks = await context.UserRegisteredApp.AnyAsync(
            registration => registration.UserId == userId,
            TestContext.Current.CancellationToken
        );
        var hasRefreshTokens = await context.RefreshToken.AnyAsync(token => token.UserId == userId, TestContext.Current.CancellationToken);
        var hasResetRequests = await context.PasswordReset.AnyAsync(reset => reset.UserId == userId, TestContext.Current.CancellationToken);

        Assert.False(hasDetails);
        Assert.False(hasAppLinks);
        Assert.False(hasRefreshTokens);
        Assert.False(hasResetRequests);
    }
}
