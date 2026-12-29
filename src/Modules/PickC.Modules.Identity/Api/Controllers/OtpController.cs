using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using PickC.Modules.Identity.Application.DTOs;
using PickC.Modules.Identity.Application.Services;

namespace PickC.Modules.Identity.Api.Controllers;

[ApiController]
[Route("api/auth/otp")]
public sealed class OtpController : ControllerBase
{
    private readonly IOtpService _otpService;

    public OtpController(IOtpService otpService)
    {
        _otpService = otpService;
    }

    [HttpPost("send")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> SendOtp(
        [FromBody] OtpSendRequest request,
        CancellationToken ct)
    {
        var result = await _otpService.RequestOtpAsync(request.MobileNo, request.UserType, ct);
        if (result.IsAvailable)
            return Ok(new { message = result.Message });

        return StatusCode(StatusCodes.Status503ServiceUnavailable, new ProblemDetails
        {
            Status = StatusCodes.Status503ServiceUnavailable,
            Title = "OTP delivery unavailable",
            Detail = "OTP delivery is not configured. No OTP challenge was created."
        });
    }

    [HttpPost("verify")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status410Gone)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status423Locked)]
    public async Task<IActionResult> VerifyOtp(
        [FromBody] OtpVerifyRequest request,
        CancellationToken ct)
    {
        var result = await _otpService.VerifyOtpAsync(request.MobileNo, request.Otp, ct);
        if (result.Verified)
            return Ok(new
            {
                message = "OTP verified successfully",
                verified = true,
                signupToken = result.SignupToken,
                expiresInSeconds = result.ExpiresInSeconds
            });

        var statusCode = result.Code switch
        {
            "MISSING" => StatusCodes.Status404NotFound,
            "EXPIRED" or "CONSUMED" or "SUPERSEDED" => StatusCodes.Status410Gone,
            "LOCKED" => StatusCodes.Status423Locked,
            _ => StatusCodes.Status400BadRequest
        };

        return StatusCode(statusCode, new ProblemDetails
        {
            Status = statusCode,
            Title = "OTP verification failed",
            Detail = result.Message
        });
    }
}
