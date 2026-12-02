using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Organizacion;
using ControlMarcacion.Domain.Personal;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ControlMarcacion.Infrastructure.Persistencia.Configuraciones;

public sealed class TrasladoTemporalCuadrillaConfiguracion : IEntityTypeConfiguration<TrasladoTemporalCuadrilla>
{
    public void Configure(EntityTypeBuilder<TrasladoTemporalCuadrilla> builder)
    {
        builder.ToTable("TrasladoTemporalCuadrilla", tabla =>
        {
            tabla.HasCheckConstraint("CK_traslado_temporal_cuadrilla_fechas",
                "inicio_origen <= desde AND desde <= hasta AND (fin_origen IS NULL OR hasta <= fin_origen)");
            tabla.HasCheckConstraint("CK_traslado_temporal_cuadrilla_grupos", "cuadrilla_origen_id <> cuadrilla_destino_id");
            tabla.HasCheckConstraint("CK_traslado_temporal_cuadrilla_autorizacion",
                "length(trim(autorizado_por_usuario)) > 0 AND length(trim(motivo)) > 0");
            tabla.HasCheckConstraint("CK_traslado_temporal_cuadrilla_impacto", "json_valid(impacto_json) AND json_type(impacto_json) = 'array'");
        });
        builder.HasIndex(t => new { t.TrabajadorId, t.Desde, t.Hasta });
        builder.HasIndex(t => t.AsignacionDestinoId).IsUnique();
        builder.HasOne<Trabajador>().WithMany().HasForeignKey(t => t.TrabajadorId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Planta>().WithMany().HasForeignKey(t => t.PlantaId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<PeriodoLaboral>().WithMany().HasForeignKey(t => t.PeriodoLaboralId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Cuadrilla>().WithMany().HasForeignKey(t => t.CuadrillaOrigenId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Cuadrilla>().WithMany().HasForeignKey(t => t.CuadrillaDestinoId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<AsignacionTurno>().WithMany().HasForeignKey(t => t.AsignacionOrigenId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<AsignacionTurno>().WithMany().HasForeignKey(t => t.AsignacionDestinoId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<AsignacionTurno>().WithMany().HasForeignKey(t => t.AsignacionRetornoId).OnDelete(DeleteBehavior.Restrict);
    }
}
