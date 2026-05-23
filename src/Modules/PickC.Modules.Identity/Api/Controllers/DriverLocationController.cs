using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PickC.Modules.Identity.Domain.Interfaces;

namespace PickC.Modules.Identity.Api.Controllers;

[ApiController]
[Route("api/driver/location")]
public class DriverLocationController : ControllerBase
{
    private readonly IDriverLocationService _locationService;

    public DriverLocationController(IDriverLocationService locationService)
    {
        _locationService = locationService;
    }

    /// <summary>
    /// Driver app pushes GPS location via REST (alternative to SignalR for non-trip scenarios).
    /// Use this when the driver is online but NOT on an active trip.
    /// During active trips, use SignalR TripHub.UpdateDriverLocation instead.
    /// </summary>
    [HttpPost]
    [Authorize]
    public async Task<IActionResult> PushLocation([FromBody] PushLocationRequest request)
    {
        await _locationService.LogLocationAsync(
            request.DriverId,
            request.Latitude,
            request.Longitude,
            request.Accuracy,
            request.Bearing,
            request.BookingNo);

        return Ok(new { message = "Location updated" });
    }

    /// <summary>
    /// Customer app fetches driver's current position (e.g. "driver is approaching" screen).
    /// Returns last known lat/long from DriverActivity.CurrentLat/CurrentLong.
    /// </summary>
    [HttpGet("{driverId}")]
    [Authorize]
    public async Task<IActionResult> GetCurrentLocation(string driverId)
    {
        var location = await _locationService.GetCurrentLocationAsync(driverId);

        if (location is null)
            return NotFound(new { message = "Driver not found" });

        return Ok(location);
    }
}

public class PushLocationRequest
{
    public string DriverId { get; set; } = string.Empty;
    public decimal Latitude { get; set; }
    public decimal Longitude { get; set; }
    public double? Accuracy { get; set; }
    public double? Bearing { get; set; }
    public string? BookingNo { get; set; }
}
