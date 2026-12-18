using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PoliValko.Catalog.Contracts;
using PoliValko.Catalog.Domain;
using PoliValko.Infrastructure.Persistence;

namespace PoliValko.Catalog.Persistence;

internal sealed class CatalogModelConfigurator : IModelConfigurator
{
    public void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDbFunction(typeof(StorefrontProduct).GetMethod(nameof(StorefrontProduct.BundleStock))!)
            .HasSchema(Schemas.Catalog).HasName("bundle_stock");
        modelBuilder.Entity<StockReservation>(b =>
        {
            b.ToTable("stock_reservations", Schemas.Catalog, table =>
            {
                table.HasCheckConstraint("ck_stock_reservations_quantity_non_negative", "quantity >= 0");
                table.HasCheckConstraint("ck_stock_reservations_shortage_non_negative", "shortage_quantity >= 0");
            });
            b.HasKey(r => new { r.OrderId, r.ProductId });
            b.Property(r => r.ShortageQuantity).HasDefaultValue(0);
            b.HasIndex(r => new { r.ProductId, r.Released });
            b.HasOne<Product>().WithMany().HasForeignKey(r => r.ProductId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<ProductStock>().Property(s => s.ReservedQuantity).HasPrecision(14, 3);
        modelBuilder.Entity<Category>(ConfigureCategory);
        modelBuilder.Entity<Product>(ConfigureProduct);
        modelBuilder.Entity<ProductPrice>(ConfigurePrice);
        modelBuilder.Entity<ProductStock>(ConfigureStock);
        modelBuilder.Entity<ProductImage>(ConfigureImage);
        modelBuilder.Entity<ProductAttribute>(ConfigureAttribute);
        modelBuilder.Entity<HomeCollection>(ConfigureCollection);
        modelBuilder.Entity<UrlRedirect>(ConfigureRedirect);
        modelBuilder.Entity<Favorite>(ConfigureFavorite);
        modelBuilder.Entity<AttributeDefinition>(ConfigureAttributeDefinition);
        modelBuilder.Entity<Brand>(ConfigureBrand);
        modelBuilder.Entity<ProductLabel>(ConfigureLabel);
        modelBuilder.Entity<ProductLabelLink>(ConfigureLabelLink);
    }

    private static void ConfigureAttributeDefinition(EntityTypeBuilder<AttributeDefinition> builder)
    {
        builder.ToTable("attribute_definitions", Schemas.Catalog);
        builder.HasKey(d => d.Id);
        builder.Property(d => d.Id).ValueGeneratedNever();
        builder.Property(d => d.Name).HasMaxLength(AttributeDefinition.MaxNameLength);
        builder.Property(d => d.NormalizedName).HasMaxLength(AttributeDefinition.MaxNameLength);
        builder.Property(d => d.Unit).HasMaxLength(20);
        builder.Property(d => d.Kind).HasConversion<string>().HasMaxLength(20);
        builder.Property(d => d.FilterView).HasConversion<string>().HasMaxLength(20);
        builder.HasIndex(d => d.NormalizedName).IsUnique();
    }

    private static void ConfigureBrand(EntityTypeBuilder<Brand> builder)
    {
        builder.ToTable("brands", Schemas.Catalog);
        builder.HasKey(b => b.Id);
        builder.Property(b => b.Id).ValueGeneratedNever();
        builder.Property(b => b.Name).HasMaxLength(Brand.MaxNameLength);
        builder.Property(b => b.NormalizedName).HasMaxLength(Brand.MaxNameLength);
        builder.Property(b => b.Slug).HasMaxLength(200);
        builder.Property(b => b.Description).HasMaxLength(2000);
        builder.Property(b => b.LogoUrl).HasMaxLength(1000);
        builder.HasIndex(b => b.NormalizedName).IsUnique();
        builder.HasIndex(b => b.Slug).IsUnique();
    }

    private static void ConfigureLabel(EntityTypeBuilder<ProductLabel> builder)
    {
        builder.ToTable("product_labels", Schemas.Catalog);
        builder.HasKey(l => l.Id);
        builder.Property(l => l.Id).ValueGeneratedNever();
        builder.Property(l => l.Name).HasMaxLength(30);
        builder.Property(l => l.Tone).HasConversion<string>().HasMaxLength(20);
        builder.Property(l => l.Kind).HasConversion<string>().HasMaxLength(20);
    }

    private static void ConfigureLabelLink(EntityTypeBuilder<ProductLabelLink> builder)
    {
        builder.ToTable("product_label_links", Schemas.Catalog);
        builder.HasKey(l => new { l.ProductId, l.LabelId });
        builder.HasIndex(l => l.LabelId);
        builder.HasOne<Product>().WithMany().HasForeignKey(l => l.ProductId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<ProductLabel>().WithMany().HasForeignKey(l => l.LabelId).OnDelete(DeleteBehavior.Cascade);
    }

    private static void ConfigureFavorite(EntityTypeBuilder<Favorite> builder)
    {
        builder.ToTable("favorites", Schemas.Catalog);
        builder.HasKey(f => new { f.CustomerId, f.ProductId });
        builder.HasOne<Product>().WithMany().HasForeignKey(f => f.ProductId).OnDelete(DeleteBehavior.Cascade);
    }

    private static void ConfigureAttribute(EntityTypeBuilder<ProductAttribute> builder)
    {
        builder.ToTable("product_attributes", Schemas.Catalog);
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).ValueGeneratedNever();
        builder.Property(a => a.Name).HasMaxLength(100);
        builder.Property(a => a.Value).HasMaxLength(300);
        builder.HasIndex(a => new { a.ProductId, a.SortOrder });
        builder.HasIndex(a => new { a.Name, a.Value });
    }

    private static void ConfigureCollection(EntityTypeBuilder<HomeCollection> builder)
    {
        builder.ToTable("home_collections", Schemas.Catalog);
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).ValueGeneratedNever();
        builder.Property(c => c.Code).HasMaxLength(50);
        builder.Property(c => c.Title).HasMaxLength(200);
        builder.HasIndex(c => c.Code).IsUnique();
    }

    private static void ConfigureRedirect(EntityTypeBuilder<UrlRedirect> builder)
    {
        builder.ToTable("redirects", Schemas.Catalog);
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).ValueGeneratedNever();
        builder.Property(r => r.FromPath).HasMaxLength(500);
        builder.Property(r => r.ToPath).HasMaxLength(500);
        builder.HasIndex(r => r.FromPath).IsUnique();
    }

    private static void ConfigureImage(EntityTypeBuilder<ProductImage> builder)
    {
        builder.ToTable("product_images", Schemas.Catalog);
        builder.HasKey(i => i.Id);
        builder.Property(i => i.Id).ValueGeneratedNever();
        builder.Property(i => i.Url).HasMaxLength(1000);
        builder.Property(i => i.Alt).HasMaxLength(300);
        builder.Property(i => i.Credit).HasMaxLength(500);
        builder.HasIndex(i => new { i.ProductId, i.SortOrder });
    }

    private static void ConfigureCategory(EntityTypeBuilder<Category> builder)
    {
        builder.ToTable("categories", Schemas.Catalog);
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).ValueGeneratedNever();
        builder.Property(c => c.Slug).HasMaxLength(200);
        builder.Property(c => c.Name).HasMaxLength(200);
        builder.Property(c => c.NavkoloRef).HasMaxLength(100);
        builder.Property(c => c.SeoTitle).HasMaxLength(200);
        builder.Property(c => c.SeoDescription).HasMaxLength(500);
        builder.Property(c => c.ImageUrl).HasMaxLength(1000);
        builder.Property(c => c.Description).HasMaxLength(2000);
        builder.HasIndex(c => c.NavkoloRef);
        builder.HasIndex(c => c.Slug).IsUnique();
        builder.HasOne<Category>().WithMany().HasForeignKey(c => c.ParentId).OnDelete(DeleteBehavior.Restrict);
        builder.HasData(TopLevelCategories.All);
    }

    private static void ConfigureProduct(EntityTypeBuilder<Product> builder)
    {
        builder.ToTable("products", Schemas.Catalog, table => table.HasCheckConstraint("ck_products_archive_visibility", "NOT (is_archived AND is_visible)"));
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).ValueGeneratedNever();
        builder.Property(p => p.NavkoloId).HasMaxLength(100);
        builder.Property(p => p.Sku).HasMaxLength(100);
        builder.Property(p => p.Name).HasMaxLength(500);
        builder.Property(p => p.DisplayName).HasMaxLength(500);
        builder.Property(p => p.Slug).HasMaxLength(300);
        builder.Property(p => p.Brand).HasMaxLength(200);
        builder.Property(p => p.NavkoloGroupRef).HasMaxLength(100);
        builder.Property(p => p.VariantGroup).HasMaxLength(100);
        builder.Property(p => p.VariantLabel).HasMaxLength(100);
        builder.Property(p => p.SeoTitle).HasMaxLength(200);
        builder.Property(p => p.SeoDescription).HasMaxLength(500);
        builder.Property(p => p.EditedBy).HasMaxLength(200);
        builder.HasIndex(p => p.EditedAt);
        builder.HasIndex(p => p.VariantGroup);
        builder.HasIndex(p => p.NavkoloId).IsUnique();
        builder.HasIndex(p => p.Slug).IsUnique();
        builder.HasIndex(p => p.Sku);
        builder.HasIndex(p => p.CategoryId);
        builder.HasIndex(p => p.Brand);

        builder.HasIndex(p => p.Name).HasMethod("gin").HasOperators("gin_trgm_ops");
        builder.HasIndex(p => p.DisplayName, "DisplayNameTrigrams").HasDatabaseName("ix_products_display_name_trgm").HasMethod("gin").HasOperators("gin_trgm_ops");
        builder.HasIndex(p => p.Slug, "SlugTrigrams").HasDatabaseName("ix_products_slug_trgm").HasMethod("gin").HasOperators("gin_trgm_ops");
        builder.HasIndex(p => p.Brand, "BrandTrigrams").HasDatabaseName("ix_products_brand_trgm").HasMethod("gin").HasOperators("gin_trgm_ops");

        builder.HasOne<Category>().WithMany().HasForeignKey(p => p.CategoryId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(p => p.Price).WithOne().HasForeignKey<ProductPrice>(x => x.ProductId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(p => p.Stock).WithOne().HasForeignKey<ProductStock>(x => x.ProductId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(p => p.Images).WithOne().HasForeignKey(i => i.ProductId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(p => p.Attributes).WithOne().HasForeignKey(a => a.ProductId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(p => p.Price).IsRequired();
        builder.Navigation(p => p.Stock).IsRequired();
    }

    private static void ConfigurePrice(EntityTypeBuilder<ProductPrice> builder)
    {
        builder.ToTable("product_prices", Schemas.Catalog);
        builder.HasKey(x => x.ProductId);
        builder.Property(x => x.Amount).HasPrecision(12, 2);
        builder.Property(x => x.OldAmount).HasPrecision(12, 2);
        builder.HasIndex(x => x.Amount);
    }

    private static void ConfigureStock(EntityTypeBuilder<ProductStock> builder)
    {
        builder.ToTable("product_stock", Schemas.Catalog, table =>
            table.HasCheckConstraint("ck_product_stock_availability_mode",
                "availability_mode IN ('auto', 'warehouse_only', 'force_in_stock', 'force_out_of_stock')"));
        builder.HasKey(x => x.ProductId);
        builder.Property(x => x.Quantity).HasPrecision(12, 3);
        builder.Property(x => x.AvailabilityMode).HasMaxLength(32).HasDefaultValue(ProductAvailabilityModes.Auto);
    }
}
