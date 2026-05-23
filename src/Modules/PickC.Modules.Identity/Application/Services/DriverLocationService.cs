using Microsoft.EntityFrameworkCore;
using PickC.Modules.Identity.Domain.Entities;
using PickC.Modules.Identity.Domain.Interfaces;
using PickC.Modules.Identity.Infrastructure.Data;
using PickC.SharedKernel.Helpers;

namespace PickC.Modules.Identity.Application.Services;

public class DriverLocationService : IDriverLocationService
{
    private readonly IdentityDbContext _context;

    public DriverLocationService(IdentityDbContext context)
    {
        _context = context;
    }

    public async Task LogLocationAsync(
        string driverId,
        decimal latitude,
        decimal longitude,
        double? accuracy = null,
        double? bearing = null,
        string? bookingNo = null,
        CancellationToken ct = default)
    {
        // 1. Insert into DriverActivityLog (append-only GPS history)
        var activity = await _context.DriverActivities
            .FirstOrDefaultAsync(d => d.DriverId == driverId, ct);

        var tokenNo = activity?.TokenNo.ToString() ?? Guid.Empty.ToString();

        _context.DriverActivityLogs.Add(new DriverActivityLog
        {
            TokenNo = tokenNo,
            DriverId = driverId,
            Latitude = latitude,
            Longitude = longitude,
            Accuracy = accuracy,
            Bearing = bearing,
            BookingNo = bookingNo,
            CreatedOn = IstClock.Now
        });

        // 2. Update DriverActivity.CurrentLat/CurrentLong (last known position)
        if (activity is not null)
        {
            activity.CurrentLat = latitude;
            activity.CurrentLong = longitude;
        }

        await _context.SaveChangesAsync(ct);
    }

    public async Task<DriverLocationDto?> GetCurrentLocationAsync(
        string driverId, CancellationToken ct = default)
    {
        var activity = await _context.DriverActivities
            .AsNoTracking()
            .FirstOrDefaultAsync(d => d.DriverId == driverId, ct);

        if (activity is null)
            return null;

        return new DriverLocationDto
        {
            DriverId = activity.DriverId,
            Latitude = activity.CurrentLat,
            Longitude = activity.CurrentLong,
            IsOnDuty = activity.IsOnDuty,
            IsBusy = activity.IsBusy
        };
    }
}
