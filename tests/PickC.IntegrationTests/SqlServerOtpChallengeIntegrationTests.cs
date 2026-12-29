using FluentAssertions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PickC.Modules.Identity.Application.Services;
using PickC.Modules.Identity.Domain.Entities;
using PickC.Modules.Identity.Infrastructure.Data;
using PickC.Modules.Identity.Infrastructure.Repositories;

namespace PickC.IntegrationTests;

[CollectionDefinition(Name)]
public sealed class SqlServerOtpCollection : ICollectionFixture<SqlServerOtpFixture>
{
    public const string Name = "SQL Server OTP";
}

[Collection(SqlServerOtpCollection.Name)]
[Trait("Category", "SqlServer")]
public sealed class SqlServerOtpChallengeIntegrationTests
{
    private static int _mobileSequence;
    private readonly string _mobile = $"+919876{Interlocked.Increment(ref _mobileSequence):D6}";
    private readonly SqlServerOtpFixture _fixture;

    public SqlServerOtpChallengeIntegrationTests(SqlServerOtpFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task ChallengeCreationAndVerificationArePersistedBySqlServer()
    {
        var service = CreateService("123456");
        var challenge = await service.CreateSignupChallengeAsync(_mobile);

        challenge.ChallengeId.Should().NotBeEmpty();
        challenge.Version.Should().NotBeEmpty();
        var result = await service.VerifyOtpAsync(_mobile, "123456");
        result.Verified.Should().BeTrue();
        result.SignupToken.Should().NotBeNullOrWhiteSpace();
        result.ExpiresInSeconds.Should().Be(600);
        await using (var context = CreateContext())
        {
            var grant = await context.SignupVerificationGrants.SingleAsync(item => item.OtpChallengeId == challenge.ChallengeId);
            var decoded = Microsoft.AspNetCore.WebUtilities.WebEncoders.Base64UrlDecode(result.SignupToken!);
            decoded.Should().HaveCount(48);
            new Guid(decoded.AsSpan(0, 16)).Should().Be(grant.GrantId);
            grant.TokenVerifier.Should().HaveCount(32);
            grant.VerifierKeyVersion.Should().Be(7);
            grant.Purpose.Should().Be("SIGNUP");
            grant.GrantStatus.Should().Be("PENDING");
            grant.ConsumedAtUtc.Should().BeNull();
            grant.ExpiresAtUtc.Should().BeCloseTo(grant.IssuedAtUtc.AddMinutes(10), TimeSpan.FromMilliseconds(10));
        }
        (await service.VerifyOtpAsync(_mobile, "123456")).Should().Be(OtpVerificationResult.Consumed);
        await using (var context = CreateContext())
            (await context.SignupVerificationGrants.CountAsync(item => item.OtpChallengeId == challenge.ChallengeId)).Should().Be(1);
    }

    [Fact]
    public async Task IncorrectOtpAndFiveAttemptLockoutAreEnforcedBySqlServer()
    {
        var service = CreateService("123456");
        await service.CreateSignupChallengeAsync(_mobile);

        for (var attempt = 0; attempt < 4; attempt++)
            (await service.VerifyOtpAsync(_mobile, "654321")).Should().Be(OtpVerificationResult.Invalid);

        (await service.VerifyOtpAsync(_mobile, "654321")).Should().Be(OtpVerificationResult.Locked);
        (await service.VerifyOtpAsync(_mobile, "123456")).Should().Be(OtpVerificationResult.Locked);
    }

    [Fact]
    public async Task ExpiredOtpIsRejected()
    {
        var service = CreateService("123456");
        var challenge = await service.CreateSignupChallengeAsync(_mobile);
        await SetChallengeTimesAsync(challenge.ChallengeId, DateTime.UtcNow.AddMinutes(-6), DateTime.UtcNow.AddMinutes(-5));

        (await service.VerifyOtpAsync(_mobile, "123456")).Should().Be(OtpVerificationResult.Expired);
        await using var context = CreateContext();
        (await context.SignupVerificationGrants.CountAsync(item => item.NormalizedMobileNumber == _mobile)).Should().Be(0);
    }

    [Fact]
    public async Task IncorrectOtpDoesNotCreateGrant()
    {
        var service = CreateService("123456");
        await service.CreateSignupChallengeAsync(_mobile);

        (await service.VerifyOtpAsync(_mobile, "654321")).Verified.Should().BeFalse();
        await using var context = CreateContext();
        (await context.SignupVerificationGrants.CountAsync(item => item.NormalizedMobileNumber == _mobile)).Should().Be(0);
    }

    [Fact]
    public async Task ExistingPendingGrantIsPreservedAndOtpConsumptionRollsBack()
    {
        var service = CreateService("123456");
        var previousChallenge = await service.CreateSignupChallengeAsync(_mobile);
        await using (var context = CreateContext())
        {
            context.SignupVerificationGrants.Add(CreateGrant(previousChallenge, DateTime.UtcNow));
            var storedChallenge = await context.PhoneOtpChallenges.SingleAsync(item => item.ChallengeId == previousChallenge.ChallengeId);
            storedChallenge.ChallengeStatus = "CONSUMED";
            storedChallenge.ConsumedAtUtc = DateTime.UtcNow;
            await context.SaveChangesAsync();
        }
        var challenge = await service.CreateSignupChallengeAsync(_mobile);

        var result = await service.VerifyOtpAsync(_mobile, "123456");

        result.Code.Should().Be("GRANT_EXISTS");
        (await FindLatestAsync(_mobile))!.ChallengeStatus.Should().Be("PENDING");
        await using var verifyContext = CreateContext();
        (await verifyContext.SignupVerificationGrants.CountAsync(item => item.NormalizedMobileNumber == _mobile)).Should().Be(1);
    }

    [Fact]
    public async Task ExpiredPendingGrantIsRetiredBeforeNewGrantIsInserted()
    {
        var service = CreateService("123456");
        var previousChallenge = await service.CreateSignupChallengeAsync(_mobile);
        var issuedAt = DateTime.UtcNow.AddMinutes(-11);
        var expiredGrant = CreateGrant(previousChallenge, issuedAt);
        await using (var context = CreateContext())
        {
            context.SignupVerificationGrants.Add(expiredGrant);
            var storedChallenge = await context.PhoneOtpChallenges.SingleAsync(item => item.ChallengeId == previousChallenge.ChallengeId);
            storedChallenge.ChallengeStatus = "EXPIRED";
            await context.SaveChangesAsync();
        }
        var challenge = await service.CreateSignupChallengeAsync(_mobile);

        (await service.VerifyOtpAsync(_mobile, "123456")).Verified.Should().BeTrue();
        await using var verifyContext = CreateContext();
        (await verifyContext.SignupVerificationGrants.CountAsync(item => item.NormalizedMobileNumber == _mobile && item.GrantStatus == "EXPIRED")).Should().Be(1);
        (await verifyContext.SignupVerificationGrants.CountAsync(item => item.NormalizedMobileNumber == _mobile && item.GrantStatus == "PENDING")).Should().Be(1);
    }

    [Fact]
    public async Task GrantInsertFailureRollsBackOtpConsumption()
    {
        var service = CreateService("123456");
        var challenge = await service.CreateSignupChallengeAsync(_mobile);
        await using (var context = CreateContext())
        {
            await context.Database.ExecuteSqlRawAsync("CREATE TRIGGER [Security].[TR_TestFailGrant] ON [Security].[SignupVerificationGrant] AFTER INSERT AS BEGIN THROW 51000, 'intentional integration test failure', 1; END;");
        }

        try
        {
            var act = () => service.VerifyOtpAsync(_mobile, "123456");
            await act.Should().ThrowAsync<DbUpdateException>();
        }
        finally
        {
            await using var context = CreateContext();
            await context.Database.ExecuteSqlRawAsync("DROP TRIGGER [Security].[TR_TestFailGrant];");
        }

        var persisted = await FindLatestAsync(_mobile);
        persisted!.ChallengeStatus.Should().Be("PENDING");
        persisted.ConsumedAtUtc.Should().BeNull();
        await using var verifyContext = CreateContext();
        (await verifyContext.SignupVerificationGrants.CountAsync(item => item.OtpChallengeId == challenge.ChallengeId)).Should().Be(0);
    }

    [Fact]
    public async Task ResendCooldownAndResendAfterCooldownAreEnforced()
    {
        var service = CreateService("123456", "654321");
        var first = await PrepareWithNewContextAsync(_mobile, "123456");

        (await PrepareWithNewContextAsync(_mobile, "654321")).Code.Should().Be("OTP_COOLDOWN");
        await SetResendAvailableAsync(first.Challenge!.ChallengeId, DateTime.UtcNow.AddSeconds(-1));

        var resent = await PrepareWithNewContextAsync(_mobile, "654321");
        resent.IsAllowed.Should().BeTrue();
        resent.Challenge!.SendCount.Should().Be(2);
        (await service.VerifyOtpAsync(_mobile, "123456")).Should().Be(OtpVerificationResult.Invalid);
        (await service.VerifyOtpAsync(_mobile, "654321")).Verified.Should().BeTrue();
    }

    [Fact]
    public async Task FiveSendAndRollingHourLimitsAreEnforced()
    {
        var service = CreateService("123456", "654321", "111111", "222222", "333333", "444444");
        var result = await PrepareWithNewContextAsync(_mobile, "123456");
        for (var send = 1; send < 5; send++)
        {
            await SetResendAvailableAsync(result.Challenge!.ChallengeId, DateTime.UtcNow.AddSeconds(-1));
            result = await PrepareWithNewContextAsync(_mobile, $"{send:D6}");
            result.IsAllowed.Should().BeTrue();
        }

        await SetResendAvailableAsync(result.Challenge!.ChallengeId, DateTime.UtcNow.AddSeconds(-1));
        (await PrepareWithNewContextAsync(_mobile, "999999")).Code.Should().Be("OTP_RATE_LIMITED");

        await MarkChallengeExpiredAsync(result.Challenge.ChallengeId, DateTime.UtcNow.AddMinutes(-61));
        var replacement = CreateService("999999");
        (await PrepareWithNewContextAsync(_mobile, "888888")).Code.Should().Be("OTP_PREPARED");
    }

    [Fact]
    public async Task ConcurrentVerificationAllowsOnlyOneSuccessfulConsume()
    {
        var service = CreateService("123456");
        await service.CreateSignupChallengeAsync(_mobile);

        var results = await Task.WhenAll(Enumerable.Range(0, 12)
            .Select(_ => VerifyWithNewContextAsync(_mobile, "123456")));

        results.Count(result => result.Verified).Should().Be(1);
        results.Count(result => result == OtpVerificationResult.Consumed).Should().Be(11);
        await using var context = CreateContext();
        (await context.SignupVerificationGrants.CountAsync(item => item.NormalizedMobileNumber == _mobile)).Should().Be(1);
    }

    [Fact]
    public async Task ConcurrentResendCannotBypassCooldownOrFiveSendLimit()
    {
        var service = CreateService("123456");
        await service.PrepareSignupOtpAsync(_mobile);

        var cooldownResults = await Task.WhenAll(Enumerable.Range(0, 12)
            .Select(_ => PrepareWithNewContextAsync(_mobile, "654321")));
        cooldownResults.Count(result => result.Code == "OTP_COOLDOWN").Should().Be(12);

        await SetResendAvailableAsync((await FindLatestAsync(_mobile))!.ChallengeId, DateTime.UtcNow.AddSeconds(-1));
        var allowed = await PrepareWithNewContextAsync(_mobile, "654321");
        allowed.IsAllowed.Should().BeTrue();
        await SetResendAvailableAsync((await FindLatestAsync(_mobile))!.ChallengeId, DateTime.UtcNow.AddSeconds(-1));

        var racing = await Task.WhenAll(Enumerable.Range(0, 12)
            .Select(_ => PrepareWithNewContextAsync(_mobile, "111111")));
        racing.Count(result => result.IsAllowed).Should().Be(1);
        racing.Where(result => !result.IsAllowed)
            .Select(result => result.Code)
            .Should().OnlyContain(code => code == "OTP_COOLDOWN" || code == "OTP_RATE_LIMITED");
    }

    [Fact]
    public async Task UniqueActiveChallengeConstraintAndRowVersionConcurrencyAreEnforced()
    {
        var service = CreateService("123456");
        await service.CreateSignupChallengeAsync(_mobile);
        var duplicate = CreateChallenge(_mobile, Guid.NewGuid(), DateTime.UtcNow);

        await using (var context = CreateContext())
        {
            context.PhoneOtpChallenges.Add(duplicate);
            var act = () => context.SaveChangesAsync();
            await act.Should().ThrowAsync<DbUpdateException>();
        }

        var first = await FindLatestAsync(_mobile);
        var second = await FindLatestAsync(_mobile);
        var consumed = await ConsumeAsync(first!);
        consumed.Should().BeTrue();
        (await ConsumeAsync(second!)).Should().BeFalse();
    }

    private OtpService CreateService(params string[] codes)
    {
        var options = Options.Create(new OtpSecurityOptions
        {
            ActiveVerifierKeyVersion = 1,
            VerifierKeys = new Dictionary<byte, string>
            {
                [1] = Convert.ToBase64String(Enumerable.Repeat((byte)0x42, 32).ToArray())
            }
        });
        return new OtpService(
            new SequenceCodeGenerator(codes),
            new OtpVerifier(options),
            new PhoneOtpChallengeRepository(CreateContext()),
            new SignupGrantTokenService(Options.Create(new SignupGrantSecurityOptions
            {
                ActiveKeyVersion = 7,
                Keys = new Dictionary<byte, string> { [7] = Convert.ToBase64String(Enumerable.Repeat((byte)0x73, 32).ToArray()) }
            })));
    }

    private static SignupVerificationGrant CreateGrant(PhoneOtpChallenge challenge, DateTime issuedAt) => new()
    {
        GrantId = Guid.NewGuid(),
        OtpChallengeId = challenge.ChallengeId,
        NormalizedMobileNumber = challenge.NormalizedMobileNumber,
        TokenVerifier = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32),
        VerifierKeyVersion = 7,
        Purpose = "SIGNUP",
        IssuedAtUtc = issuedAt,
        ExpiresAtUtc = issuedAt.AddMinutes(10),
        GrantStatus = "PENDING"
    };

    private async Task<OtpVerificationResult> VerifyWithNewContextAsync(string mobile, string otp)
    {
        var service = CreateService(otp);
        return await service.VerifyOtpAsync(mobile, otp);
    }

    private async Task<OtpChallengePreparationResult> PrepareWithNewContextAsync(string mobile, string otp)
    {
        var service = CreateService(otp);
        return await service.PrepareSignupOtpAsync(mobile);
    }

    private async Task<PhoneOtpChallenge?> FindLatestAsync(string mobile)
    {
        await using var context = CreateContext();
        return await new PhoneOtpChallengeRepository(context).FindLatestSignupAsync(mobile);
    }

    private async Task<bool> ConsumeAsync(PhoneOtpChallenge challenge)
    {
        await using var context = CreateContext();
        return await new PhoneOtpChallengeRepository(context).TryConsumeAsync(
            challenge.ChallengeId, challenge.Version, DateTime.UtcNow, DateTime.UtcNow);
    }

    private async Task SetResendAvailableAsync(Guid challengeId, DateTime value)
    {
        await using var context = CreateContext();
        var challenge = await context.PhoneOtpChallenges.SingleAsync(item => item.ChallengeId == challengeId);
        challenge.ResendAvailableAtUtc = value;
        await context.SaveChangesAsync();
    }

    private async Task SetChallengeTimesAsync(Guid challengeId, DateTime issued, DateTime expires)
    {
        await using var context = CreateContext();
        var challenge = await context.PhoneOtpChallenges.SingleAsync(item => item.ChallengeId == challengeId);
        challenge.IssuedAtUtc = issued;
        challenge.ExpiresAtUtc = expires;
        await context.SaveChangesAsync();
    }

    private async Task MarkChallengeExpiredAsync(Guid challengeId, DateTime lastSent)
    {
        await using var context = CreateContext();
        var challenge = await context.PhoneOtpChallenges.SingleAsync(item => item.ChallengeId == challengeId);
        challenge.IssuedAtUtc = lastSent;
        challenge.ExpiresAtUtc = lastSent.AddMinutes(5);
        challenge.LastSentAtUtc = lastSent;
        challenge.ResendAvailableAtUtc = lastSent.AddSeconds(60);
        await context.SaveChangesAsync();
    }

    private PhoneOtpChallenge CreateChallenge(string mobile, Guid id, DateTime now) => new()
    {
        ChallengeId = id,
        NormalizedMobileNumber = mobile,
        OtpVerifier = Enumerable.Repeat((byte)0x01, 32).ToArray(),
        VerifierKeyVersion = 1,
        IssuedAtUtc = now,
        ExpiresAtUtc = now.AddMinutes(5),
        LastSentAtUtc = now,
        ResendAvailableAtUtc = now.AddSeconds(60),
        SendCount = 1,
        Purpose = "SIGNUP",
        ChallengeStatus = "PENDING"
    };

    private IdentityDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<IdentityDbContext>()
            .UseSqlServer(_fixture.ConnectionString)
            .Options;
        return new IdentityDbContext(options);
    }

    private sealed class SequenceCodeGenerator : IOtpCodeGenerator
    {
        private readonly string[] _codes;
        private int _index;

        public SequenceCodeGenerator(string[] codes) => _codes = codes;

        public string Generate(int length = 6) => _codes[Math.Min(Interlocked.Increment(ref _index) - 1, _codes.Length - 1)];
    }
}

public sealed class SqlServerOtpFixture : IAsyncLifetime
{
    private const string ExpectedServer = "DESKTOP-7JIVQTN";
    private string? _databaseName;

    public string ConnectionString { get; private set; } = string.Empty;

    public async Task InitializeAsync()
    {
        var masterConnectionString = "Server=localhost;Database=master;Trusted_Connection=True;TrustServerCertificate=True;";
        await using var master = new SqlConnection(masterConnectionString);
        await master.OpenAsync();

        await using (var serverCommand = master.CreateCommand())
        {
            serverCommand.CommandText = "SELECT CAST(SERVERPROPERTY('ServerName') AS nvarchar(128));";
            var server = (string?)await serverCommand.ExecuteScalarAsync();
            server.Should().Be(ExpectedServer);
        }

        await using (var safetyCommand = master.CreateCommand())
        {
            safetyCommand.CommandText = "SELECT COUNT(*) FROM sys.databases WHERE name = N'PickC_Production';";
            Convert.ToInt32(await safetyCommand.ExecuteScalarAsync()).Should().Be(0, "production must not be present on the test instance");
        }

        _databaseName = $"PickC_Task10_{Guid.NewGuid():N}";
        Console.WriteLine($"SQL Server OTP test database created: {_databaseName}");
        await using (var createCommand = master.CreateCommand())
        {
            createCommand.CommandText = $"CREATE DATABASE [{_databaseName}];";
            await createCommand.ExecuteNonQueryAsync();
        }

        ConnectionString = $"Server=localhost;Database={_databaseName};Trusted_Connection=True;TrustServerCertificate=True;";
        var options = new DbContextOptionsBuilder<IdentityDbContext>().UseSqlServer(ConnectionString).Options;
        await using var context = new IdentityDbContext(options);
        await context.Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync()
    {
        if (string.IsNullOrWhiteSpace(_databaseName))
            return;

        await using var master = new SqlConnection("Server=localhost;Database=master;Trusted_Connection=True;TrustServerCertificate=True;");
        await master.OpenAsync();
        await using var dropCommand = master.CreateCommand();
        dropCommand.CommandText = $"ALTER DATABASE [{_databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{_databaseName}];";
        await dropCommand.ExecuteNonQueryAsync();
        Console.WriteLine($"SQL Server OTP test database dropped: {_databaseName}");
    }
}
