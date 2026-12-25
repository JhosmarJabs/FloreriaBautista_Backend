using FloreriaBautista.Models.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FloreriaBautista.Data.Configurations;

public class MobileSyncSettingsConfiguration : IEntityTypeConfiguration<MobileSyncSettings>
{
    public void Configure(EntityTypeBuilder<MobileSyncSettings> builder)
    {
        builder.ToTable("mobile_sync_settings", t =>
        {
            t.HasCheckConstraint("CK_mobile_sync_settings_singleton", "id = 1");
            t.HasCheckConstraint("CK_mobile_sync_settings_modo", "modo IN ('TOTAL','PERIODICA','ADAPTATIVA')");
            t.HasCheckConstraint("CK_mobile_sync_settings_intervalo", "intervalo_minutos BETWEEN 15 AND 720");
            t.HasCheckConstraint("CK_mobile_sync_settings_datos", "datos_moviles IN ('PERMITIDOS','SOLO_PRIORITARIAS')");
            t.HasCheckConstraint("CK_mobile_sync_settings_lote", "lote_minimo BETWEEN 1 AND 50");
            t.HasCheckConstraint("CK_mobile_sync_settings_reintento", "reintento_maximo_minutos BETWEEN 1 AND 60");
        });
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).HasDefaultValue(1).ValueGeneratedNever();
        builder.Property(s => s.Modo).HasMaxLength(20).HasDefaultValue(MobileSyncSettings.ModoPeriodica);
        builder.Property(s => s.IntervaloMinutos).HasDefaultValue(60);
        builder.Property(s => s.PreferirWifi).HasDefaultValue(true);
        builder.Property(s => s.DatosMoviles).HasMaxLength(20).HasDefaultValue(MobileSyncSettings.DatosPermitidos);
        builder.Property(s => s.LoteMinimo).HasDefaultValue(5);
        builder.Property(s => s.ReintentoMaximoMinutos).HasDefaultValue(5);
        builder.Property(s => s.ActualizadoEn).HasDefaultValueSql("NOW()");

        builder.HasOne<User>()
               .WithMany()
               .HasForeignKey(s => s.ActualizadoPor)
               .OnDelete(DeleteBehavior.SetNull);

        builder.HasData(new MobileSyncSettings
        {
            Id = 1,
            ActualizadoEn = new DateTime(2026, 11, 25, 0, 0, 0, DateTimeKind.Utc)
        });
    }
}
