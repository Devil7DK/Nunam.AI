using Microsoft.EntityFrameworkCore;
using Nunam.Core.Entities;

namespace Nunam.Core.Data
{
    public class NunamDbContext(DbContextOptions<NunamDbContext> options) : DbContext(options)
    {
        public DbSet<Machine> Machines => Set<Machine>();
        public DbSet<IndexedFile> Files => Set<IndexedFile>();
        public DbSet<DescribeProvider> DescribeProviders => Set<DescribeProvider>();
        public DbSet<DescribeUsage> DescribeUsage => Set<DescribeUsage>();
        public DbSet<SafetyCheckSettings> SafetyCheckSettings => Set<SafetyCheckSettings>();
        public DbSet<IndexJob> IndexJobs => Set<IndexJob>();
        public DbSet<AssistantSettings> AssistantSettings => Set<AssistantSettings>();
        public DbSet<AccessToken> AccessTokens => Set<AccessToken>();
        public DbSet<OAuthClient> OAuthClients => Set<OAuthClient>();
        public DbSet<OAuthGrant> OAuthGrants => Set<OAuthGrant>();
        public DbSet<AssistantConversation> AssistantConversations => Set<AssistantConversation>();
        public DbSet<AssistantMessage> AssistantMessages => Set<AssistantMessage>();
        public DbSet<User> Users => Set<User>();
        public DbSet<UserSession> UserSessions => Set<UserSession>();
        public DbSet<MachineAccess> MachineAccess => Set<MachineAccess>();
        public DbSet<IndexerStatus> IndexerStatus => Set<IndexerStatus>();
        public DbSet<IndexerSettings> IndexerSettings => Set<IndexerSettings>();
        public DbSet<IndexerCommand> IndexerCommands => Set<IndexerCommand>();
        public DbSet<IndexerLogEntry> IndexerLogs => Set<IndexerLogEntry>();
        public DbSet<MachineEnrollment> MachineEnrollments => Set<MachineEnrollment>();
        public DbSet<Face> Faces => Set<Face>();
        public DbSet<Person> People => Set<Person>();
        public DbSet<FaceSettings> FaceSettings => Set<FaceSettings>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        {
            base.OnConfiguring(optionsBuilder);

            optionsBuilder.AddInterceptors(new TouchEntityInterceptor());
            optionsBuilder.UseSnakeCaseNamingConvention();
        }

        protected override void OnModelCreating(ModelBuilder model)
        {
            base.OnModelCreating(model);

            model.HasPostgresExtension("vector");
            model.HasPostgresExtension("pg_trgm");

            model.Entity<Machine>(e =>
            {
                e.HasIndex(m => m.Hostname);
                e.HasIndex(m => m.TokenHash).IsUnique();
            });

            model.Entity<IndexedFile>(e =>
            {
                e.HasAlternateKey(f => new { f.MachineId, f.Path });

                e.HasIndex(f => f.MachineId);
                // Disk usage reads a folder as one range of this index: byte order keeps a folder's paths
                // together, where the database's collation ignores separators.
                e.HasIndex(f => new { f.MachineId, f.Path })
                    .UseCollation(null!, "C")
                    .IncludeProperties(f => new { f.SizeBytes, f.FileType, f.Extension, f.Id });
                e.HasIndex(f => f.Extension);
                e.HasIndex(f => f.FileType);
                e.HasIndex(f => f.FileModifiedAt);
                e.HasIndex(f => f.Fts).HasMethod("gin");
                // Substring matches on file names (ILIKE '%word%') in keyword search.
                e.HasIndex(f => f.FileName).HasMethod("gin").HasOperators("gin_trgm_ops");
                e.HasIndex(f => f.Embedding)
                    .HasMethod("hnsw")
                    .HasOperators("vector_cosine_ops");
                e.HasIndex(f => f.ImageEmbedding)
                    .HasMethod("hnsw")
                    .HasOperators("vector_cosine_ops");

                e.Property(f => f.FileType).HasConversion<string>();
                e.Property(f => f.MediaType).HasMaxLength(100);
                e.Property(f => f.Safety).HasConversion<string>();
                e.Property(f => f.SafetySource).HasConversion<string>();
                e.Property(f => f.Metadata).HasColumnType("jsonb");
                e.Property(f => f.Embedding).HasColumnType("vector(1024)");
                e.Property(f => f.ImageEmbedding).HasColumnType("vector(768)");

                e.HasOne(f => f.Machine)
                    .WithMany(m => m.Files)
                    .HasForeignKey(f => f.MachineId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            model.Entity<Face>(e =>
            {
                e.HasIndex(f => f.FileId);
                e.HasIndex(f => f.PersonId);
                e.HasIndex(f => f.Embedding).HasMethod("hnsw").HasOperators("vector_cosine_ops");
                e.Property(f => f.Embedding).HasColumnType("vector(512)");

                e.HasOne(f => f.File).WithMany(f => f.Faces).HasForeignKey(f => f.FileId).OnDelete(DeleteBehavior.Cascade);
                e.HasOne(f => f.Person).WithMany(p => p.Faces).HasForeignKey(f => f.PersonId).OnDelete(DeleteBehavior.SetNull);
            });

            model.Entity<DescribeProvider>(e =>
            {
                e.HasIndex(p => p.Name).IsUnique();
                e.Property(p => p.Kind).HasConversion<string>();
                e.Property(p => p.BudgetPeriod).HasConversion<string>();
                e.Property(p => p.InputPricePerMillion).HasPrecision(12, 4);
                e.Property(p => p.OutputPricePerMillion).HasPrecision(12, 4);
                e.Property(p => p.BudgetUsd).HasPrecision(12, 4);
                e.Property(p => p.MaxSafety).HasConversion<string>();
            });

            model.Entity<SafetyCheckSettings>(e =>
            {
                e.Property(s => s.Mode).HasConversion<string>();
                e.Property(s => s.VisionKind).HasConversion<string>();
            });

            model.Entity<DescribeUsage>(e =>
            {
                e.HasKey(u => new { u.ProviderId, u.Day });
                e.Property(u => u.CostUsd).HasPrecision(14, 6);
                e.HasOne(u => u.Provider).WithMany().HasForeignKey(u => u.ProviderId).OnDelete(DeleteBehavior.Cascade);
            });

            model.Entity<IndexJob>(e =>
            {
                e.HasIndex(j => new { j.Kind, j.Status });
                e.HasIndex(j => j.MachineId);

                e.Property(j => j.Kind).HasConversion<string>();
                e.Property(j => j.Status).HasConversion<string>();
                e.Property(j => j.Stage).HasConversion<string>();
                e.Property(j => j.FollowUp).HasConversion<string>();

                e.HasOne(j => j.Machine)
                    .WithMany(m => m.Jobs)
                    .HasForeignKey(j => j.MachineId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            model.Entity<User>(e =>
            {
                e.HasIndex(u => u.UserName).IsUnique();
                e.Property(u => u.Role).HasConversion<string>();
            });

            model.Entity<UserSession>(e =>
            {
                e.HasIndex(s => s.TokenHash).IsUnique();
                e.HasIndex(s => s.UserId);

                e.HasOne(s => s.User)
                    .WithMany(u => u.Sessions)
                    .HasForeignKey(s => s.UserId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            model.Entity<MachineAccess>(e =>
            {
                e.HasIndex(a => new { a.UserId, a.MachineId }).IsUnique();
                e.HasIndex(a => a.MachineId);
                e.Property(a => a.Role).HasConversion<string>();

                e.HasOne(a => a.Machine)
                    .WithMany(m => m.Access)
                    .HasForeignKey(a => a.MachineId)
                    .OnDelete(DeleteBehavior.Cascade);
                e.HasOne(a => a.User)
                    .WithMany(u => u.MachineAccess)
                    .HasForeignKey(a => a.UserId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            model.Entity<IndexerStatus>(e =>
            {
                e.ToTable("indexer_status");
                e.HasKey(s => s.MachineId);
                e.Property(s => s.State).HasConversion<string>();
                e.Property(s => s.Config).HasColumnType("jsonb");
                e.Property(s => s.WatchPaths).HasColumnType("jsonb");
                e.HasOne(s => s.Machine).WithOne().HasForeignKey<IndexerStatus>(s => s.MachineId).OnDelete(DeleteBehavior.Cascade);
            });

            model.Entity<IndexerSettings>(e =>
            {
                e.HasKey(s => s.MachineId);
                e.Property(s => s.Settings).HasColumnType("jsonb");
                e.HasOne(s => s.Machine).WithOne().HasForeignKey<IndexerSettings>(s => s.MachineId).OnDelete(DeleteBehavior.Cascade);
            });

            model.Entity<IndexerCommand>(e =>
            {
                e.HasIndex(c => new { c.MachineId, c.Status });
                e.Property(c => c.Kind).HasConversion<string>();
                e.Property(c => c.Status).HasConversion<string>();
                e.HasOne(c => c.Machine).WithMany().HasForeignKey(c => c.MachineId).OnDelete(DeleteBehavior.Cascade);
            });

            model.Entity<MachineEnrollment>(e =>
            {
                e.HasIndex(x => x.CodeHash).IsUnique();
                e.HasOne(x => x.Machine).WithMany().HasForeignKey(x => x.MachineId).OnDelete(DeleteBehavior.Cascade);
            });

            model.Entity<AssistantSettings>(e => e.Property(s => s.Kind).HasConversion<string>());

            model.Entity<OAuthClient>(e => e.HasIndex(c => c.ClientId).IsUnique());

            model.Entity<OAuthGrant>(e =>
            {
                e.HasIndex(g => g.AccessTokenHash).IsUnique();
                e.HasIndex(g => g.RefreshTokenHash).IsUnique();
                e.HasIndex(g => g.UserId);
                e.HasOne(g => g.User).WithMany().HasForeignKey(g => g.UserId).OnDelete(DeleteBehavior.Cascade);
                e.HasOne(g => g.Client).WithMany(c => c.Grants).HasForeignKey(g => g.ClientId).OnDelete(DeleteBehavior.Cascade);
            });

            model.Entity<AccessToken>(e =>
            {
                e.HasIndex(t => t.TokenHash).IsUnique();
                e.HasIndex(t => t.UserId);
                e.HasOne(t => t.User).WithMany().HasForeignKey(t => t.UserId).OnDelete(DeleteBehavior.Cascade);
            });

            model.Entity<AssistantConversation>(e =>
            {
                e.HasIndex(c => new { c.UserId, c.UpdatedAt });
                e.HasOne(c => c.User).WithMany().HasForeignKey(c => c.UserId).OnDelete(DeleteBehavior.Cascade);
            });

            model.Entity<AssistantMessage>(e =>
            {
                e.HasIndex(m => new { m.ConversationId, m.Created });
                e.Property(m => m.Role).HasConversion<string>();
                e.Property(m => m.Files).HasColumnType("jsonb");
                e.HasOne(m => m.Conversation).WithMany(c => c.Messages).HasForeignKey(m => m.ConversationId).OnDelete(DeleteBehavior.Cascade);
            });

            model.Entity<IndexerLogEntry>(e =>
            {
                e.ToTable("indexer_logs");
                e.HasIndex(l => new { l.MachineId, l.At });
                e.Property(l => l.Level).HasConversion<string>();
                e.HasOne(l => l.Machine).WithMany().HasForeignKey(l => l.MachineId).OnDelete(DeleteBehavior.Cascade);
            });
        }
    }
}
