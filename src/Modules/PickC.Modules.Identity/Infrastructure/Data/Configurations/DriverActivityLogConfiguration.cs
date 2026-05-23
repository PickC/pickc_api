using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PickC.Modules.Identity.Domain.Entities;

namespace PickC.Modules.Identity.Infrastructure.Data.Configurations;

public class DriverActivityLogConfiguration : IEntityTypeConfiguration<DriverActivityLog>
{
    public void Configure(EntityTypeBuilder<DriverActivityLog> builder)
    {
        builder.ToTable("DriverActivityLog", "Operation");

        builder.HasKey(d => new { d.Id, d.TokenNo });
        builder.Property(d => d.Id).HasColumnName("ID").ValueGeneratedOnAdd();
        builder.Property(d => d.TokenNo).HasMaxLength(50);
        builder.Property(d => d.DriverId).HasColumnName("DriverID").HasMaxLength(50);
        builder.Property(d => d.Latitude).HasColumnType("decimal(18,10)");
        builder.Property(d => d.Longitude).HasColumnType("decimal(18,10)");
        builder.Property(d => d.BookingNo).HasMaxLength(50);
    }
}
