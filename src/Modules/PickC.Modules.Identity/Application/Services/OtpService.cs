using PickC.Modules.Identity.Domain.Entities;
using PickC.Modules.Identity.Infrastructure.Repositories;
using System.Security.Cryptography;

namespace PickC.Modules.Identity.Application.Services;

public interface IOtpService
{
    string GenerateOtp(int length = 6);
    Task<OtpDeliveryResult> RequestOtpAsync(string mobileNo, string userType, CancellationToken ct = default);
    Task<PhoneOtpChallenge> CreateSignupChallengeAsync(string mobileNo, CancellationToken ct = default);
    Task<OtpChallengePreparationResult> PrepareSignupOtpAsync(string mobileNo, CancellationToken ct = default);
    Task<OtpVerificationResult> VerifyOtpAsync(string mobileNo, string otp, CancellationToken ct = default);
}

public sealed record OtpDeliveryResult(bool IsAvailable, string Code, string Message)
{
    public static OtpDeliveryResult Unavailable { get; } =
        new(false, "OTP_DELIVERY_UNAVAILABLE", "OTP delivery is not available yet.");
}

public sealed record OtpChallengePreparationResult(
    bool IsAllowed,
    string Code,
    string Message,
    PhoneOtpChallenge? Challenge = null,
    DateTime? ResendAvailableAtUtc = null)
{
    public static OtpChallengePreparationResult Created(PhoneOtpChallenge challenge) =>
        new(true, "OTP_PREPARED", "OTP challenge prepared", challenge);

    public static OtpChallengePreparationResult Resent(PhoneOtpChallenge challenge) =>
        new(true, "OTP_PREPARED", "OTP challenge prepared", challenge);

    public static OtpChallengePreparationResult Cooldown(DateTime availableAtUtc) =>
        new(false, "OTP_COOLDOWN", "OTP resend is temporarily unavailable", null, availableAtUtc);

    public static OtpChallengePreparationResult RateLimited { get; } =
        new(false, "OTP_RATE_LIMITED", "OTP requests are temporarily unavailable");
}

public sealed record OtpVerificationResult(string Code, string Message, bool Verified)
{
    public string? SignupToken { get; init; }
    public int? ExpiresInSeconds { get; init; }

    public static OtpVerificationResult SuccessWithGrant(string token) =>
        new("VERIFIED", "OTP verified successfully", true) { SignupToken = token, ExpiresInSeconds = 600 };

    public static OtpVerificationResult Missing { get; } =
        new("MISSING", "OTP challenge was not found", false);

    public static OtpVerificationResult Expired { get; } =
        new("EXPIRED", "OTP is no longer valid", false);

    public static OtpVerificationResult Consumed { get; } =
        new("CONSUMED", "OTP is no longer valid", false);

    public static OtpVerificationResult Locked { get; } =
        new("LOCKED", "OTP is no longer valid", false);

    public static OtpVerificationResult Superseded { get; } =
        new("SUPERSEDED", "OTP is no longer valid", false);

    public static OtpVerificationResult Invalid { get; } =
        new("INVALID", "OTP is invalid", false);

    public static OtpVerificationResult ExistingGrant { get; } =
        new("GRANT_EXISTS", "A signup verification is already active", false);
}

public sealed class OtpService : IOtpService
{
    private const string SignupPurpose = "SIGNUP";
    private const string PendingStatus = "PENDING";

    private readonly IOtpCodeGenerator _codeGenerator;
    private readonly IOtpVerifier _verifier;
    private readonly IPhoneOtpChallengeRepository _challengeRepository;
    private readonly ISignupGrantTokenService _signupGrantTokenService;

    public OtpService(
        IOtpCodeGenerator codeGenerator,
        IOtpVerifier verifier,
        IPhoneOtpChallengeRepository challengeRepository,
        ISignupGrantTokenService signupGrantTokenService)
    {
        _codeGenerator = codeGenerator;
        _verifier = verifier;
        _challengeRepository = challengeRepository;
        _signupGrantTokenService = signupGrantTokenService;
    }

    public string GenerateOtp(int length = 6) => _codeGenerator.Generate(length);

    public Task<OtpDeliveryResult> RequestOtpAsync(
        string mobileNo,
        string userType,
        CancellationToken ct = default)
    {
        // Delivery is intentionally unavailable until an approved provider is integrated.
        // Do not generate or persist a challenge that cannot be delivered.
        return Task.FromResult(OtpDeliveryResult.Unavailable);
    }

    public async Task<PhoneOtpChallenge> CreateSignupChallengeAsync(
        string mobileNo,
        CancellationToken ct = default)
    {
        var normalizedMobileNumber = NormalizeMobileNumber(mobileNo);
        var challengeId = Guid.NewGuid();
        var otp = GenerateOtp();
        var now = DateTime.UtcNow;
        var keyVersion = _verifier.ActiveKeyVersion;

        var challenge = new PhoneOtpChallenge
        {
            ChallengeId = challengeId,
            NormalizedMobileNumber = normalizedMobileNumber,
            OtpVerifier = _verifier.Create(challengeId, normalizedMobileNumber, SignupPurpose, otp, keyVersion),
            VerifierKeyVersion = keyVersion,
            IssuedAtUtc = now,
            ExpiresAtUtc = now.AddMinutes(5),
            AttemptCount = 0,
            ConsumedAtUtc = null,
            LastSentAtUtc = now,
            ResendAvailableAtUtc = now.AddSeconds(60),
            SendCount = 1,
            Purpose = SignupPurpose,
            ChallengeStatus = PendingStatus
        };

        await _challengeRepository.AddAsync(challenge, ct);
        return challenge;
    }

    public async Task<OtpChallengePreparationResult> PrepareSignupOtpAsync(
        string mobileNo,
        CancellationToken ct = default)
    {
        var normalizedMobileNumber = NormalizeMobileNumber(mobileNo);
        var now = DateTime.UtcNow;
        var keyVersion = _verifier.ActiveKeyVersion;
        var challengeId = Guid.NewGuid();
        var otp = GenerateOtp();
        var proposedChallenge = new PhoneOtpChallenge
        {
            ChallengeId = challengeId,
            NormalizedMobileNumber = normalizedMobileNumber,
            OtpVerifier = _verifier.Create(challengeId, normalizedMobileNumber, SignupPurpose, otp, keyVersion),
            VerifierKeyVersion = keyVersion,
            IssuedAtUtc = now,
            ExpiresAtUtc = now.AddMinutes(5),
            AttemptCount = 0,
            LastSentAtUtc = now,
            ResendAvailableAtUtc = now.AddSeconds(60),
            SendCount = 1,
            Purpose = SignupPurpose,
            ChallengeStatus = PendingStatus
        };

        // Policy: at most five OTP sends per normalized mobile number in a rolling one-hour window.
        var result = await _challengeRepository.TryCreateOrResendSignupChallengeAsync(
            proposedChallenge,
            now,
            now.AddHours(-1),
            challengeId => _verifier.Create(challengeId, normalizedMobileNumber, SignupPurpose, otp, keyVersion),
            ct);

        return result.Outcome switch
        {
            OtpChallengeSendOutcome.Created => OtpChallengePreparationResult.Created(result.Challenge!),
            OtpChallengeSendOutcome.Resent => OtpChallengePreparationResult.Resent(result.Challenge!),
            OtpChallengeSendOutcome.Cooldown => OtpChallengePreparationResult.Cooldown(result.ResendAvailableAtUtc!.Value),
            _ => OtpChallengePreparationResult.RateLimited
        };
    }

    public async Task<OtpVerificationResult> VerifyOtpAsync(
        string mobileNo,
        string otp,
        CancellationToken ct = default)
    {
        var normalizedMobileNumber = NormalizeMobileNumber(mobileNo);
        if (otp is not { Length: 6 } || !otp.All(char.IsDigit))
            return OtpVerificationResult.Invalid;

        // A failed conditional update means another request changed the rowversion.
        // Reload and retry so concurrent requests are serialized by SQL Server, not
        // by an in-memory lock.
        for (var attempt = 0; attempt < 6; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            var challenge = await _challengeRepository.FindLatestSignupAsync(normalizedMobileNumber, ct);
            if (challenge is null)
                return OtpVerificationResult.Missing;

            var now = DateTime.UtcNow;
            if (challenge.ExpiresAtUtc <= now)
                return OtpVerificationResult.Expired;

            var statusResult = challenge.ChallengeStatus switch
            {
                "CONSUMED" => OtpVerificationResult.Consumed,
                "LOCKED" => OtpVerificationResult.Locked,
                "SUPERSEDED" => OtpVerificationResult.Superseded,
                "EXPIRED" => OtpVerificationResult.Expired,
                "PENDING" => null,
                _ => OtpVerificationResult.Invalid
            };
            if (statusResult is not null)
                return statusResult;

            var expectedVerifier = _verifier.Create(
                challenge.ChallengeId,
                challenge.NormalizedMobileNumber,
                challenge.Purpose,
                otp,
                challenge.VerifierKeyVersion);

            if (CryptographicOperations.FixedTimeEquals(expectedVerifier, challenge.OtpVerifier))
            {
                // Create the bearer token before the transaction. The repository then
                // atomically consumes the OTP and stores only its HMAC verifier.
                var issuedGrant = _signupGrantTokenService.Create(
                    challenge.ChallengeId,
                    challenge.NormalizedMobileNumber,
                    now);
                var persistOutcome = await _challengeRepository.TryConsumeAndCreateSignupGrantAsync(
                    challenge.ChallengeId,
                    challenge.Version,
                    now,
                    now,
                    issuedGrant.Grant,
                    ct);
                if (persistOutcome == SignupGrantPersistOutcome.Created)
                {
                    return OtpVerificationResult.SuccessWithGrant(issuedGrant.Token);
                }

                if (persistOutcome == SignupGrantPersistOutcome.ExistingPendingGrant)
                    return OtpVerificationResult.ExistingGrant;

                continue;
            }

            if (await _challengeRepository.TryRegisterFailedAttemptAsync(
                    challenge.ChallengeId,
                    challenge.Version,
                    now,
                    ct))
            {
                return challenge.AttemptCount >= 4
                    ? OtpVerificationResult.Locked
                    : OtpVerificationResult.Invalid;
            }
        }

        return OtpVerificationResult.Invalid;
    }

    private static string NormalizeMobileNumber(string mobileNo)
    {
        if (string.IsNullOrWhiteSpace(mobileNo))
            throw new ArgumentException("Mobile number is required.", nameof(mobileNo));

        var normalized = mobileNo.Trim();
        if (normalized.Length is < 8 or > 16 || normalized[0] != '+' || normalized[1..].Any(c => c is < '0' or > '9'))
            throw new ArgumentException("Mobile number must be a valid normalized E.164 value.", nameof(mobileNo));

        return normalized;
    }
}
