namespace PickC.Modules.Identity.Domain.Entities;

/// <summary>Stores a server-side verifier for a customer signup OTP challenge.</summary>
public sealed class PhoneOtpChallenge
{
    public Guid ChallengeId { get; set; }
    public string NormalizedMobileNumber { get; set; } = string.Empty;
    public byte[] OtpVerifier { get; set; } = [];
    public byte VerifierKeyVersion { get; set; }
    public DateTime IssuedAtUtc { get; set; }
    public DateTime ExpiresAtUtc { get; set; }
    public byte AttemptCount { get; set; }
    public DateTime? ConsumedAtUtc { get; set; }
    public DateTime LastSentAtUtc { get; set; }
    public DateTime ResendAvailableAtUtc { get; set; }
    public byte SendCount { get; set; }
    public string Purpose { get; set; } = string.Empty;
    public string ChallengeStatus { get; set; } = string.Empty;
    public byte[] Version { get; set; } = [];
}
