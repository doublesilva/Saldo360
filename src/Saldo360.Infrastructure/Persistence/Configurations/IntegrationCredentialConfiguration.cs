using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Saldo360.Domain.Integrations;
using Saldo360.Domain.Users;

namespace Saldo360.Infrastructure.Persistence.Configurations;

internal sealed class IntegrationCredentialConfiguration : IEntityTypeConfiguration<IntegrationCredential>
{
    public void Configure(EntityTypeBuilder<IntegrationCredential> b)
    {
        // Sem workspace_id de propósito: a credencial é da instalação e não entra no "Apagar dados" de um orçamento.
        b.ToTable("integration_credentials", t => t.HasCheckConstraint("ck_integration_credentials_secret",
            "(protected_values IS NULL) = (key_id IS NULL) AND (protected_values IS NULL OR (account_id IS NOT NULL AND account_label IS NOT NULL))"));
        b.HasKey(x => x.Provider);
        b.Property(x => x.Provider).HasMaxLength(IntegrationCredential.ProviderMaxLength);
        b.Property(x => x.ProtectedValues).HasMaxLength(8000);
        b.Property(x => x.KeyId).HasMaxLength(IntegrationCredential.KeyIdMaxLength);
        b.Property(x => x.AccountId).HasMaxLength(IntegrationCredential.AccountMaxLength);
        b.Property(x => x.AccountLabel).HasMaxLength(IntegrationCredential.AccountMaxLength);
        b.Property(x => x.Version).IsRowVersion();
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UpdatedByUserId).OnDelete(DeleteBehavior.Restrict);
    }
}
