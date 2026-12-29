namespace PickC.Modules.Identity.Domain.Entities;

/// <summary>Persists only the verifier for a short-lived customer signup token.</summary>
public sealed class SignupVerificationGrant
{
    public Guid GrantId { get; set; }
    public Guid OtpChallengeId { get; set; }
    public string NormalizedMobileNumber { get; set; } = string.Empty;
    public byte[] TokenVerifier { get; set; } = [];
    public byte VerifierKeyVersion { get; set; }
    public string Purpose { get; set; } = "SIGNUP";
    public DateTime IssuedAtUtc { get; set; }
    public DateTime ExpiresAtUtc { get; set; }
    public DateTime? ConsumedAtUtc { get; set; }
    public string GrantStatus { get; set; } = "PENDING";
    public byte[] Version { get; set; } = [];
}
