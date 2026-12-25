using Domain.Content;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Persistence.Configurations;

/// <summary>Table shape for admin-managed static footer pages.</summary>
public sealed class StaticPageConfiguration : IEntityTypeConfiguration<StaticPage>
{
    public void Configure(EntityTypeBuilder<StaticPage> builder)
    {
        builder.Property(p => p.Slug).IsRequired().HasMaxLength(120);
        builder.Property(p => p.TitleFa).HasMaxLength(200);
        builder.Property(p => p.TitleEn).HasMaxLength(200);

        // Slug uniqueness is enforced in the write/seeding code (soft delete
        // makes a portable unique index awkward across SQL Server + SQLite).
        builder.HasIndex(p => p.Slug);
        builder.HasIndex(p => p.SortOrder);
    }
}
