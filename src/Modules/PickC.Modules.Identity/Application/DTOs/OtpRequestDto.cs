using System.ComponentModel.DataAnnotations;

namespace PickC.Modules.Identity.Application.DTOs;

/// <summary>Requests OTP delivery for a customer or driver mobile number.</summary>
public sealed record OtpSendRequest
{
    [Required]
    public string MobileNo { get; init; } = string.Empty;

    [Required]
    public string UserType { get; init; } = string.Empty;
}

/// <summary>Requests verification of a persisted customer signup OTP challenge.</summary>
public sealed record OtpVerifyRequest
{
    [Required]
    public string MobileNo { get; init; } = string.Empty;

    [Required]
    public string Otp { get; init; } = string.Empty;

    [Required]
    public string UserType { get; init; } = string.Empty;
}
