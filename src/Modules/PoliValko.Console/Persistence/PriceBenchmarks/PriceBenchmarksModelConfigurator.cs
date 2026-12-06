using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PoliValko.Console.Domain.PriceBenchmarks;
using PoliValko.Infrastructure.Persistence;

namespace PoliValko.Console.Persistence.PriceBenchmarks;

internal sealed class PriceBenchmarksModelConfigurator : IModelConfigurator
{
    public void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<PriceBenchmarkSite>(ConfigureSite);
        modelBuilder.Entity<PriceBenchmarkWorkspace>(ConfigureWorkspace);
        modelBuilder.Entity<ProductCompetitorLink>(ConfigureCompetitorLink);
    }

    private static void ConfigureSite(EntityTypeBuilder<PriceBenchmarkSite> builder)
    {
        builder.ToTable("sites", Schemas.PriceBenchmarks);
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).ValueGeneratedNever();
        builder.Property(s => s.Name).HasMaxLength(200);
        builder.Property(s => s.Domain).HasMaxLength(255);
        builder.Property(s => s.BaseUrl).HasMaxLength(1000);
        builder.Property(s => s.Color).HasMaxLength(32);
        builder.Property(s => s.ParserProfileJson).HasColumnType("jsonb");
        builder.HasIndex(s => s.Domain);
        builder.HasIndex(s => new { s.SortOrder, s.Name });
    }

    private static void ConfigureWorkspace(EntityTypeBuilder<PriceBenchmarkWorkspace> builder)
    {
        builder.ToTable("workspaces", Schemas.PriceBenchmarks);
        builder.HasKey(w => w.Id);
        builder.Property(w => w.Id).ValueGeneratedNever();
        builder.Property(w => w.Name).HasMaxLength(200);
        builder.Property(w => w.Description).HasMaxLength(1000);
        builder.Property(w => w.ScopeJson).HasColumnType("jsonb");
        builder.Property(w => w.SiteIdsJson).HasColumnType("jsonb");
        builder.Property(w => w.TableConfigJson).HasColumnType("jsonb");
        builder.Property(w => w.FormulaJson).HasColumnType("jsonb");
        builder.HasIndex(w => w.UpdatedAt);
    }

    private static void ConfigureCompetitorLink(EntityTypeBuilder<ProductCompetitorLink> builder)
    {
        builder.ToTable("product_competitor_links", Schemas.PriceBenchmarks);
        builder.HasKey(l => l.Id);
        builder.Property(l => l.Id).ValueGeneratedNever();
        builder.Property(l => l.ProductUrl).HasMaxLength(2000);
        builder.Property(l => l.ExternalTitle).HasMaxLength(500);
        builder.Property(l => l.ExternalSku).HasMaxLength(200);
        builder.Property(l => l.Price).HasPrecision(12, 2);
        builder.Property(l => l.OldPrice).HasPrecision(12, 2);
        builder.Property(l => l.ManualPriceOverride).HasPrecision(12, 2);
        builder.Property(l => l.PreviousPrice).HasPrecision(12, 2);
        builder.Property(l => l.Currency).HasMaxLength(10);
        builder.Property(l => l.SourceMethod).HasMaxLength(50);
        builder.Property(l => l.LastError).HasMaxLength(1000);
        builder.Property(l => l.HistoryJson).HasColumnType("jsonb");

        builder.HasIndex(l => new { l.ProductId, l.SiteId }).IsUnique();
        builder.HasIndex(l => l.SiteId);
        builder.HasIndex(l => l.ProductId);

        builder.HasOne<PriceBenchmarkSite>()
            .WithMany()
            .HasForeignKey(l => l.SiteId)
            .OnDelete(DeleteBehavior.Cascade)
            .HasConstraintName("fk_product_competitor_links_sites_site_id");
    }
}
