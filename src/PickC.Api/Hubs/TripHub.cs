using Microsoft.AspNetCore.SignalR;
using PickC.Modules.Identity.Domain.Interfaces;

namespace PickC.Api.Hubs;

/// <summary>
/// Real-time trip tracking hub.
/// Driver app calls UpdateDriverLocation every ~3 seconds.
/// Customer app subscribes via WatchTrip and receives DriverLocationUpdated events.
/// Each location update is also persisted to Operation.DriverActivityLog
/// and updates DriverActivity.CurrentLat/CurrentLong.
/// </summary>
public class TripHub : Hub
{
    private readonly ILogger<TripHub> _logger;
    private readonly IDriverLocationService _locationService;

    public TripHub(ILogger<TripHub> logger, IDriverLocationService locationService)
    {
        _logger = logger;
        _locationService = locationService;
    }

    // ── Called by DRIVER APP ─────────────────────────────────────────────────

    /// <summary>
    /// Driver sends current GPS location. Broadcasts to all customers watching this trip.
    /// Called every ~3 seconds during active trip.
    /// Also persists to DriverActivityLog and updates DriverActivity.CurrentLat/CurrentLong.
    /// </summary>
    public async Task UpdateDriverLocation(
        string driverId,
        string tripId,
        double latitude,
        double longitude,
        double? accuracy = null,
        double? bearing = null,
        double? speedKmh = null)
    {
        if (string.IsNullOrWhiteSpace(tripId) || string.IsNullOrWhiteSpace(driverId))
        {
            _logger.LogWarning("UpdateDriverLocation called with empty tripId or driverId");
            return;
        }

        // 1. Broadcast to watching customers (real-time)
        var payload = new
        {
            driverId,
            tripId,
            latitude,
            longitude,
            bearing,
            speedKmh,
            timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };

        await Clients.Group($"trip_{tripId}")
            .SendAsync("DriverLocationUpdated", payload);

        // 2. Persist to DriverActivityLog + update DriverActivity.CurrentLat/Long
        try
        {
            await _locationService.LogLocationAsync(
                driverId,
                (decimal)latitude,
                (decimal)longitude,
                accuracy,
                bearing,
                bookingNo: tripId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Failed to persist location: driver={DriverId}, trip={TripId}",
                driverId, tripId);
        }

        _logger.LogDebug(
            "Location broadcast: driver={DriverId}, trip={TripId}, lat={Lat}, lng={Lng}",
            driverId, tripId, latitude, longitude);
    }

    /// <summary>
    /// Driver signals trip has ended. Customers can dismiss the tracking screen.
    /// </summary>
    public async Task NotifyTripEnded(string tripId)
    {
        await Clients.Group($"trip_{tripId}")
            .SendAsync("TripEnded", new { tripId });

        _logger.LogInformation("Trip ended broadcast: trip={TripId}", tripId);
    }

    // ── Called by CUSTOMER APP ───────────────────────────────────────────────

    /// <summary>
    /// Customer subscribes to real-time updates for a specific trip.
    /// </summary>
    public async Task WatchTrip(string tripId)
    {
        if (string.IsNullOrWhiteSpace(tripId)) return;

        await Groups.AddToGroupAsync(Context.ConnectionId, $"trip_{tripId}");

        _logger.LogInformation(
            "Customer {ConnId} watching trip {TripId}",
            Context.ConnectionId, tripId);
    }

    /// <summary>
    /// Customer unsubscribes (e.g. navigates away from tracking screen).
    /// </summary>
    public async Task StopWatchingTrip(string tripId)
    {
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, $"trip_{tripId}");
    }

    // ── Connection lifecycle ─────────────────────────────────────────────────

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        _logger.LogInformation("Client disconnected: {ConnId}", Context.ConnectionId);
        await base.OnDisconnectedAsync(exception);
    }
}
