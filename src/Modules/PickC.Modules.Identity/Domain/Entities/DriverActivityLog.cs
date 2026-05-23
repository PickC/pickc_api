namespace PickC.Modules.Identity.Domain.Entities;

public class DriverActivityLog
{
    public long Id { get; set; }
    public string TokenNo { get; set; } = string.Empty;
    public string? DriverId { get; set; }
    public decimal? Latitude { get; set; }
    public decimal? Longitude { get; set; }
    public double? Accuracy { get; set; }
    public DateTime? CreatedOn { get; set; }
    public double? Bearing { get; set; }
    public string? BookingNo { get; set; }
}
