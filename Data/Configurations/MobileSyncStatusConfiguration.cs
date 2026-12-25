using FloreriaBautista.Models.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FloreriaBautista.Data.Configurations;

public class MobileSyncStatusConfiguration : IEntityTypeConfiguration<MobileSyncStatus>
{
    public void Configure(EntityTypeBuilder<MobileSyncStatus> builder)
    {
        builder.ToTable("mobile_sync_status");
        builder.HasKey(s => s.UsuarioId);
        builder.Property(s => s.UltimaSincronizacionEn).HasDefaultValueSql("NOW()");
        builder.Property(s => s.PendientesReportados).HasDefaultValue(0);
        builder.Property(s => s.VersionApp).HasMaxLength(30);

        builder.HasOne(s => s.Usuario)
               .WithMany()
               .HasForeignKey(s => s.UsuarioId)
               .OnDelete(DeleteBehavior.Cascade);
    }
}
