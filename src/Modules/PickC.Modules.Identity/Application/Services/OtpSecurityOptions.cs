namespace PickC.Modules.Identity.Application.Services;

/// <summary>Configuration for externally managed OTP HMAC verifier keys.</summary>
public sealed class OtpSecurityOptions
{
    public const string SectionName = "OtpSecurity";
    public byte ActiveVerifierKeyVersion { get; init; } = 1;
    public Dictionary<byte, string> VerifierKeys { get; init; } = [];
}
