using FakeItEasy;
using Microsoft.Extensions.Time.Testing;
using PolyzenKit.Application.Interfaces;
using PolyzenKit.Common.Exceptions;
using PolyzenKit.Persistence.Repositories;
using UserIdentity.Application.Core.TwoFactor.Queries;
using UserIdentity.Common.Errors;
using UserIdentity.Domain.StepUps;
using UserIdentity.Persistence.Repositories.StepUps;
using Xunit;

namespace UserIdentity.UnitTests.Application.Core.TwoFactor.Queries;

public class GetStepUpQueryHandlerTests
{
    private static readonly DateTime _now = new(2026, 11, 21, 12, 0, 0, DateTimeKind.Utc);

    private readonly ITokenFactory _tokenFactory = A.Fake<ITokenFactory>();
    private readonly IStepUpRepository _stepUpRepository = A.Fake<IStepUpRepository>();

    private readonly StepUpEntity _stepUp = new()
    {
        Id = Guid.CreateVersion7(),
        UserId = "admin-id",
        AppId = 7,
        Ticket = "hashed-ticket",
        Expires = _now.AddMinutes(5),
    };

    public GetStepUpQueryHandlerTests()
    {
        A.CallTo(() => _tokenFactory.HashToken("ticket")).Returns("hashed-ticket");
        A.CallTo(() => _stepUpRepository.GetEntityByAlternateIdAsync(A<StepUpEntity>._, A<QueryCondition>._, A<CancellationToken>._))
            .ReturnsLazily(
                (StepUpEntity lookup, QueryCondition queryCondition, CancellationToken _) =>
                {
                    var isStoredTicket = lookup.Ticket == "hashed-ticket" && lookup.AppId == 7;
                    var existingEntity = isStoredTicket ? _stepUp : null;

                    return queryCondition.Apply(existingEntity, lookup.Ticket!);
                }
            );
    }

    [Fact]
    public async Task The_Admins_Unexpired_Ticket_In_Their_Own_App_Is_Accepted()
    {
        // Act
        var vm = await GetHandler().GetItemAsync(new GetStepUpQuery("ticket", "admin-id", 7), TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal("ticket", vm.Ticket);
        Assert.Equal(_stepUp.Expires, vm.ExpiresAt);
    }

    [Fact]
    public async Task A_Ticket_Works_Again_Until_It_Expires()
    {
        // Act
        await GetHandler().GetItemAsync(new GetStepUpQuery("ticket", "admin-id", 7), TestContext.Current.CancellationToken);
        await GetHandler().GetItemAsync(new GetStepUpQuery("ticket", "admin-id", 7), TestContext.Current.CancellationToken);

        // Assert
        A.CallTo(() => _stepUpRepository.RemoveEntityItem(A<StepUpEntity>._)).MustNotHaveHappened();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public async Task Without_A_Ticket_The_Admin_Is_Asked_For_The_Sign_In_Code_First(string? ticket)
    {
        // Act & Assert
        var exception = await Assert.ThrowsAsync<IllegalOperationException>(() =>
            GetHandler().GetItemAsync(new GetStepUpQuery(ticket, "admin-id", 7), TestContext.Current.CancellationToken)
        );

        Assert.Equal(ErrorMessages.TwoFactor.ConfirmFirst, exception.Message);
        A.CallTo(() => _stepUpRepository.GetEntityByAlternateIdAsync(A<StepUpEntity>._, A<QueryCondition>._, A<CancellationToken>._))
            .MustNotHaveHappened();
    }

    [Theory]
    [InlineData("unknown", "admin-id", 7)]
    [InlineData("ticket", "admin-id", 8)]
    [InlineData("ticket", "other-admin-id", 7)]
    public async Task An_Unknown_Ticket_Another_Apps_Or_Another_Admins_Is_Refused(string ticket, string userId, int appId)
    {
        // Arrange
        A.CallTo(() => _tokenFactory.HashToken("unknown")).Returns("hashed-unknown");

        // Act & Assert
        var exception = await Assert.ThrowsAsync<IllegalOperationException>(() =>
            GetHandler().GetItemAsync(new GetStepUpQuery(ticket, userId, appId), TestContext.Current.CancellationToken)
        );

        Assert.Equal(ErrorMessages.TwoFactor.ConfirmFirst, exception.Message);
    }

    [Fact]
    public async Task An_Expired_Ticket_Is_Refused()
    {
        // Arrange
        _stepUp.Expires = _now;

        // Act & Assert
        var exception = await Assert.ThrowsAsync<IllegalOperationException>(() =>
            GetHandler().GetItemAsync(new GetStepUpQuery("ticket", "admin-id", 7), TestContext.Current.CancellationToken)
        );

        Assert.Equal(ErrorMessages.TwoFactor.ConfirmFirst, exception.Message);
    }

    private GetStepUpQueryHandler GetHandler() => new(_tokenFactory, _stepUpRepository, new FakeTimeProvider(_now));
}
