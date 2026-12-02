using ControlMarcacion.Domain.Asistencia.Versiones;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Organizacion;
using ControlMarcacion.Domain.Personal;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ControlMarcacion.Infrastructure.Persistencia.Configuraciones;

// Versiones finales del tareo (F5-B2). Ninguna de estas tablas admite UPDATE ni DELETE:
//  1. las entidades son de solo inicialización;
//  2. MarcacionDbContext rechaza guardar una fila de estas tablas modificada o eliminada;
//  3. la migración crea triggers de SQLite que abortan UPDATE y DELETE (ver
//     VersionesFinalesDeTareo). Con EnsureCreated NO existen: ahí rige solo la capa 2.
// Las claves foráneas son todas Restrict: nada se borra en cascada, y una versión no puede
// quedar apuntando a una planta, periodo, trabajador o turno inexistente.

public class VersionTareoConfiguracion : IEntityTypeConfiguration<VersionTareo>
{
    public void Configure(EntityTypeBuilder<VersionTareo> builder)
    {
        builder.ToTable("VersionTareo");
        builder.HasKey(v => v.Id);

        builder.Property(v => v.PlantaNombre).IsRequired();
        builder.Property(v => v.PeriodoCodigo).IsRequired();
        builder.Property(v => v.PeriodoNombre).IsRequired();
        builder.Property(v => v.RazonSocial).IsRequired();
        builder.Property(v => v.NombreMes).IsRequired().HasMaxLength(30);
        builder.Property(v => v.ValidadaPor).IsRequired();
        builder.Property(v => v.Motivo).IsRequired().HasMaxLength(500);
        builder.Property(v => v.MotivoAutorizacion).HasMaxLength(500);
        builder.Property(v => v.VersionMotor).IsRequired().HasMaxLength(50);
        builder.Property(v => v.HuellaContenido).IsRequired().HasMaxLength(64);
        builder.Property(v => v.HuellaSnapshot).IsRequired().HasMaxLength(64);
        builder.Property(v => v.MontoMovilidadTotal).HasPrecision(18, 2);

        // Derivado de las huellas: no se persiste.
        builder.Ignore(v => v.Sellada);

        builder.HasOne<Planta>().WithMany().HasForeignKey(v => v.PlantaId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Periodo>().WithMany().HasForeignKey(v => v.PeriodoId).OnDelete(DeleteBehavior.Restrict);

        // El número de versión es único por planta y periodo: dos versiones simultáneas no pueden
        // quedar con el mismo número.
        builder.HasIndex(v => new { v.PlantaId, v.PeriodoId, v.Numero })
            .IsUnique()
            .HasDatabaseName("UQ_version_tareo_planta_periodo_numero");

        builder.HasMany(v => v.Trabajadores).WithOne().HasForeignKey(t => t.VersionTareoId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(v => v.Dias).WithOne().HasForeignKey(d => d.VersionTareoId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(v => v.Anexos).WithOne().HasForeignKey(a => a.VersionTareoId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public class VersionTareoTrabajadorConfiguracion : IEntityTypeConfiguration<VersionTareoTrabajador>
{
    public void Configure(EntityTypeBuilder<VersionTareoTrabajador> builder)
    {
        builder.ToTable("VersionTareoTrabajador");
        builder.HasKey(t => new { t.VersionTareoId, t.TrabajadorId });

        builder.Property(t => t.Documento).IsRequired().HasMaxLength(30);
        builder.Property(t => t.ApellidosYNombres).IsRequired();
        builder.Property(t => t.Empresa).IsRequired();
        builder.Property(t => t.Planta).IsRequired();
        builder.Property(t => t.Centro).HasMaxLength(30);
        builder.Property(t => t.CentroCosto).HasMaxLength(30);
        builder.Property(t => t.MontoMovilidad).HasPrecision(18, 2);

        builder.HasOne<Trabajador>().WithMany().HasForeignKey(t => t.TrabajadorId).OnDelete(DeleteBehavior.Restrict);

        // La columna «N°» del Excel: una posición por trabajador y versión.
        builder.HasIndex(t => new { t.VersionTareoId, t.Orden })
            .IsUnique()
            .HasDatabaseName("UQ_version_tareo_trabajador_orden");
    }
}

public class VersionTareoDiaConfiguracion : IEntityTypeConfiguration<VersionTareoDia>
{
    public void Configure(EntityTypeBuilder<VersionTareoDia> builder)
    {
        builder.ToTable("VersionTareoDia");

        // Un día por trabajador y fecha dentro de cada versión: la clave primaria compuesta es el
        // índice único (VersionTareoId, TrabajadorId, Fecha).
        builder.HasKey(d => new { d.VersionTareoId, d.TrabajadorId, d.Fecha });

        builder.Property(d => d.CodigoTurno).HasMaxLength(20);
        builder.Property(d => d.CodigoAusencia).HasMaxLength(20);
        builder.Property(d => d.Observacion).HasMaxLength(500);

        // Como texto, igual que en TareoDiario: una columna que se lee en la base.
        builder.Property(d => d.Estado).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(d => d.TipoIncidencia).HasConversion<string>().HasMaxLength(30);
        builder.Property(d => d.TipoDiaNoLaborable).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(d => d.CoincidenciaFeriadoDescanso).HasConversion<string>().HasMaxLength(30).IsRequired();

        // Un día solo puede ser de alguien que está en el padrón de la misma versión.
        builder.HasOne<VersionTareoTrabajador>().WithMany()
            .HasForeignKey(d => new { d.VersionTareoId, d.TrabajadorId })
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<Turno>().WithMany().HasForeignKey(d => d.TurnoId).OnDelete(DeleteBehavior.Restrict);
    }
}

public class VersionTareoAnexoConfiguracion : IEntityTypeConfiguration<VersionTareoAnexo>
{
    public void Configure(EntityTypeBuilder<VersionTareoAnexo> builder)
    {
        builder.ToTable("VersionTareoAnexo");
        builder.HasKey(a => a.Id);

        builder.Property(a => a.Tipo).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(a => a.Mes).HasMaxLength(30);
        builder.Property(a => a.Contingencia).HasMaxLength(60);
        builder.Property(a => a.CentroAtencion).HasMaxLength(60);
        builder.Property(a => a.Observacion).HasMaxLength(500);

        builder.HasOne<VersionTareoTrabajador>().WithMany()
            .HasForeignKey(a => new { a.VersionTareoId, a.TrabajadorId })
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(a => new { a.VersionTareoId, a.Tipo, a.Orden })
            .IsUnique()
            .HasDatabaseName("UQ_version_tareo_anexo_tipo_orden");
    }
}

/// <summary>Reservada para F5-B6: la tabla existe, ningún servicio la usa todavía.</summary>
public class EntregaVersionTareoConfiguracion : IEntityTypeConfiguration<EntregaVersionTareo>
{
    public void Configure(EntityTypeBuilder<EntregaVersionTareo> builder)
    {
        builder.ToTable("EntregaVersionTareo");
        builder.HasKey(e => e.Id);

        builder.Property(e => e.EntregadaPor).IsRequired();
        builder.Property(e => e.Observacion).HasMaxLength(500);

        builder.HasOne<VersionTareo>().WithMany().HasForeignKey(e => e.VersionTareoId)
            .OnDelete(DeleteBehavior.Restrict);

        // Una versión se entrega una sola vez.
        builder.HasIndex(e => e.VersionTareoId)
            .IsUnique()
            .HasDatabaseName("UQ_entrega_version_tareo_version");
    }
}
