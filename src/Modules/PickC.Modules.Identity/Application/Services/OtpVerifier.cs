using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace PickC.Modules.Identity.Application.Services;

public interface IOtpVerifier
{
    byte ActiveKeyVersion { get; }
    byte[] Create(Guid challengeId, string normalizedMobileNumber, string purpose, string otp, byte keyVersion);
}

public sealed class OtpVerifier : IOtpVerifier
{
    private readonly OtpSecurityOptions _options;

    public OtpVerifier(IOptions<OtpSecurityOptions> options)
    {
        _options = options.Value;
    }

    public byte ActiveKeyVersion => _options.ActiveVerifierKeyVersion;

    public byte[] Create(Guid challengeId, string normalizedMobileNumber, string purpose, string otp, byte keyVersion)
    {
        if (challengeId == Guid.Empty)
            throw new ArgumentException("Challenge ID is required.", nameof(challengeId));
        if (string.IsNullOrWhiteSpace(normalizedMobileNumber))
            throw new ArgumentException("Normalized mobile number is required.", nameof(normalizedMobileNumber));
        if (string.IsNullOrWhiteSpace(purpose))
            throw new ArgumentException("Purpose is required.", nameof(purpose));
        if (otp is not { Length: 6 } || !otp.All(char.IsDigit))
            throw new ArgumentException("OTP must contain six numeric digits.", nameof(otp));

        var key = LoadKey(keyVersion);
        var payload = string.Join('\n', challengeId.ToString("D"), normalizedMobileNumber, purpose, otp);
        return HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(payload));
    }

    private byte[] LoadKey(byte keyVersion)
    {
        if (!_options.VerifierKeys.TryGetValue(keyVersion, out var encodedKey) || string.IsNullOrWhiteSpace(encodedKey))
            throw new InvalidOperationException($"OTP verifier key version {keyVersion} is not configured.");

        try
        {
            var key = Convert.FromBase64String(encodedKey);
            if (key.Length < 32)
                throw new InvalidOperationException("OTP verifier keys must contain at least 32 bytes.");

            return key;
        }
        catch (FormatException exception)
        {
            throw new InvalidOperationException("OTP verifier key configuration is not valid base64.", exception);
        }
    }
}
