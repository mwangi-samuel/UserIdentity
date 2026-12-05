using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Configurations;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Networks;
using NATS.Client.Core;
using NATS.Client.JetStream;
using Testcontainers.Nats;
using Testcontainers.PostgreSql;
using UserIdentity.IntegrationTests.TestUtils;
using Xunit;

namespace UserIdentity.SmokeTests;

// Runs the published image, not the build the other test projects use, so what trimming removed is really gone
public sealed class ImageFixture : IAsyncLifetime
{
    public const string ApiKey = "TestApiKey-For-Local-Use-Only-0123456789";
    public const string BootstrapAdminUserName = "smoke.admin";
    public const string BootstrapAdminPassword = "Sm0ke@Adm1n";
    public const string UserRegisteredSubject = "useridentity.user.registered";
    public const string PasswordResetRequestedSubject = "useridentity.password-reset.requested";
    public const string PasswordChangedSubject = "useridentity.password.changed";

    private const string AppBaseUrl = "http://localhost:3000";
    private const string ImageVariable = "USERIDENTITY_SMOKE_IMAGE";
    private const string LocalImage = "useridentity:smoke";
    private const string DatabaseName = "useridentity";
    private const string DatabaseUser = "useridentity";
    private const string DatabasePassword = "useridentity-local";
    private const string NatsUser = "useridentity";
    private const string NatsPassword = "useridentity-local";
    private const string DatabaseAlias = "db";
    private const string NatsAlias = "nats";
    private const string UserIdentityStream = "USERIDENTITY";
    private const ushort ServicePort = 8080;
    private const ushort NatsPort = 4222;

    // The limits docker-compose.yml gives the service
    private const long MemoryLimitBytes = 256L * 1024 * 1024;
    private const long NanoCpuLimit = 1_000_000_000;

    private static readonly TimeSpan _startupTimeout = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan _messageWait = TimeSpan.FromSeconds(30);

    private static readonly string[] _errorMarkers = ["\"LogLevel\":\"Error\"", "\"LogLevel\":\"Critical\"", "Unhandled exception"];

    private readonly INetwork _network = new NetworkBuilder().Build();
    private readonly PostgreSqlContainer _postgreSql;
    private readonly NatsContainer _nats;

    private IContainer? _service;
    private NatsConnection? _natsConnection;
    private NatsJSContext? _jetStream;

    public ImageFixture()
    {
        _postgreSql = new PostgreSqlBuilder("postgres:18.7")
            .WithUsername(DatabaseUser)
            .WithPassword(DatabasePassword)
            .WithDatabase(DatabaseName)
            .WithNetwork(_network)
            .WithNetworkAliases(DatabaseAlias)
            .Build();

        _nats = new NatsBuilder("nats:2.15.2-alpine")
            .WithUsername(NatsUser)
            .WithPassword(NatsPassword)
            .WithCommand("--jetstream")
            .WithNetwork(_network)
            .WithNetworkAliases(NatsAlias)
            .Build();
    }

    public StubHttpServer CodeCheck { get; } = new();

    public Uri ServiceUrl => new($"http://{_service!.Hostname}:{_service.GetMappedPublicPort(ServicePort)}");

    private ushort CodeCheckPort => (ushort)new Uri(CodeCheck.Url).Port;

    public async ValueTask InitializeAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var image = await ResolveImageAsync(cancellationToken);

        await _network.CreateAsync(cancellationToken);
        await Task.WhenAll(
            _postgreSql.StartAsync(cancellationToken),
            _nats.StartAsync(cancellationToken),
            CodeCheck.StartAsync(cancellationToken)
        );
        await TestcontainersSettings.ExposeHostPortsAsync(CodeCheckPort, cancellationToken);

        _natsConnection = new NatsConnection(
            NatsOpts.Default with
            {
                Url = $"nats://{_nats.Hostname}:{_nats.GetMappedPublicPort(NatsPort)}",
                AuthOpts = NatsAuthOpts.Default with { Username = NatsUser, Password = NatsPassword },
            }
        );
        _jetStream = new NatsJSContext(_natsConnection);

        _service = BuildService(image);

        await _service.StartAsync(cancellationToken);

        await RequireConfirmationAndDefaultRoleAsync(cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        var errors = await ReadErrorLinesAsync();

        if (_natsConnection is not null)
            await _natsConnection.DisposeAsync();

        if (_service is not null)
            await _service.DisposeAsync();

        await _nats.DisposeAsync();
        await _postgreSql.DisposeAsync();
        await CodeCheck.DisposeAsync();
        await _network.DisposeAsync();

        if (errors.Count > 0)
            Assert.Fail(string.Join('\n', errors));
    }

    public Task<JsonNode> FindMessageAsync(string subject, string correlationId, CancellationToken cancellationToken) =>
        FindMessageAsync(subject, message => $"{message["correlationId"]}" == correlationId, cancellationToken);

    public Task<JsonNode> FindMessageSentToAsync(string subject, string email, CancellationToken cancellationToken) =>
        FindMessageAsync(subject, message => $"{message["recipient"]?["email"]}" == email, cancellationToken);

    private async Task<JsonNode> FindMessageAsync(string subject, Func<JsonNode, bool> matches, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_messageWait);

        var consumer = await CreateOrderedConsumerAsync(subject, timeout.Token);

        await foreach (var delivery in consumer.ConsumeAsync<byte[]>(cancellationToken: timeout.Token))
        {
            var message = JsonNode.Parse(delivery.Data);

            if (message is not null && matches(message))
                return message;
        }

        throw new InvalidOperationException($"No matching message on {subject}.");
    }

    public async Task GrantRoleAsync(string userId, string roleName, CancellationToken cancellationToken)
    {
        using var client = new ServiceClient(ServiceUrl);
        await client.SignInAsBootstrapAdminAsync(cancellationToken);

        var rolesResponse = await client.GetAsync("/api/v1/role", cancellationToken);
        var roles = await ServiceClient.ReadAsync(rolesResponse, HttpStatusCode.OK, cancellationToken);
        var role = roles["roles"]!.AsArray().Single(candidate => $"{candidate!["name"]}" == roleName);
        var roleId = $"{role!["id"]}";
        var ticket = await CreateStepUpTicketAsync(BootstrapAdminUserName, cancellationToken);

        var grantResponse = await client.PostAsync(
            "/api/v1/role/user",
            new
            {
                userId,
                roleId,
                ticket,
            },
            cancellationToken
        );

        await ServiceClient.ReadAsync(grantResponse, HttpStatusCode.Created, cancellationToken);
    }

    public async Task<string> CreateStepUpTicketAsync(string userName, CancellationToken cancellationToken)
    {
        var ticket = Guid.NewGuid().ToString("N");
        var ticketBytes = Encoding.UTF8.GetBytes(ticket);
        var ticketHash = Convert.ToBase64String(SHA256.HashData(ticketBytes));

        await RunSqlAsync(
            $"""
            INSERT INTO step_ups (id, user_id, app_id, ticket, expires, created_by, created_at, is_deleted)
            SELECT gen_random_uuid(), u.id, a.id, '{ticketHash}', now() + interval '5 minutes', u.id, now(), false
            FROM users AS u, registered_apps AS a
            WHERE u.normalized_user_name = upper('{userName}') AND a.app_name = '{ServiceClient.AppName}';
            """,
            cancellationToken
        );

        return ticket;
    }

    public Task<string> RunSqlAsync(string sql, CancellationToken cancellationToken) =>
        RunPsqlAsync([$"--command={sql}"], cancellationToken);

    private async Task<string> RunPsqlAsync(string[] arguments, CancellationToken cancellationToken)
    {
        var result = await _postgreSql.ExecAsync(
            [
                "psql",
                $"--username={DatabaseUser}",
                $"--dbname={DatabaseName}",
                "--set=ON_ERROR_STOP=1",
                "--quiet",
                "--tuples-only",
                "--no-align",
                .. arguments,
            ],
            cancellationToken
        );

        return result.ExitCode == 0 ? result.Stdout.Trim() : throw new InvalidOperationException($"SQL failed: {result.Stderr}");
    }

    private async Task RequireConfirmationAndDefaultRoleAsync(CancellationToken cancellationToken)
    {
        using var client = new ServiceClient(ServiceUrl);
        await client.SignInAsBootstrapAdminAsync(cancellationToken);

        var settingsResponse = await client.GetAsync("/api/v1/sign-in-settings", cancellationToken);
        var settings = await ServiceClient.ReadAsync(settingsResponse, HttpStatusCode.OK, cancellationToken);

        var updateResponse = await client.PutAsync(
            "/api/v1/sign-in-settings",
            new
            {
                requireConfirmedAccount = true,
                defaultRole = "user",
                version = settings["signInSettings"]!["version"]!.GetValue<string>(),
            },
            cancellationToken
        );

        await ServiceClient.ReadAsync(updateResponse, HttpStatusCode.OK, cancellationToken);
    }

    public async Task AddBackendAsync(string backendName, string publicKeyPem, CancellationToken cancellationToken)
    {
        using var client = new ServiceClient(ServiceUrl);
        await client.SignInAsBootstrapAdminAsync(cancellationToken);

        var appResponse = await client.GetAsync($"/api/v1/registered-app/name/{ServiceClient.AppName}", cancellationToken);
        var app = await ServiceClient.ReadAsync(appResponse, HttpStatusCode.OK, cancellationToken);

        var updateResponse = await client.PutAsync(
            $"/api/v1/registered-app/{app["registeredApp"]!["id"]}",
            new
            {
                appName = ServiceClient.AppName,
                baseUrl = AppBaseUrl,
                version = app["registeredApp"]!["version"]!.GetValue<string>(),
                backends = new[] { new { name = backendName, publicKey = publicKeyPem } },
            },
            cancellationToken
        );

        await ServiceClient.ReadAsync(updateResponse, HttpStatusCode.OK, cancellationToken);
    }

    private IContainer BuildService(string image)
    {
        var privateKeyPassPhrase = "TestKeyPassPhrase-For-Local-Use-Only";
        var keyPair = EdDsaHelper.GenerateEd25519KeyPair();

        return new ContainerBuilder(image)
            .WithNetwork(_network)
            .WithPortBinding(ServicePort, true)
            .WithEnvironment("DatabaseSettings__Host", DatabaseAlias)
            .WithEnvironment("DatabaseSettings__Database", DatabaseName)
            .WithEnvironment("DatabaseSettings__UserName", DatabaseUser)
            .WithEnvironment("DatabaseSettings__Password", DatabasePassword)
            .WithEnvironment("MessagingSettings__NatsUrl", $"nats://{NatsAlias}:{NatsPort}")
            .WithEnvironment("MessagingSettings__NatsUser", NatsUser)
            .WithEnvironment("MessagingSettings__NatsPassword", NatsPassword)
            .WithEnvironment(
                "CodeCheckSettings__VerifyUrl",
                $"http://host.testcontainers.internal:{CodeCheckPort}{CodeCheckStub.VerifyPath}"
            )
            .WithEnvironment(
                "CodeCheckSettings__ResendUrl",
                $"http://host.testcontainers.internal:{CodeCheckPort}{CodeCheckStub.RetryPath}"
            )
            .WithEnvironment("EDDSA_PRIVATE_KEY", EdDsaHelper.ConvertToPem(keyPair.Private, privateKeyPassPhrase))
            .WithEnvironment("EDDSA_PUBLIC_KEY", EdDsaHelper.ConvertToPem(keyPair.Public))
            .WithEnvironment("KeySetSettings__PrivateKeyPassPhrase", privateKeyPassPhrase)
            .WithEnvironment("ApiKeySettings__ApiKey", ApiKey)
            .WithEnvironment("RateLimitSettings__PermitLimit", "100000")
            .WithEnvironment("CleanupSettings__IntervalInMinutes", "1")
            .WithEnvironment("BootstrapAdminSettings__AppName", ServiceClient.AppName)
            .WithEnvironment("BootstrapAdminSettings__AppBaseUrl", AppBaseUrl)
            .WithEnvironment("BootstrapAdminSettings__UserName", BootstrapAdminUserName)
            .WithEnvironment("BootstrapAdminSettings__FirstName", "Smoke")
            .WithEnvironment("BootstrapAdminSettings__LastName", "Admin")
            .WithEnvironment("BootstrapAdminSettings__Email", "smoke.admin@example.com")
            .WithEnvironment("BootstrapAdminSettings__PhoneNumber", "+254700000002")
            .WithEnvironment("BootstrapAdminSettings__Password", BootstrapAdminPassword)
            .WithCreateParameterModifier(parameters =>
            {
                parameters.HostConfig!.Memory = MemoryLimitBytes;
                parameters.HostConfig!.NanoCPUs = NanoCpuLimit;
            })
            .WithWaitStrategy(
                Wait.ForUnixContainer()
                    .UntilHttpRequestIsSucceeded(
                        request => request.ForPort(ServicePort).ForPath("/health"),
                        strategy => strategy.WithTimeout(_startupTimeout)
                    )
            )
            .Build();
    }

    // Testcontainers builds with the classic builder, which doesn't set the Dockerfile's $BUILDPLATFORM
    private static async Task<string> ResolveImageAsync(CancellationToken cancellationToken)
    {
        if (Environment.GetEnvironmentVariable(ImageVariable) is { Length: > 0 } image)
            return image;

        ProcessStartInfo startInfo = new("docker", ["build", "-f", "UserIdentity/Dockerfile", "-t", LocalImage, "."])
        {
            WorkingDirectory = FindRepositoryRoot(),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        using var build = Process.Start(startInfo)!;

        var output = build.StandardOutput.ReadToEndAsync(cancellationToken);
        var errors = build.StandardError.ReadToEndAsync(cancellationToken);

        await build.WaitForExitAsync(cancellationToken);

        return build.ExitCode == 0
            ? LocalImage
            : throw new InvalidOperationException($"docker build failed:\n{await output}\n{await errors}");
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "UserIdentity.slnx")))
            directory = directory.Parent;

        return directory?.FullName ?? throw new InvalidOperationException("UserIdentity.slnx wasn't found.");
    }

    // The service creates its stream when it starts sending, so wait for it
    private async Task<INatsJSConsumer> CreateOrderedConsumerAsync(string subject, CancellationToken cancellationToken)
    {
        while (true)
        {
            try
            {
                return await _jetStream!.CreateOrderedConsumerAsync(
                    UserIdentityStream,
                    new NatsJSOrderedConsumerOpts { FilterSubjects = [subject] },
                    cancellationToken
                );
            }
            catch (NatsJSApiException ex) when (ex.Error.Code == 404)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(200), cancellationToken);
            }
        }
    }

    private async Task<List<string>> ReadErrorLinesAsync()
    {
        if (_service is not { State: TestcontainersStates.Running })
            return [];

        var (stdout, stderr) = await _service.GetLogsAsync();

        return [.. $"{stdout}\n{stderr}".Split('\n').Where(line => _errorMarkers.Any(line.Contains))];
    }
}
