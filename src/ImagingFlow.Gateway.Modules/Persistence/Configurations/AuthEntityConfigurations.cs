using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ImagingFlow.Gateway.Persistence.Configurations;

internal sealed class AppUserConfiguration : IEntityTypeConfiguration<AppUser>
{
    public void Configure(EntityTypeBuilder<AppUser> builder)
    {
        builder.ToTable("app_user");
        builder.HasKey(user => user.Id);
        builder.Property(user => user.Id).HasColumnName("id");
        builder.Property(user => user.UserName).HasColumnName("user_name").HasMaxLength(128).IsRequired();
        builder.Property(user => user.PasswordHash).HasColumnName("password_hash").HasMaxLength(512).IsRequired();
        builder.Property(user => user.Role).HasColumnName("role").HasMaxLength(32).IsRequired();
        builder.Property(user => user.Enabled).HasColumnName("enabled");
        builder.Property(user => user.FailedLoginAttempts).HasColumnName("failed_login_attempts");
        builder.Property(user => user.LockedUntil).HasColumnName("locked_until");
        builder.Property(user => user.LastLoginAt).HasColumnName("last_login_at");
        builder.Property(user => user.MustChangePassword).HasColumnName("must_change_password");
        builder.Property(user => user.CreatedAt).HasColumnName("created_at");
        builder.HasIndex(user => user.UserName).IsUnique();
    }
}

internal sealed class ApiTokenConfiguration : IEntityTypeConfiguration<ApiToken>
{
    public void Configure(EntityTypeBuilder<ApiToken> builder)
    {
        builder.ToTable("api_token");
        builder.HasKey(token => token.Id);
        builder.Property(token => token.Id).HasColumnName("id");
        builder.Property(token => token.Name).HasColumnName("name").HasMaxLength(200).IsRequired();
        builder.Property(token => token.Prefix).HasColumnName("prefix").HasMaxLength(8).IsRequired();
        builder.Property(token => token.Salt).HasColumnName("salt").HasMaxLength(128).IsRequired();
        builder.Property(token => token.TokenHash).HasColumnName("token_hash").HasMaxLength(128).IsRequired();
        builder.Property(token => token.Role).HasColumnName("role").HasMaxLength(32).IsRequired();
        builder.Property(token => token.ExpiresAt).HasColumnName("expires_at");
        builder.Property(token => token.CreatedAt).HasColumnName("created_at");
        builder.Property(token => token.LastUsedAt).HasColumnName("last_used_at");
        builder.Property(token => token.IsRevoked).HasColumnName("is_revoked");
        builder.Property(token => token.RevokedAt).HasColumnName("revoked_at");
        builder.HasIndex(token => token.Prefix).IsUnique();
    }
}
