namespace PickC.Modules.Identity.Domain.Interfaces;

public interface IDriverLocationService
{
    Task LogLocationAsync(
        string driverId,
        decimal latitude,
        decimal longitude,
        double? accuracy = null,
        double? bearing = null,
        string? bookingNo = null,
        CancellationToken ct = default);

    Task<DriverLocationDto?> GetCurrentLocationAsync(string driverId, CancellationToken ct = default);
}

public class DriverLocationDto
{
    public string DriverId { get; set; } = string.Empty;
    public decimal? Latitude { get; set; }
    public decimal? Longitude { get; set; }
    public bool IsOnDuty { get; set; }
    public bool IsBusy { get; set; }
}
