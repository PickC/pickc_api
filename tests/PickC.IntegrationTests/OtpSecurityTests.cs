using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PickC.Modules.Identity.Application.Services;
using PickC.Modules.Identity.Application.DTOs;
using PickC.Modules.Identity.Api.Controllers;
using PickC.Modules.Identity.Domain.Entities;
using PickC.Modules.Identity.Infrastructure.Data;
using PickC.Modules.Identity.Infrastructure.Repositories;
using PickC.Modules.Master.Infrastructure.Data;

namespace PickC.IntegrationTests;

public sealed class OtpSecurityTests
{
    private static readonly string TestKey = Convert.ToBase64String(Enumerable.Range(0, 32).Select(value => (byte)value).ToArray());

    [Fact]
    public void GenerateOtp_ReturnsSixNumericDigits()
    {
        var generator = new SecureOtpCodeGenerator();

        var values = Enumerable.Range(0, 100).Select(_ => generator.Generate()).ToArray();

        values.Should().OnlyContain(value => Regex.IsMatch(value, "^\\d{6}$"));
    }

    [Fact]
    public void FormatOtp_PreservesLeadingZeros()
    {
        SecureOtpCodeGenerator.FormatOtp(7).Should().Be("000007");
        SecureOtpCodeGenerator.FormatOtp(42).Should().Be("000042");
    }

    [Fact]
    public void OtpVerifier_BindsChallengeContextAndReturnsSha256Length()
    {
        var verifier = CreateVerifier();
        var challengeId = Guid.NewGuid();

        var first = verifier.Create(challengeId, "+919876543210", "SIGNUP", "123456", 1);
        var differentChallenge = verifier.Create(Guid.NewGuid(), "+919876543210", "SIGNUP", "123456", 1);
        var differentMobile = verifier.Create(challengeId, "+919876543211", "SIGNUP", "123456", 1);
        var differentPurpose = verifier.Create(challengeId, "+919876543210", "OTHER", "123456", 1);
        var differentOtp = verifier.Create(challengeId, "+919876543210", "SIGNUP", "123457", 1);

        first.Should().HaveCount(32);
        differentChallenge.Should().NotEqual(first);
        differentMobile.Should().NotEqual(first);
        differentPurpose.Should().NotEqual(first);
        differentOtp.Should().NotEqual(first);
    }

    [Fact]
    public async Task CreateSignupChallenge_InitializesSecureChallengeFields()
    {
        await using var context = CreateIdentityContext();
        var service = new OtpService(
            new SecureOtpCodeGenerator(),
            CreateVerifier(),
            new PhoneOtpChallengeRepository(context),
            CreateGrantTokenService());

        var before = DateTime.UtcNow;
        var challenge = await service.CreateSignupChallengeAsync(" +919876543210 ");
        var after = DateTime.UtcNow;

        challenge.NormalizedMobileNumber.Should().Be("+919876543210");
        challenge.OtpVerifier.Should().HaveCount(32);
        challenge.VerifierKeyVersion.Should().Be(1);
        challenge.IssuedAtUtc.Should().BeOnOrAfter(before).And.BeOnOrBefore(after);
        challenge.ExpiresAtUtc.Should().BeCloseTo(challenge.IssuedAtUtc.AddMinutes(5), TimeSpan.FromMilliseconds(10));
        challenge.AttemptCount.Should().Be(0);
        challenge.SendCount.Should().Be(1);
        challenge.Purpose.Should().Be("SIGNUP");
        challenge.ChallengeStatus.Should().Be("PENDING");
        challenge.ResendAvailableAtUtc.Should().BeCloseTo(challenge.IssuedAtUtc.AddSeconds(60), TimeSpan.FromMilliseconds(10));
        challenge.ConsumedAtUtc.Should().BeNull();
        challenge.OtpVerifier.Should().HaveCount(32, "only a 32-byte HMAC verifier is persisted");
    }

    [Fact]
    public async Task DeliveryUnavailable_DoesNotCreateChallengeOrCustomer()
    {
        await using var identityContext = CreateIdentityContext();
        await using var masterContext = new MasterDbContext(
            new DbContextOptionsBuilder<MasterDbContext>()
                .UseInMemoryDatabase($"Master-{Guid.NewGuid():N}")
                .Options);
        var service = new OtpService(
            new SecureOtpCodeGenerator(),
            CreateVerifier(),
            new PhoneOtpChallengeRepository(identityContext),
            CreateGrantTokenService());

        var result = await service.RequestOtpAsync("+919876543210", "CUSTOMER");

        result.IsAvailable.Should().BeFalse();
        (await identityContext.PhoneOtpChallenges.CountAsync()).Should().Be(0);
        (await masterContext.Customers.CountAsync(c => c.MobileNo == "+919876543210")).Should().Be(0);
    }

    [Fact]
    public async Task SendEndpoint_ReturnsDeliveryUnavailableWithoutOtpOrSuccessClaim()
    {
        using var factory = new PickCApiFactory();
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/auth/otp/send", new
        {
            mobileNo = "+919876543210",
            userType = "CUSTOMER"
        });
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        body.Should().Contain("delivery unavailable");
        body.Should().NotContain("OTP sent successfully");
        Regex.IsMatch(body, "\\b\\d{6}\\b").Should().BeFalse();
    }

    [Fact]
    public async Task VerifyEndpoint_RejectsMissingChallengeWithoutOtpLeakage()
    {
        using var factory = new PickCApiFactory();
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/auth/otp/verify", new
        {
            mobileNo = "+919876543210",
            otp = "123456",
            userType = "CUSTOMER"
        });

        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        body.Should().Contain("OTP challenge was not found");
        body.Should().NotContain("123456");
        body.Should().NotContain("signupToken");
        body.Should().NotContain("expiresInSeconds");
    }

    [Fact]
    public async Task VerifyEndpoint_PreservesVerifiedFieldAndReturnsGrantOnlyOnSuccess()
    {
        const string token = "test-token-value";
        var controller = new OtpController(new StubOtpService(OtpVerificationResult.SuccessWithGrant(token)));

        var response = await controller.VerifyOtp(
            new OtpVerifyRequest { MobileNo = "+919876543210", Otp = "123456", UserType = "CUSTOMER" },
            CancellationToken.None);

        var json = JsonSerializer.Serialize(((OkObjectResult)response).Value);
        json.Should().Contain("\"verified\":true");
        json.Should().Contain($"\"signupToken\":\"{token}\"");
        json.Should().Contain("\"expiresInSeconds\":600");
    }

    [Fact]
    public async Task VerifyOtp_AcceptsCorrectOtpAndNormalizesMobileNumber()
    {
        var repository = new AtomicChallengeRepository();
        var service = CreateTestService(repository);
        await service.CreateSignupChallengeAsync(" +919876543210 ");

        var result = await service.VerifyOtpAsync("+919876543210", "123456");

        result.Verified.Should().BeTrue();
        result.SignupToken.Should().NotBeNullOrWhiteSpace();
        repository.Challenge!.ChallengeStatus.Should().Be("CONSUMED");
        repository.Challenge.ConsumedAtUtc.Should().NotBeNull();
    }

    [Fact]
    public async Task VerifyOtp_RejectsIncorrectOtpAndIncrementsAttempts()
    {
        var repository = new AtomicChallengeRepository();
        var service = CreateTestService(repository);
        await service.CreateSignupChallengeAsync("+919876543210");

        var result = await service.VerifyOtpAsync("+919876543210", "654321");

        result.Should().Be(OtpVerificationResult.Invalid);
        repository.Challenge!.AttemptCount.Should().Be(1);
        repository.Challenge.ChallengeStatus.Should().Be("PENDING");
    }

    [Fact]
    public async Task VerifyOtp_RejectsExpiredConsumedLockedAndSupersededChallenges()
    {
        foreach (var status in new[] { "CONSUMED", "LOCKED", "SUPERSEDED" })
        {
            var repository = new AtomicChallengeRepository();
            repository.Seed(CreateSeedChallenge(status: status));
            var result = await CreateTestService(repository).VerifyOtpAsync("+919876543210", "123456");

            result.Code.Should().Be(status switch
            {
                "CONSUMED" => "CONSUMED",
                "LOCKED" => "LOCKED",
                _ => "SUPERSEDED"
            });
        }

        var expiredRepository = new AtomicChallengeRepository();
        expiredRepository.Seed(CreateSeedChallenge(expiresAtUtc: DateTime.UtcNow.AddMinutes(-1)));

        (await CreateTestService(expiredRepository).VerifyOtpAsync("+919876543210", "123456"))
            .Should().Be(OtpVerificationResult.Expired);
    }

    [Fact]
    public async Task VerifyOtp_LocksAfterFiveIncorrectAttemptsAndRejectsFurtherAttempts()
    {
        var repository = new AtomicChallengeRepository();
        var service = CreateTestService(repository);
        await service.CreateSignupChallengeAsync("+919876543210");

        var results = new List<OtpVerificationResult>();
        for (var i = 0; i < 5; i++)
            results.Add(await service.VerifyOtpAsync("+919876543210", "654321"));

        results.Take(4).Should().OnlyContain(result => result == OtpVerificationResult.Invalid);
        results[4].Should().Be(OtpVerificationResult.Locked);
        repository.Challenge!.AttemptCount.Should().Be(5);
        repository.Challenge.ChallengeStatus.Should().Be("LOCKED");
        (await service.VerifyOtpAsync("+919876543210", "123456"))
            .Should().Be(OtpVerificationResult.Locked);
    }

    [Fact]
    public async Task VerifyOtp_PreventsReplay()
    {
        var repository = new AtomicChallengeRepository();
        var service = CreateTestService(repository);
        await service.CreateSignupChallengeAsync("+919876543210");

        (await service.VerifyOtpAsync("+919876543210", "123456"))
            .Verified.Should().BeTrue();
        (await service.VerifyOtpAsync("+919876543210", "123456"))
            .Should().Be(OtpVerificationResult.Consumed);
    }

    [Fact]
    public async Task VerifyOtp_UsesHmacMismatchAsIncorrectAttempt()
    {
        var repository = new AtomicChallengeRepository();
        repository.Seed(CreateSeedChallenge(otp: "654321"));

        var result = await CreateTestService(repository).VerifyOtpAsync("+919876543210", "123456");

        result.Should().Be(OtpVerificationResult.Invalid);
        repository.Challenge!.AttemptCount.Should().Be(1);
    }

    [Fact]
    public async Task VerifyOtp_ConcurrentRequestsAllowOnlyOneSuccess()
    {
        var repository = new AtomicChallengeRepository();
        var service = CreateTestService(repository);
        await service.CreateSignupChallengeAsync("+919876543210");

        var results = await Task.WhenAll(Enumerable.Range(0, 20)
            .Select(_ => service.VerifyOtpAsync("+919876543210", "123456")));

        results.Count(result => result.Verified).Should().Be(1);
        results.Count(result => result.Code == "CONSUMED").Should().Be(19);
        repository.Challenge!.ChallengeStatus.Should().Be("CONSUMED");
    }

    [Fact]
    public async Task VerifyOtp_ConcurrentIncorrectRequestsCannotExceedFiveAttempts()
    {
        var repository = new AtomicChallengeRepository();
        var service = CreateTestService(repository);
        await service.CreateSignupChallengeAsync("+919876543210");

        var results = await Task.WhenAll(Enumerable.Range(0, 20)
            .Select(_ => service.VerifyOtpAsync("+919876543210", "654321")));

        results.Should().OnlyContain(result => result.Code == "INVALID" || result.Code == "LOCKED");
        repository.Challenge!.AttemptCount.Should().Be(5);
        repository.Challenge.ChallengeStatus.Should().Be("LOCKED");
    }

    [Fact]
    public async Task PrepareSignupOtp_CreatesFirstChallengeWithoutReturningOtp()
    {
        var repository = new AtomicChallengeRepository();
        var result = await CreateTestService(repository, new SequenceOtpCodeGenerator("123456"))
            .PrepareSignupOtpAsync(" +919876543210 ");

        result.IsAllowed.Should().BeTrue();
        result.Code.Should().Be("OTP_PREPARED");
        result.Challenge.Should().NotBeNull();
        result.Challenge!.SendCount.Should().Be(1);
        result.Message.Should().NotContain("123456");
    }

    [Fact]
    public async Task PrepareSignupOtp_RejectsResendDuringCooldown()
    {
        var repository = new AtomicChallengeRepository();
        var service = CreateTestService(repository, new SequenceOtpCodeGenerator("123456", "654321"));
        await service.PrepareSignupOtpAsync("+919876543210");

        var result = await service.PrepareSignupOtpAsync("+919876543210");

        result.IsAllowed.Should().BeFalse();
        result.Code.Should().Be("OTP_COOLDOWN");
        repository.Challenge!.SendCount.Should().Be(1);
    }

    [Fact]
    public async Task PrepareSignupOtp_AllowsResendAfterCooldownAndInvalidatesPreviousVerifier()
    {
        var repository = new AtomicChallengeRepository();
        var service = CreateTestService(repository, new SequenceOtpCodeGenerator("123456", "654321"));
        var first = await service.PrepareSignupOtpAsync("+919876543210");
        var previousVerifier = repository.Challenge!.OtpVerifier.ToArray();
        repository.Challenge.ResendAvailableAtUtc = DateTime.UtcNow.AddSeconds(-1);

        var result = await service.PrepareSignupOtpAsync("+919876543210");

        result.IsAllowed.Should().BeTrue();
        result.Challenge!.SendCount.Should().Be(2);
        result.Challenge.OtpVerifier.Should().NotEqual(previousVerifier);
        result.Challenge.ChallengeId.Should().Be(first.Challenge!.ChallengeId);
        result.Challenge.ExpiresAtUtc.Should().BeAfter(DateTime.UtcNow.AddMinutes(4));

        (await service.VerifyOtpAsync("+919876543210", "123456"))
            .Should().Be(OtpVerificationResult.Invalid);
        (await service.VerifyOtpAsync("+919876543210", "654321"))
            .Verified.Should().BeTrue();
    }

    [Fact]
    public async Task PrepareSignupOtp_EnforcesFiveSendLimit()
    {
        var repository = new AtomicChallengeRepository();
        var service = CreateTestService(repository, new SequenceOtpCodeGenerator("123456", "654321", "111111", "222222", "333333", "444444"));
        await service.PrepareSignupOtpAsync("+919876543210");

        for (var i = 0; i < 4; i++)
        {
            repository.Challenge!.ResendAvailableAtUtc = DateTime.UtcNow.AddSeconds(-1);
            (await service.PrepareSignupOtpAsync("+919876543210")).IsAllowed.Should().BeTrue();
        }

        repository.Challenge!.ResendAvailableAtUtc = DateTime.UtcNow.AddSeconds(-1);
        var result = await service.PrepareSignupOtpAsync("+919876543210");

        result.Should().Be(OtpChallengePreparationResult.RateLimited);
        repository.Challenge.SendCount.Should().Be(5);
    }

    [Fact]
    public async Task PrepareSignupOtp_EnforcesRollingWindowAcrossExpiredChallenges()
    {
        var repository = new AtomicChallengeRepository();
        var service = CreateTestService(repository, new SequenceOtpCodeGenerator("123456", "654321"));
        await service.PrepareSignupOtpAsync("+919876543210");
        repository.Challenge!.SendCount = 5;
        repository.Challenge.ExpiresAtUtc = DateTime.UtcNow.AddMinutes(-1);
        repository.Challenge.LastSentAtUtc = DateTime.UtcNow.AddMinutes(-10);

        var withinWindow = await service.PrepareSignupOtpAsync("+919876543210");

        withinWindow.Should().Be(OtpChallengePreparationResult.RateLimited);
        repository.Challenge.ChallengeStatus.Should().Be("PENDING");
    }

    [Fact]
    public async Task PrepareSignupOtp_AllowsReplacementAfterRollingWindowExpires()
    {
        var repository = new AtomicChallengeRepository();
        var service = CreateTestService(repository, new SequenceOtpCodeGenerator("123456", "654321"));
        await service.PrepareSignupOtpAsync("+919876543210");
        var oldChallengeId = repository.Challenge!.ChallengeId;
        repository.Challenge.SendCount = 5;
        repository.Challenge.ExpiresAtUtc = DateTime.UtcNow.AddMinutes(-1);
        repository.Challenge.LastSentAtUtc = DateTime.UtcNow.AddHours(-1).AddSeconds(-1);

        var result = await service.PrepareSignupOtpAsync("+919876543210");

        result.IsAllowed.Should().BeTrue();
        result.Challenge!.ChallengeId.Should().NotBe(oldChallengeId);
        result.Challenge.SendCount.Should().Be(1);
    }

    [Fact]
    public async Task PrepareSignupOtp_ConcurrentRequestsCannotBypassCooldownOrSendLimit()
    {
        var repository = new AtomicChallengeRepository();
        var service = CreateTestService(repository, new SequenceOtpCodeGenerator(
            "123456", "654321", "111111", "222222", "333333", "444444", "555555", "666666"));
        await service.PrepareSignupOtpAsync("+919876543210");
        repository.Challenge!.ResendAvailableAtUtc = DateTime.UtcNow.AddSeconds(-1);

        var results = await Task.WhenAll(Enumerable.Range(0, 20)
            .Select(_ => service.PrepareSignupOtpAsync("+919876543210")));

        results.Count(result => result.IsAllowed).Should().Be(1);
        results.Count(result => result.Code == "OTP_COOLDOWN").Should().Be(19);
        repository.Challenge.SendCount.Should().Be(2);
    }

    private static OtpService CreateTestService(
        AtomicChallengeRepository repository,
        IOtpCodeGenerator? generator = null) =>
        new(generator ?? new FixedOtpCodeGenerator(), CreateVerifier(), repository, CreateGrantTokenService());

    private static SignupGrantTokenService CreateGrantTokenService() => new(Options.Create(new SignupGrantSecurityOptions
    {
        ActiveKeyVersion = 7,
        Keys = new Dictionary<byte, string> { [7] = TestKey }
    }));

    private static PhoneOtpChallenge CreateSeedChallenge(
        string status = "PENDING",
        string otp = "123456",
        DateTime? expiresAtUtc = null)
    {
        var challengeId = Guid.NewGuid();
        var mobile = "+919876543210";
        var issuedAt = DateTime.UtcNow.AddMinutes(-1);
        return new PhoneOtpChallenge
        {
            ChallengeId = challengeId,
            NormalizedMobileNumber = mobile,
            OtpVerifier = CreateVerifier().Create(challengeId, mobile, "SIGNUP", otp, 1),
            VerifierKeyVersion = 1,
            IssuedAtUtc = issuedAt,
            ExpiresAtUtc = expiresAtUtc ?? issuedAt.AddMinutes(5),
            AttemptCount = status == "LOCKED" ? (byte)5 : (byte)0,
            ConsumedAtUtc = status == "CONSUMED" ? DateTime.UtcNow : null,
            LastSentAtUtc = issuedAt,
            ResendAvailableAtUtc = issuedAt.AddSeconds(60),
            SendCount = 1,
            Purpose = "SIGNUP",
            ChallengeStatus = status,
            Version = [1]
        };
    }

    private static OtpVerifier CreateVerifier() => new(Options.Create(new OtpSecurityOptions
    {
        ActiveVerifierKeyVersion = 1,
        VerifierKeys = new Dictionary<byte, string> { [1] = TestKey }
    }));

    private static IdentityDbContext CreateIdentityContext()
    {
        return new IdentityDbContext(
            new DbContextOptionsBuilder<IdentityDbContext>()
                .UseInMemoryDatabase($"Identity-{Guid.NewGuid():N}")
                .Options);
    }

    private sealed class FixedOtpCodeGenerator : IOtpCodeGenerator
    {
        public string Generate(int length = 6) => length == 6 ? "123456" : throw new ArgumentOutOfRangeException(nameof(length));
    }

    private sealed class StubOtpService(OtpVerificationResult verificationResult) : IOtpService
    {
        public string GenerateOtp(int length = 6) => throw new NotSupportedException();
        public Task<OtpDeliveryResult> RequestOtpAsync(string mobileNo, string userType, CancellationToken ct = default) =>
            Task.FromResult(OtpDeliveryResult.Unavailable);
        public Task<PhoneOtpChallenge> CreateSignupChallengeAsync(string mobileNo, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<OtpChallengePreparationResult> PrepareSignupOtpAsync(string mobileNo, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<OtpVerificationResult> VerifyOtpAsync(string mobileNo, string otp, CancellationToken ct = default) =>
            Task.FromResult(verificationResult);
    }

    private sealed class SequenceOtpCodeGenerator(params string[] values) : IOtpCodeGenerator
    {
        private readonly Queue<string> _values = new(values);
        private readonly object _gate = new();

        public string Generate(int length = 6)
        {
            if (length != 6)
                throw new InvalidOperationException("Only six-digit test OTPs are supported.");

            lock (_gate)
                return _values.Count == 0 ? "999999" : _values.Dequeue();
        }
    }

    /// <summary>
    /// Models the production repository contract: every mutation is a conditional
    /// compare-and-swap against the current row version and is serialized by the
    /// database-equivalent critical section. This is intentionally not EF InMemory.
    /// </summary>
    private sealed class AtomicChallengeRepository : IPhoneOtpChallengeRepository
    {
        private readonly SemaphoreSlim _gate = new(1, 1);

        public PhoneOtpChallenge? Challenge { get; private set; }
        public List<SignupVerificationGrant> Grants { get; } = [];

        public void Seed(PhoneOtpChallenge challenge) => Challenge = Clone(challenge);

        public async Task<OtpChallengeSendResult> TryCreateOrResendSignupChallengeAsync(
            PhoneOtpChallenge proposedChallenge,
            DateTime nowUtc,
            DateTime rollingWindowStartUtc,
            Func<Guid, byte[]> verifierFactory,
            CancellationToken ct = default)
        {
            await _gate.WaitAsync(ct);
            try
            {
                var rollingSendCount = Challenge is not null && Challenge.LastSentAtUtc >= rollingWindowStartUtc
                    ? Challenge.SendCount
                    : 0;
                if (rollingSendCount >= 5)
                    return new OtpChallengeSendResult(OtpChallengeSendOutcome.RateLimited, null);

                if (Challenge is { ChallengeStatus: "PENDING" } active && active.ExpiresAtUtc > nowUtc)
                {
                    if (active.ResendAvailableAtUtc > nowUtc)
                        return new OtpChallengeSendResult(OtpChallengeSendOutcome.Cooldown, null, active.ResendAvailableAtUtc);
                    if (active.SendCount >= 5)
                        return new OtpChallengeSendResult(OtpChallengeSendOutcome.RateLimited, null);

                    active.OtpVerifier = verifierFactory(active.ChallengeId);
                    active.VerifierKeyVersion = proposedChallenge.VerifierKeyVersion;
                    active.IssuedAtUtc = nowUtc;
                    active.ExpiresAtUtc = proposedChallenge.ExpiresAtUtc;
                    active.AttemptCount = 0;
                    active.ConsumedAtUtc = null;
                    active.LastSentAtUtc = nowUtc;
                    active.ResendAvailableAtUtc = proposedChallenge.ResendAvailableAtUtc;
                    active.SendCount++;
                    IncrementVersion();
                    return new OtpChallengeSendResult(OtpChallengeSendOutcome.Resent, Clone(active));
                }

                if (Challenge is { ChallengeStatus: "PENDING" } expired && expired.ExpiresAtUtc <= nowUtc)
                    expired.ChallengeStatus = "EXPIRED";

                proposedChallenge.Version = [1];
                Challenge = Clone(proposedChallenge);
                return new OtpChallengeSendResult(OtpChallengeSendOutcome.Created, Clone(Challenge));
            }
            finally { _gate.Release(); }
        }

        public async Task AddAsync(PhoneOtpChallenge challenge, CancellationToken ct = default)
        {
            await _gate.WaitAsync(ct);
            try
            {
                challenge.Version = [1];
                Challenge = Clone(challenge);
            }
            finally { _gate.Release(); }
        }

        public async Task<PhoneOtpChallenge?> FindLatestSignupAsync(string normalizedMobileNumber, CancellationToken ct = default)
        {
            await _gate.WaitAsync(ct);
            try
            {
                return Challenge is { Purpose: "SIGNUP" } challenge && challenge.NormalizedMobileNumber == normalizedMobileNumber
                    ? Clone(challenge)
                    : null;
            }
            finally { _gate.Release(); }
        }

        public async Task<bool> TryConsumeAsync(Guid challengeId, byte[] version, DateTime consumedAtUtc, DateTime nowUtc, CancellationToken ct = default)
        {
            await _gate.WaitAsync(ct);
            try
            {
                if (!CanMutate(challengeId, version, nowUtc)) return false;
                Challenge!.ChallengeStatus = "CONSUMED";
                Challenge.ConsumedAtUtc = consumedAtUtc;
                IncrementVersion();
                return true;
            }
            finally { _gate.Release(); }
        }

        public async Task<SignupGrantPersistOutcome> TryConsumeAndCreateSignupGrantAsync(
            Guid challengeId, byte[] version, DateTime consumedAtUtc, DateTime nowUtc,
            SignupVerificationGrant grant, CancellationToken ct = default)
        {
            await _gate.WaitAsync(ct);
            try
            {
                if (!CanMutate(challengeId, version, nowUtc))
                    return SignupGrantPersistOutcome.ChallengeChanged;

                foreach (var expired in Grants.Where(item => item.NormalizedMobileNumber == grant.NormalizedMobileNumber &&
                             item.GrantStatus == "PENDING" && item.ExpiresAtUtc <= nowUtc))
                    expired.GrantStatus = "EXPIRED";

                if (Grants.Any(item => item.NormalizedMobileNumber == grant.NormalizedMobileNumber && item.GrantStatus == "PENDING"))
                    return SignupGrantPersistOutcome.ExistingPendingGrant;

                Challenge!.ChallengeStatus = "CONSUMED";
                Challenge.ConsumedAtUtc = consumedAtUtc;
                IncrementVersion();
                Grants.Add(grant);
                return SignupGrantPersistOutcome.Created;
            }
            finally { _gate.Release(); }
        }

        public async Task<bool> TryRegisterFailedAttemptAsync(Guid challengeId, byte[] version, DateTime nowUtc, CancellationToken ct = default)
        {
            await _gate.WaitAsync(ct);
            try
            {
                if (!CanMutate(challengeId, version, nowUtc) || Challenge!.AttemptCount >= 5) return false;
                Challenge.AttemptCount++;
                if (Challenge.AttemptCount >= 5) Challenge.ChallengeStatus = "LOCKED";
                IncrementVersion();
                return true;
            }
            finally { _gate.Release(); }
        }

        private bool CanMutate(Guid challengeId, byte[] version, DateTime nowUtc) =>
            Challenge is { Purpose: "SIGNUP", ChallengeStatus: "PENDING", ConsumedAtUtc: null } challenge &&
            challenge.ChallengeId == challengeId && challenge.ExpiresAtUtc > nowUtc &&
            challenge.Version.SequenceEqual(version);

        private void IncrementVersion() => Challenge!.Version = [unchecked((byte)(Challenge.Version[0] + 1))];

        private static PhoneOtpChallenge Clone(PhoneOtpChallenge source) => new()
        {
            ChallengeId = source.ChallengeId,
            NormalizedMobileNumber = source.NormalizedMobileNumber,
            OtpVerifier = source.OtpVerifier.ToArray(),
            VerifierKeyVersion = source.VerifierKeyVersion,
            IssuedAtUtc = source.IssuedAtUtc,
            ExpiresAtUtc = source.ExpiresAtUtc,
            AttemptCount = source.AttemptCount,
            ConsumedAtUtc = source.ConsumedAtUtc,
            LastSentAtUtc = source.LastSentAtUtc,
            ResendAvailableAtUtc = source.ResendAvailableAtUtc,
            SendCount = source.SendCount,
            Purpose = source.Purpose,
            ChallengeStatus = source.ChallengeStatus,
            Version = source.Version.ToArray()
        };
    }
}
