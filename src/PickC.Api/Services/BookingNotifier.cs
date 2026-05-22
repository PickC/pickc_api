using Microsoft.AspNetCore.SignalR;
using PickC.Api.Hubs;
using PickC.Modules.Master.Application.Services;
using PickC.SharedKernel.Notifications;

namespace PickC.Api.Services;

public class BookingNotifier : IBookingNotifier
{
    private readonly IHubContext<BookingHub> _bookingHub;
    private readonly IHubContext<TripHub> _tripHub;
    private readonly IDriverService _driverService;
    private readonly ILogger<BookingNotifier> _logger;

    public BookingNotifier(
        IHubContext<BookingHub> bookingHub,
        IHubContext<TripHub> tripHub,
        IDriverService driverService,
        ILogger<BookingNotifier> logger)
    {
        _bookingHub = bookingHub;
        _tripHub = tripHub;
        _driverService = driverService;
        _logger = logger;
    }

    // ── Step 2: Driver accepts booking → notify customer ──────────────────
    public async Task NotifyBookingAcceptedAsync(
        string bookingNo, string driverId, string vehicleNo, string otp, CancellationToken ct = default)
    {
        try
        {
            var driver = await _driverService.GetByIdAsync(driverId, ct);

            var payload = new
            {
                bookingNo,
                driverName = driver.DriverName,
                driverMobile = driver.MobileNo,
                driverId = driver.DriverID,
                vehicleNo,
                otp,
                timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            };

            await _bookingHub.Clients.Group($"booking_{bookingNo}")
                .SendAsync("BookingAccepted", payload, ct);

            _logger.LogInformation("BookingAccepted sent: booking={BookingNo}, driver={DriverId}", bookingNo, driverId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send BookingAccepted notification for {BookingNo}", bookingNo);
        }
    }

    // ── Step 3: Driver reached pickup → notify customer ───────────────────
    public async Task NotifyDriverReachedPickupAsync(string bookingNo, CancellationToken ct = default)
    {
        try
        {
            var payload = new
            {
                bookingNo,
                timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            };

            await _bookingHub.Clients.Group($"booking_{bookingNo}")
                .SendAsync("DriverReachedPickup", payload, ct);

            _logger.LogInformation("DriverReachedPickup sent: booking={BookingNo}", bookingNo);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send DriverReachedPickup notification for {BookingNo}", bookingNo);
        }
    }

    // ── Step 4: Booking completed → notify customer ───────────────────────
    public async Task NotifyBookingCompletedAsync(string bookingNo, CancellationToken ct = default)
    {
        try
        {
            var payload = new
            {
                bookingNo,
                timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            };

            await _bookingHub.Clients.Group($"booking_{bookingNo}")
                .SendAsync("BookingCompleted", payload, ct);

            _logger.LogInformation("BookingCompleted sent: booking={BookingNo}", bookingNo);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send BookingCompleted notification for {BookingNo}", bookingNo);
        }
    }

    // ── Trip ended → notify customer via TripHub ────────────────────────
    public async Task NotifyTripEndedToCustomerAsync(string tripId, CancellationToken ct = default)
    {
        try
        {
            await _tripHub.Clients.Group($"trip_{tripId}")
                .SendAsync("TripEnded", new { tripId }, ct);

            _logger.LogInformation("TripEnded sent: trip={TripId}", tripId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send TripEnded notification for {TripId}", tripId);
        }
    }

    // ── Customer cancels → notify driver ──────────────────────────────────
    public async Task NotifyBookingCancelledByCustomerAsync(string bookingNo, CancellationToken ct = default)
    {
        try
        {
            var payload = new
            {
                bookingNo,
                cancelledBy = "CUSTOMER",
                timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            };

            await _bookingHub.Clients.Group($"booking_driver_{bookingNo}")
                .SendAsync("BookingCancelled", payload, ct);

            _logger.LogInformation("BookingCancelled (by customer) sent: booking={BookingNo}", bookingNo);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send BookingCancelled notification for {BookingNo}", bookingNo);
        }
    }

    // ── Driver cancels → notify customer ──────────────────────────────────
    public async Task NotifyBookingCancelledByDriverAsync(string bookingNo, CancellationToken ct = default)
    {
        try
        {
            var payload = new
            {
                bookingNo,
                cancelledBy = "DRIVER",
                timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            };

            await _bookingHub.Clients.Group($"booking_{bookingNo}")
                .SendAsync("BookingCancelled", payload, ct);

            _logger.LogInformation("BookingCancelled (by driver) sent: booking={BookingNo}", bookingNo);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send BookingCancelledByDriver notification for {BookingNo}", bookingNo);
        }
    }
}
