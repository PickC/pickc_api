using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using PickC.Modules.Identity.Domain.Entities;

namespace PickC.Modules.Identity.Application.Services;

public sealed record IssuedSignupGrant(SignupVerificationGrant Grant, string Token);

public interface ISignupGrantTokenService
{
    byte ActiveKeyVersion { get; }
    IssuedSignupGrant Create(Guid otpChallengeId, string normalizedMobileNumber, DateTime issuedAtUtc);
}

public sealed class SignupGrantTokenService : ISignupGrantTokenService
{
    private const string Purpose = "SIGNUP";
    private const string DomainSeparator = "PickC:SignupVerificationGrant:HMAC-SHA256:v1";
    private readonly SignupGrantSecurityOptions _options;

    public SignupGrantTokenService(IOptions<SignupGrantSecurityOptions> options) => _options = options.Value;

    public byte ActiveKeyVersion => _options.ActiveKeyVersion;

    public IssuedSignupGrant Create(Guid otpChallengeId, string normalizedMobileNumber, DateTime issuedAtUtc)
    {
        if (otpChallengeId == Guid.Empty)
            throw new ArgumentException("OTP challenge ID is required.", nameof(otpChallengeId));
        if (issuedAtUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("Grant issuance time must be UTC.", nameof(issuedAtUtc));

        var grantId = Guid.NewGuid();
        var secret = RandomNumberGenerator.GetBytes(32);
        var keyVersion = ActiveKeyVersion;
        var rawToken = new byte[16 + secret.Length];
        grantId.TryWriteBytes(rawToken.AsSpan(0, 16));
        secret.CopyTo(rawToken.AsSpan(16));
        var token = WebEncoders.Base64UrlEncode(rawToken);

        var payload = string.Join('\n',
            DomainSeparator,
            grantId.ToString("D"),
            otpChallengeId.ToString("D"),
            normalizedMobileNumber,
            Purpose,
            Convert.ToBase64String(secret));
        var verifier = HMACSHA256.HashData(LoadKey(keyVersion), Encoding.UTF8.GetBytes(payload));
        CryptographicOperations.ZeroMemory(secret);
        CryptographicOperations.ZeroMemory(rawToken);

        return new IssuedSignupGrant(new SignupVerificationGrant
        {
            GrantId = grantId,
            OtpChallengeId = otpChallengeId,
            NormalizedMobileNumber = normalizedMobileNumber,
            TokenVerifier = verifier,
            VerifierKeyVersion = keyVersion,
            Purpose = Purpose,
            IssuedAtUtc = issuedAtUtc,
            ExpiresAtUtc = issuedAtUtc.AddMinutes(10),
            ConsumedAtUtc = null,
            GrantStatus = "PENDING"
        }, token);
    }

    private byte[] LoadKey(byte version)
    {
        if (!_options.Keys.TryGetValue(version, out var encoded) || string.IsNullOrWhiteSpace(encoded))
            throw new InvalidOperationException($"Signup grant HMAC key version {version} is not configured.");

        try
        {
            var key = Convert.FromBase64String(encoded);
            if (key.Length < 32)
                throw new InvalidOperationException("Signup grant HMAC keys must contain at least 32 bytes.");
            return key;
        }
        catch (FormatException exception)
        {
            throw new InvalidOperationException("Signup grant HMAC key configuration is not valid base64.", exception);
        }
    }
}
