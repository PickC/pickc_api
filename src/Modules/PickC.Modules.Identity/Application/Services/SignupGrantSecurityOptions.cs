namespace PickC.Modules.Identity.Application.Services;

/// <summary>Externally managed HMAC keys used to protect signup grant tokens.</summary>
public sealed class SignupGrantSecurityOptions
{
    public const string SectionName = "SignupGrantSecurity";
    public byte ActiveKeyVersion { get; init; } = 1;
    public Dictionary<byte, string> Keys { get; init; } = [];
}
