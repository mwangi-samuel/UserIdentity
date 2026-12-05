using System.Net;
using Microsoft.IdentityModel.JsonWebTokens;
using Newtonsoft.Json.Linq;
using UserIdentity.IntegrationTests.TestUtils;
using Xunit;

namespace UserIdentity.IntegrationTests.Presentation.Endpoints;

public class SessionEndpointsTests(TestingWebAppFactory testingWebAppFactory, ITestOutputHelper outputHelper)
    : BaseIntegrationTests(testingWebAppFactory, outputHelper)
{
    private const string BaseUri = "/api/v1/user";
    private const string Device = "TestBrowser/1.0";

    private static readonly string SessionsUri = $"{BaseUri}/{UserSettingHelper.UserId}/sessions";

    [Fact]
    public async Task Two_Sign_Ins_List_Two_Sessions_With_The_Callers_Marked_Current()
    {
        // Arrange
        TestDbHelper.SeedDatabase();

        (var firstToken, _) = await SignInAsync();
        (var secondToken, _) = await SignInAsync();

        // Act
        var response = await SendAsync(HttpMethod.Get, SessionsUri, secondToken);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.Response.StatusCode);

        var sessions = response.Body["sessions"]?.Children().ToList() ?? [];

        var sessionIds = sessions.Select(session => $"{session["id"]}").Order();

        Assert.Equal(2, sessions.Count);
        Assert.Equal([$"{SessionId(firstToken)}", $"{SessionId(secondToken)}"], sessionIds);
        Assert.Equal($"{SessionId(secondToken)}", $"{Assert.Single(sessions, session => (bool?)session["current"] == true)["id"]}");
        Assert.All(sessions, session => Assert.Equal(Device, $"{session["device"]}"));
    }

    [Fact]
    public async Task Ending_Another_Session_Makes_Its_Refresh_Token_Fail_And_Keeps_The_Callers()
    {
        // Arrange
        TestDbHelper.SeedDatabase();

        var first = await SignInAsync();
        var second = await SignInAsync();

        // Act
        var response = await SendAsync(HttpMethod.Delete, $"{SessionsUri}/{SessionId(first.AccessToken)}", second.AccessToken);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.Response.StatusCode);

        var firstRefresh = await RefreshAsync(first);
        var secondRefresh = await RefreshAsync(second);

        Assert.Equal(HttpStatusCode.Unauthorized, firstRefresh);
        Assert.Equal(HttpStatusCode.OK, secondRefresh);
    }

    [Fact]
    public async Task Ending_A_Session_The_User_Doesnt_Have_Returns_Not_Found()
    {
        // Arrange
        TestDbHelper.SeedDatabase();

        (var accessToken, _) = await SignInAsync();

        // Act
        var response = await SendAsync(HttpMethod.Delete, $"{SessionsUri}/{Guid.CreateVersion7()}", accessToken);

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, response.Response.StatusCode);
    }

    [Fact]
    public async Task Ending_The_Other_Sessions_Keeps_Only_The_Callers()
    {
        // Arrange
        TestDbHelper.SeedDatabase();

        var first = await SignInAsync();
        var second = await SignInAsync();
        var current = await SignInAsync();

        // Act
        var response = await SendAsync(HttpMethod.Delete, SessionsUri, current.AccessToken);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.Response.StatusCode);

        var sessionIds = TestDbHelper.GetRefreshTokenEntitiesWithNoTracking(UserSettingHelper.UserId).Select(token => token.Id);

        Assert.Equal([SessionId(current.AccessToken)], sessionIds);

        var firstRefresh = await RefreshAsync(first);
        var secondRefresh = await RefreshAsync(second);
        var currentRefresh = await RefreshAsync(current);

        Assert.Equal(HttpStatusCode.Unauthorized, firstRefresh);
        Assert.Equal(HttpStatusCode.Unauthorized, secondRefresh);
        Assert.Equal(HttpStatusCode.OK, currentRefresh);
    }

    [Fact]
    public async Task Reusing_A_Refresh_Token_Two_Refreshes_Old_Ends_The_Session()
    {
        // Arrange
        TestDbHelper.SeedDatabase();

        var first = await SignInAsync();
        var second = await RefreshForTokensAsync(first);
        var third = await RefreshForTokensAsync(second);

        // Act
        var reused = await RefreshAsync(first);

        // Assert
        var sessionIds = TestDbHelper.GetRefreshTokenEntitiesWithNoTracking(UserSettingHelper.UserId).Select(token => token.Id);

        Assert.Equal(HttpStatusCode.Unauthorized, reused);
        Assert.DoesNotContain(SessionId(first.AccessToken), sessionIds);

        var thirdRefresh = await RefreshAsync(third);

        Assert.Equal(HttpStatusCode.Unauthorized, thirdRefresh);
    }

    [Fact]
    public async Task A_User_Cant_List_Another_Users_Sessions()
    {
        // Arrange
        TestDbHelper.SeedDatabase();

        var otherUserId = TestDbHelper.CreateUserOfApp(RegisteredApp.AppName);
        (var accessToken, _) = await SignInAsync();

        // Act
        var response = await SendAsync(HttpMethod.Get, $"{BaseUri}/{otherUserId}/sessions", accessToken);

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, response.Response.StatusCode);
    }

    private static Guid SessionId(string accessToken) =>
        Guid.Parse(new JsonWebToken(accessToken).GetClaim(JwtRegisteredClaimNames.Sid).Value);

    private async Task<(string AccessToken, string RefreshToken)> SignInAsync()
    {
        var httpRequest = ApiRequestHelper.CreateHttpRequestMessage(HttpMethod.Post, ApiRequestHelper.loginUrl);
        httpRequest.Headers.UserAgent.ParseAdd(Device);
        httpRequest.Content = SerDeHelper.ConvertToHttpContent(
            new { UserSettingHelper.UserName, Password = UserSettingHelper.UserPassword }
        );

        var response = await HttpClient.SendAsync(httpRequest, TestContext.Current.CancellationToken);
        var responseString = await response.ValidateRequestResponseAsync();
        var userToken = SerDeHelper.Deserialize<JObject>(responseString)?["userToken"];

        var accessToken = $"{userToken?["accessToken"]?["token"]}";
        var refreshToken = $"{userToken?["refreshToken"]}";

        Assert.NotEmpty(accessToken);
        Assert.NotEmpty(refreshToken);

        return (accessToken, refreshToken);
    }

    private async Task<(string AccessToken, string RefreshToken)> RefreshForTokensAsync((string AccessToken, string RefreshToken) session)
    {
        var response = await HttpClient.SendNoAuthRequestAsync(
            HttpMethod.Post,
            $"{BaseUri}/refresh-token",
            new { session.AccessToken, session.RefreshToken }
        );
        var responseString = await response.ValidateRequestResponseAsync();
        var userToken = SerDeHelper.Deserialize<JObject>(responseString)?["userToken"];

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        return ($"{userToken?["accessToken"]?["token"]}", $"{userToken?["refreshToken"]}");
    }

    private async Task<HttpStatusCode> RefreshAsync((string AccessToken, string RefreshToken) session)
    {
        var response = await HttpClient.SendNoAuthRequestAsync(
            HttpMethod.Post,
            $"{BaseUri}/refresh-token",
            new { session.AccessToken, session.RefreshToken }
        );

        return response.StatusCode;
    }

    private async Task<(HttpResponseMessage Response, JObject Body)> SendAsync(HttpMethod method, string uri, string accessToken)
    {
        var httpRequest = ApiRequestHelper.CreateHttpRequestMessage(method, uri);
        httpRequest.AddAuthHeader(accessToken);
        httpRequest.Headers.UserAgent.ParseAdd(Device);

        var response = await HttpClient.SendAsync(httpRequest, TestContext.Current.CancellationToken);

        var responseString = await response.ValidateRequestResponseAsync();
        var responseBody = SerDeHelper.Deserialize<JObject>(responseString) ?? [];

        return (response, responseBody);
    }
}
