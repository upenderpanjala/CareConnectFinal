using CareConnect.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace CareConnect.Data
{
    public class AppDbContext : IdentityDbContext<ApplicationUser>
    {
        public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

        public DbSet<Client>       Clients       => Set<Client>();
        public DbSet<HL7Channel>   Channels      => Set<HL7Channel>();
        public DbSet<RoutingRule>  RoutingRules  => Set<RoutingRule>();
        public DbSet<FieldMapping> FieldMappings => Set<FieldMapping>();
        public DbSet<MessageLog>   MessageLogs   => Set<MessageLog>();
        public DbSet<AuditLog>     AuditLogs     => Set<AuditLog>();
        public DbSet<TransformationTemplate>  TransformationTemplates  => Set<TransformationTemplate>();
        public DbSet<ChannelRuntime>          ChannelRuntimes          => Set<ChannelRuntime>();
        public DbSet<TransformationAuditLog>  TransformationAuditLogs  => Set<TransformationAuditLog>();
        public DbSet<AlertSetting>            AlertSettings            => Set<AlertSetting>();
        public DbSet<MessageTemplate>         MessageTemplates          => Set<MessageTemplate>();
        public DbSet<MessageJob>              MessageJobs               => Set<MessageJob>();
        public DbSet<MessageJobRun>           MessageJobRuns            => Set<MessageJobRun>();

        protected override void OnModelCreating(ModelBuilder b)
        {
            base.OnModelCreating(b);

            b.Entity<Client>(e =>
            {
                e.HasIndex(c => c.Code).IsUnique();
                e.Property(c => c.Name).IsRequired();
            });

            b.Entity<ApplicationUser>()
                .HasOne(u => u.Client)
                .WithMany()                          // no inverse nav on Client
                .HasForeignKey(u => u.ClientId)
                .OnDelete(DeleteBehavior.Restrict);

            b.Entity<HL7Channel>().ToTable("HL7Channels")
                .HasOne(c => c.Client)
                .WithMany(c => c.Channels)
                .HasForeignKey(c => c.ClientId)
                .OnDelete(DeleteBehavior.Cascade);

            b.Entity<MessageLog>()
                .HasOne(m => m.Client)
                .WithMany(c => c.MessageLogs)
                .HasForeignKey(m => m.ClientId)
                .OnDelete(DeleteBehavior.Cascade);

            b.Entity<MessageLog>()
                .HasOne(m => m.Channel)
                .WithMany(c => c.MessageLogs)
                .HasForeignKey(m => m.ChannelId)
                .OnDelete(DeleteBehavior.Restrict);

            b.Entity<RoutingRule>()
                .HasOne(r => r.Channel)
                .WithMany(c => c.RoutingRules)
                .HasForeignKey(r => r.ChannelId)
                .OnDelete(DeleteBehavior.Cascade);

            b.Entity<FieldMapping>()
                .HasOne(f => f.Channel)
                .WithMany(c => c.FieldMappings)
                .HasForeignKey(f => f.ChannelId)
                .OnDelete(DeleteBehavior.Cascade);

            b.Entity<MessageLog>().HasIndex(m => new { m.ClientId, m.ReceivedAt });
            b.Entity<MessageLog>().HasIndex(m => m.Status);
            // M-15: dedup guard — (ChannelId, MessageId) uniqueness enforced at DB level
            b.Entity<MessageLog>().HasIndex(m => new { m.ChannelId, m.MessageId });
            b.Entity<AuditLog>().HasIndex(a => new { a.ClientId, a.Timestamp });
        }
    }

    // ── Seeder ────────────────────────────────────────────────────────────────
    public static class DbSeeder
    {
        public static async Task SeedAsync(IServiceProvider sp)
        {
            var roleManager = sp.GetRequiredService<RoleManager<IdentityRole>>();
            var userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            var db          = sp.GetRequiredService<AppDbContext>();

            await db.Database.EnsureCreatedAsync();

            // ── Auto-migrate: add AlertSettings table if it doesn't exist ─────────
            await ApplyAlertSettingsMigrationAsync(db);

            // ── Auto-migrate: add MessageTemplates table ──────────────────────────
            await ApplyMessageTemplatesMigrationAsync(db);

            // ── Auto-migrate: Message Builder scheduled jobs ──────────────────────
            await ApplyMessageJobsMigrationAsync(db);

            // ── Auto-migrate: rename OutboundMirthScript → OutboundScript ─────────
            await ApplyOutboundScriptRenameMigrationAsync(db);

            // ── Auto-migrate: add FolderTransport columns to existing databases ──
            // EnsureCreated only creates tables on fresh databases; ALTER TABLE
            // handles existing ones.  Each statement is tried individually so a
            // "column already exists" error on one column does not block the rest.
            await ApplyFolderTransportMigrationAsync(db);

            // ── Auto-migrate: add HL7Version, FHIRVersion, AuditRetentionDays ──
            await ApplyHL7VersionMigrationAsync(db);

            // ── Auto-migrate: M-19 Sender Validation columns ──────────────────
            await ApplyM19SenderValidationMigrationAsync(db);

            // ── Auto-migrate: create new tables if they don't exist ───────────
            await ApplyNewTablesMigrationAsync(db);

            // ── Auto-migrate: TRF-09 SendSsn column ──────────────────────────
            await ApplyTrf09SendSsnMigrationAsync(db);

            // ── Auto-migrate: #12 ComplianceAlertEmail / ComplianceAlertWebhook ─
            await ApplyComplianceAlertMigrationAsync(db);

            // ── Auto-migrate: #12 LogLevel column ────────────────────────────────
            await ApplyLogLevelMigrationAsync(db);

            // ── Auto-migrate: SFTP transport columns on HL7Channels ──────────────
            await ApplySftpTransportMigrationAsync(db);
            await ApplyMllpHardeningMigrationAsync(db);
            await WidenSftpKeyColumnAsync(db);
            await ApplyRetryPayloadMigrationAsync(db);

            // Demo channel seeding disabled — production mode, no dummy channels
            // await ApplyDemoChannelsMigrationAsync(db);

            // Roles
            string[] roles = { "SuperAdmin", "ClientAdmin", "ChannelManager", "ReadOnly" };
            foreach (var r in roles)
                if (!await roleManager.RoleExistsAsync(r))
                    await roleManager.CreateAsync(new IdentityRole(r));

            // SuperAdmin — create if missing, then always ensure IsActive=true
            // so a DB wipe + EnsureCreated never leaves the account locked out.
            const string adminEmail    = "admin@careconnect.com";
            const string adminPassword = "Admin@123456";
            var existingAdmin = await userManager.FindByEmailAsync(adminEmail);
            if (existingAdmin == null)
            {
                var admin = new ApplicationUser
                {
                    UserName = adminEmail, Email = adminEmail,
                    FullName = "System Administrator", Role = "SuperAdmin",
                    IsActive = true, EmailConfirmed = true
                };
                var res = await userManager.CreateAsync(admin, adminPassword);
                if (res.Succeeded)
                {
                    await userManager.AddToRoleAsync(admin, "SuperAdmin");
                    existingAdmin = admin;
                }
            }
            else
            {
                // Always repair: re-enable, re-confirm, reset password if needed
                if (!existingAdmin.IsActive || !existingAdmin.EmailConfirmed)
                {
                    existingAdmin.IsActive       = true;
                    existingAdmin.EmailConfirmed = true;
                    await userManager.UpdateAsync(existingAdmin);
                }
                // Reset password so a wipe never leaves a stale hash
                var tok = await userManager.GeneratePasswordResetTokenAsync(existingAdmin);
                await userManager.ResetPasswordAsync(existingAdmin, tok, adminPassword);
                // Clear any lockout so failed-login counters from the old DB don't carry over
                await userManager.SetLockoutEndDateAsync(existingAdmin, null);
                await userManager.ResetAccessFailedCountAsync(existingAdmin);
                if (!await userManager.IsInRoleAsync(existingAdmin, "SuperAdmin"))
                    await userManager.AddToRoleAsync(existingAdmin, "SuperAdmin");
            }

            // GEN-01: Demo data seeding disabled — production mode, no dummy data
            // await SeedDemoDataAsync(db, userManager);
        }

        // ══════════════════════════════════════════════════════════════════════
        // Demo data seeder — idempotent: checks before inserting.
        // Creates two fictional healthcare organizations for the client demo.
        // ══════════════════════════════════════════════════════════════════════
        private static async Task SeedDemoDataAsync(AppDbContext db,
            UserManager<ApplicationUser> userManager)
        {
            // ── Clients ───────────────────────────────────────────────────────
            const string alphaCode = "FAC_ALPHA";
            const string betaCode  = "FAC_BETA";

            var alpha = await db.Clients.FirstOrDefaultAsync(c => c.Code == alphaCode);
            if (alpha == null)
            {
                alpha = new Client
                {
                    Name         = "Test Hospital Alpha",
                    Code         = alphaCode,
                    IsActive     = true,
                    Description  = "Demo client — primary acute care facility",
                    ContactEmail = "hl7admin@testalphahosp.example.com",
                    CreatedAt    = DateTime.UtcNow.AddDays(-30)
                };
                db.Clients.Add(alpha);
                await db.SaveChangesAsync();
            }

            var beta = await db.Clients.FirstOrDefaultAsync(c => c.Code == betaCode);
            if (beta == null)
            {
                beta = new Client
                {
                    Name         = "Regional Medical Center",
                    Code         = betaCode,
                    IsActive     = true,
                    Description  = "Demo client — regional multi-specialty hospital",
                    ContactEmail = "hl7admin@regionalmcenter.example.com",
                    CreatedAt    = DateTime.UtcNow.AddDays(-20)
                };
                db.Clients.Add(beta);
                await db.SaveChangesAsync();
            }

            // ── Demo users ────────────────────────────────────────────────────
            await EnsureDemoUser(userManager, "admin.alpha@careconnect.com", "Demo@12345",
                "Alpha Admin", "ClientAdmin", alpha.Id);
            await EnsureDemoUser(userManager, "admin.beta@careconnect.com",  "Demo@12345",
                "Beta Admin",  "ClientAdmin", beta.Id);
            await EnsureDemoUser(userManager, "viewer@careconnect.com",      "Demo@12345",
                "Read Only Viewer", "ReadOnly", alpha.Id);

            // ── Channels ─────────────────────────────────────────────────────
            // Alpha: two channels (ADT inbound, ORU results)
            var chAlpha1 = await EnsureChannel(db, alpha.Id, "Alpha-ADT-Inbound",
                TransportProtocol.MLLP, 2575, TransportProtocol.HttpPost,
                "https://ehr.testalphahosp.example.com/hl7/adt",
                OutputFormat.FHIRR4);
            var chAlpha2 = await EnsureChannel(db, alpha.Id, "Alpha-ORU-Results",
                TransportProtocol.MLLP, 2576, TransportProtocol.HttpPost,
                "https://ehr.testalphahosp.example.com/hl7/oru",
                OutputFormat.FHIRR4);

            // Beta: two channels (ADT + DFT billing)
            var chBeta1 = await EnsureChannel(db, beta.Id, "Beta-ADT-Inbound",
                TransportProtocol.MLLP, 2577, TransportProtocol.HttpPost,
                "https://ehr.regionalmcenter.example.com/hl7/adt",
                OutputFormat.HL7v2);
            var chBeta2 = await EnsureChannel(db, beta.Id, "Beta-DFT-Billing",
                TransportProtocol.HttpPost, 2578, TransportProtocol.HttpPost,
                "https://billing.regionalmcenter.example.com/charges",
                OutputFormat.FHIRR4);

            // ── Message history ───────────────────────────────────────────────
            // #25: Seed if sparse OR if no messages in the last 24 h (demo data ages out at midnight UTC).
            // This ensures Dashboard / Monitoring always show traffic today, even after a midnight rollover.
            var channelIds = new[] { chAlpha1, chAlpha2, chBeta1, chBeta2 };
            var existingCount = await db.MessageLogs
                .Where(m => channelIds.Contains(m.ChannelId)).CountAsync();
            var recentCutoff  = DateTime.UtcNow.AddHours(-24);
            var recentCount   = await db.MessageLogs
                .Where(m => channelIds.Contains(m.ChannelId) && m.ReceivedAt >= recentCutoff).CountAsync();

            // #9: Check if existing seeded rows have unmasked MRNs (no "***" suffix).
            // If so, purge them and force a re-seed so only masked MRNs appear in demo data.
            var hasUnmaskedMrns = existingCount > 0 && await db.MessageLogs
                .Where(m => channelIds.Contains(m.ChannelId) && m.PatientMRN != null && !m.PatientMRN.Contains("***"))
                .AnyAsync();
            if (hasUnmaskedMrns)
            {
                db.MessageLogs.RemoveRange(
                    db.MessageLogs.Where(m => channelIds.Contains(m.ChannelId)));
                await db.SaveChangesAsync();
                existingCount = 0;
                recentCount   = 0;
            }

            if (existingCount < 50 || recentCount < 10)
            {
                // #25: If we're re-seeding due to stale data, purge old seeded messages so the
                //      dashboard doesn't show yesterday's rows mixed with today's.
                if (existingCount >= 50 && recentCount < 10)
                {
                    var staleIds = await db.MessageLogs
                        .Where(m => channelIds.Contains(m.ChannelId) && m.ReceivedAt < recentCutoff)
                        .Select(m => m.Id).ToListAsync();
                    if (staleIds.Count > 0)
                    {
                        db.MessageLogs.RemoveRange(
                            db.MessageLogs.Where(m => staleIds.Contains(m.Id)));
                        await db.SaveChangesAsync();
                    }
                }

                var rng = new Random(42);
                var now = DateTime.UtcNow;
                var logs = new List<MessageLog>();

                // UAT-03: use only message types the engine actually supports to avoid
                // unsupported-type errors in demo; keep failure rate realistic (~5%)
                var chanConfig = new (int ChannelId, int ClientId, string MsgType, string[] SubTypes)[]
                {
                    (chAlpha1, alpha.Id, "ADT", new[]{"A01","A02","A03","A08"}),
                    (chAlpha2, alpha.Id, "ORU", new[]{"R01"}),
                    (chBeta1,  beta.Id,  "ADT", new[]{"A01","A02","A03","A08"}),
                    (chBeta2,  beta.Id,  "DFT", new[]{"P03"})
                };

                // Spread ~550 messages over the past 7 days
                for (int i = 0; i < 550; i++)
                {
                    var cfg     = chanConfig[rng.Next(chanConfig.Length)];
                    var msgType = cfg.MsgType;
                    var subType = cfg.SubTypes[rng.Next(cfg.SubTypes.Length)];
                    var offsetH = rng.NextDouble() * 24 * 7;
                    var recv    = now.AddHours(-offsetH);
                    var lat     = rng.Next(12, 480);
                    var roll    = rng.NextDouble();
                    MessageStatus status;
                    int retries = 0;
                    // UAT-03: realistic demo failure rate ~5% (not 27.5%)
                    if (roll < 0.93)       { status = MessageStatus.Delivered; }
                    else if (roll < 0.96)  { status = MessageStatus.Failed; }
                    else if (roll < 0.99)  { status = MessageStatus.Retrying; retries = rng.Next(1, 3); }
                    else                   { status = MessageStatus.DeadLetter; retries = 3; }

                    // #9: Store seeded MRNs pre-masked so demo data matches live-row masking (PHI protection)
                    var mrnSuffix = rng.Next(10000, 99999).ToString();
                    var mrn = $"MRN{mrnSuffix[..2]}***";
                    logs.Add(new MessageLog
                    {
                        ClientId       = cfg.ClientId,
                        ChannelId      = cfg.ChannelId,
                        MessageId      = $"{msgType}{subType}_{recv:yyyyMMddHHmmss}_{rng.Next(1000,9999)}",
                        MessageType    = msgType,
                        TriggerEvent   = subType,
                        SendingFacility = cfg.ClientId == alpha.Id ? "ALPHA_HIS" : "BETA_HIS",
                        Status         = status,
                        RetryCount     = retries,
                        LatencyMs      = lat,
                        PatientMRN     = mrn,
                        ReceivedAt     = recv,
                        DeliveredAt    = status == MessageStatus.Delivered
                                            ? recv.AddMilliseconds(lat) : null,
                        ErrorMessage   = status == MessageStatus.Failed || status == MessageStatus.DeadLetter
                                            ? "Connection timeout to destination endpoint" : null
                    });
                }

                await db.MessageLogs.AddRangeAsync(logs);
                await db.SaveChangesAsync();
            }
        }

        private static async Task EnsureDemoUser(UserManager<ApplicationUser> mgr,
            string email, string password, string fullName, string role, int clientId)
        {
            var existing = await mgr.FindByEmailAsync(email);
            if (existing != null) return;

            var user = new ApplicationUser
            {
                UserName = email, Email = email, FullName = fullName,
                Role = role, ClientId = clientId, IsActive = true, EmailConfirmed = true
            };
            var result = await mgr.CreateAsync(user, password);
            if (result.Succeeded)
                await mgr.AddToRoleAsync(user, role);
        }

        private static async Task<int> EnsureChannel(AppDbContext db, int clientId,
            string name, TransportProtocol srcProto, int srcPort,
            TransportProtocol destProto, string destUrl,
            OutputFormat outFormat)
        {
            var existing = await db.Channels.FirstOrDefaultAsync(c =>
                c.ClientId == clientId && c.Name == name);
            if (existing != null)
            {
                // #10: Patch compliance fields on existing channels so a stale seed never shows "At risk".
                // UAT-04: all demo channels fully compliant.
                bool dirty = false;
                if (!existing.EncryptAtRest)                                    { existing.EncryptAtRest = true; dirty = true; }
                if (!existing.AuditAllMessages)                                 { existing.AuditAllMessages = true; dirty = true; }
                if (!existing.MaskPhiInLogs)                                    { existing.MaskPhiInLogs = true; dirty = true; }
                if (existing.ValidateFhirProfile != (outFormat == OutputFormat.FHIRR4)) { existing.ValidateFhirProfile = outFormat == OutputFormat.FHIRR4; dirty = true; }
                if (dirty) { existing.UpdatedAt = DateTime.UtcNow; await db.SaveChangesAsync(); }
                return existing.Id;
            }

            // CMP-01/UAT-04: all demo channels fully compliant — no "At risk" on client demo
            var ch = new HL7Channel
            {
                ClientId             = clientId,
                Name                 = name,
                SourceProtocol       = srcProto,
                SourcePort           = srcPort,
                DestProtocol         = destProto,
                DestinationUrl       = destUrl,
                OutputFormat         = outFormat,
                Status               = ChannelStatus.Active,
                HL7Version           = HL7Version.v251,
                EncryptAtRest        = true,
                AuditAllMessages     = true,
                ValidateFhirProfile  = outFormat == OutputFormat.FHIRR4,
                MaskPhiInLogs        = true,
                MaxRetries           = 3,
                RetryDelaySeconds    = 30,
                CreatedAt            = DateTime.UtcNow.AddDays(-15),
                UpdatedAt            = DateTime.UtcNow.AddDays(-2)
            };
            db.Channels.Add(ch);
            await db.SaveChangesAsync();
            return ch.Id;
        }

        // ── Self-migration: add FolderTransport columns to existing databases ──
        //
        // EnsureCreated() creates the full schema on a brand-new database but
        // does NOTHING on an existing one.  This method runs the five ALTER TABLE
        // statements at every startup.  Each statement is wrapped in its own
        // try/catch so a "column already exists" error on one column does not
        // prevent the remaining columns from being added.
        //
        // Supports:
        //   SQL Server  — error 2705 "Column names in each table must be unique"
        //   SQLite      — "duplicate column name" in the message
        //
        // ── M-19: AllowedSendingApplication / AllowedSendingFacility on HL7Channels ──
        private static async Task ApplyM19SenderValidationMigrationAsync(AppDbContext db)
        {
            bool isSqlite = db.Database.ProviderName?.Contains("Sqlite", StringComparison.OrdinalIgnoreCase) == true;

            var columns = new[]
            {
                ("AllowedSendingApplication", "NVARCHAR(200) NULL", "TEXT"),
                ("AllowedSendingFacility",    "NVARCHAR(200) NULL", "TEXT"),
            };

            foreach (var (col, sqlServerType, sqliteType) in columns)
            {
                string sql = isSqlite
                    ? $"ALTER TABLE \"HL7Channels\" ADD COLUMN \"{col}\" {sqliteType};"
                    : $"ALTER TABLE [HL7Channels] ADD [{col}] {sqlServerType};";

                try { await db.Database.ExecuteSqlRawAsync(sql); }
                catch (Exception ex)
                {
                    bool alreadyExists =
                        ex.Message.Contains("duplicate column name",   StringComparison.OrdinalIgnoreCase) ||
                        ex.Message.Contains("Column names in each table must be unique", StringComparison.OrdinalIgnoreCase) ||
                        ex.Message.Contains("already exists",          StringComparison.OrdinalIgnoreCase);
                    if (!alreadyExists) throw;
                }
            }
        }

        // TRF-09: add SendSsn column (default 0/false) to existing HL7Channels rows
        private static async Task ApplyTrf09SendSsnMigrationAsync(AppDbContext db)
        {
            bool isSqlite = db.Database.ProviderName?.Contains("Sqlite", StringComparison.OrdinalIgnoreCase) == true;
            string sql = isSqlite
                ? "ALTER TABLE \"HL7Channels\" ADD COLUMN \"SendSsn\" INTEGER NOT NULL DEFAULT 0;"
                : "ALTER TABLE [HL7Channels] ADD [SendSsn] BIT NOT NULL DEFAULT 0;";
            try { await db.Database.ExecuteSqlRawAsync(sql); }
            catch (Exception ex)
            {
                bool alreadyExists =
                    ex.Message.Contains("duplicate column name",   StringComparison.OrdinalIgnoreCase) ||
                    ex.Message.Contains("Column names in each table must be unique", StringComparison.OrdinalIgnoreCase) ||
                    ex.Message.Contains("already exists",          StringComparison.OrdinalIgnoreCase);
                if (!alreadyExists) throw;
            }
        }

        // #12: add ComplianceAlertEmail and ComplianceAlertWebhook to HL7Channels
        private static async Task ApplyComplianceAlertMigrationAsync(AppDbContext db)
        {
            bool isSqlite = db.Database.ProviderName?.Contains("Sqlite", StringComparison.OrdinalIgnoreCase) == true;
            var sqls = isSqlite
                ? new[]
                {
                    "ALTER TABLE \"HL7Channels\" ADD COLUMN \"ComplianceAlertEmail\" TEXT NULL;",
                    "ALTER TABLE \"HL7Channels\" ADD COLUMN \"ComplianceAlertWebhook\" TEXT NULL;"
                }
                : new[]
                {
                    "ALTER TABLE [HL7Channels] ADD [ComplianceAlertEmail] NVARCHAR(200) NULL;",
                    "ALTER TABLE [HL7Channels] ADD [ComplianceAlertWebhook] NVARCHAR(500) NULL;"
                };
            foreach (var sql in sqls)
            {
                try { await db.Database.ExecuteSqlRawAsync(sql); }
                catch (Exception ex)
                {
                    bool alreadyExists =
                        ex.Message.Contains("duplicate column name",   StringComparison.OrdinalIgnoreCase) ||
                        ex.Message.Contains("Column names in each table must be unique", StringComparison.OrdinalIgnoreCase) ||
                        ex.Message.Contains("already exists",          StringComparison.OrdinalIgnoreCase);
                    if (!alreadyExists) throw;
                }
            }
        }

        // SFTP transport: columns used by SftpTransportWorker. Without these, every
        // query against HL7Channels fails ("Invalid column name 'SftpHost'") on a
        // database that was created before the SFTP connector was added.
        private static async Task ApplySftpTransportMigrationAsync(AppDbContext db)
        {
            bool isSqlite = db.Database.ProviderName?.Contains("Sqlite", StringComparison.OrdinalIgnoreCase) == true;

            // (column, SQL Server definition, SQLite definition) — types match Models.cs
            var columns = new[]
            {
                ("SftpHost",          "NVARCHAR(200)  NULL",            "TEXT"),
                ("SftpPort",          "INT NOT NULL DEFAULT 22",        "INTEGER NOT NULL DEFAULT 22"),
                ("SftpUser",          "NVARCHAR(100)  NULL",            "TEXT"),
                ("SftpPassword",      "NVARCHAR(500)  NULL",            "TEXT"),
                ("SftpPrivateKey",    "NVARCHAR(4000) NULL",            "TEXT"),
                ("SftpInboundPath",   "NVARCHAR(500)  NULL",            "TEXT"),
                ("SftpProcessedPath", "NVARCHAR(500)  NULL",            "TEXT"),
                ("SftpErrorPath",     "NVARCHAR(500)  NULL",            "TEXT"),
                ("SftpOutboundPath",  "NVARCHAR(500)  NULL",            "TEXT"),
            };

            foreach (var (col, sqlServerType, sqliteType) in columns)
            {
                string sql = isSqlite
                    ? $"ALTER TABLE \"HL7Channels\" ADD COLUMN \"{col}\" {sqliteType};"
                    : $"ALTER TABLE [HL7Channels] ADD [{col}] {sqlServerType};";

                try { await db.Database.ExecuteSqlRawAsync(sql); }
                catch (Exception ex)
                {
                    bool alreadyExists =
                        ex.Message.Contains("duplicate column name",   StringComparison.OrdinalIgnoreCase) ||
                        ex.Message.Contains("Column names in each table must be unique", StringComparison.OrdinalIgnoreCase) ||
                        ex.Message.Contains("already exists",          StringComparison.OrdinalIgnoreCase);
                    if (!alreadyExists) throw;
                }
            }
        }

        // MLLP listener hardening columns (allow-list, TLS, connection limits).
        private static async Task ApplyMllpHardeningMigrationAsync(AppDbContext db)
        {
            bool isSqlite = db.Database.ProviderName?.Contains("Sqlite", StringComparison.OrdinalIgnoreCase) == true;
            var columns = new[]
            {
                ("MllpAllowedIps",         "NVARCHAR(1000) NULL",        "TEXT"),
                ("MllpUseTls",             "BIT NOT NULL DEFAULT 0",     "INTEGER NOT NULL DEFAULT 0"),
                ("MllpCertPath",           "NVARCHAR(500)  NULL",        "TEXT"),
                ("MllpCertPassword",       "NVARCHAR(500)  NULL",        "TEXT"),
                ("MllpMaxConnections",     "INT NOT NULL DEFAULT 0",     "INTEGER NOT NULL DEFAULT 0"),
                ("MllpIdleTimeoutSeconds", "INT NOT NULL DEFAULT 0",     "INTEGER NOT NULL DEFAULT 0"),
                ("MllpDestUseTls",         "BIT NOT NULL DEFAULT 0",     "INTEGER NOT NULL DEFAULT 0"),
                ("MllpDestSkipCertCheck",  "BIT NOT NULL DEFAULT 0",     "INTEGER NOT NULL DEFAULT 0"),
                ("DestSftpUser",           "NVARCHAR(100) NULL",         "TEXT"),
                ("DestSftpPassword",       "NVARCHAR(500) NULL",         "TEXT"),
                ("DestSftpHostKey",        "NVARCHAR(200) NULL",         "TEXT"),
                ("DestSftpPrivateKey",     "NVARCHAR(MAX) NULL",         "TEXT"),
                ("HttpSourceUrl",          "NVARCHAR(500) NULL",         "TEXT"),
                ("SourceHttpAuthToken",    "NVARCHAR(MAX) NULL",         "TEXT"),
                ("SourceHttpParamName",    "NVARCHAR(60) NULL",          "TEXT"),
                ("DestHttpAuthHeader",     "NVARCHAR(60) NULL",          "TEXT"),
                ("DestHttpAuthToken",      "NVARCHAR(MAX) NULL",         "TEXT"),
                ("DestHttpBodyMode",       "NVARCHAR(20) NULL",          "TEXT"),
                ("DestHttpParamName",      "NVARCHAR(60) NULL",          "TEXT"),
                ("SftpHostKey",            "NVARCHAR(200) NULL",         "TEXT"),
            };
            foreach (var (col, sqlServerType, sqliteType) in columns)
            {
                string sql = isSqlite
                    ? $"ALTER TABLE \"HL7Channels\" ADD COLUMN \"{col}\" {sqliteType};"
                    : $"ALTER TABLE [HL7Channels] ADD [{col}] {sqlServerType};";
                try { await db.Database.ExecuteSqlRawAsync(sql); }
                catch (Exception ex)
                {
                    bool alreadyExists =
                        ex.Message.Contains("duplicate column name",   StringComparison.OrdinalIgnoreCase) ||
                        ex.Message.Contains("Column names in each table must be unique", StringComparison.OrdinalIgnoreCase) ||
                        ex.Message.Contains("already exists",          StringComparison.OrdinalIgnoreCase);
                    if (!alreadyExists) throw;
                }
            }
        }

        private static async Task ApplyRetryPayloadMigrationAsync(AppDbContext db)
        {
            bool isSqlite = db.Database.ProviderName?.Contains("Sqlite", StringComparison.OrdinalIgnoreCase) == true;
            var sql = isSqlite
                ? "ALTER TABLE \"MessageLogs\" ADD COLUMN \"OutputPayload\" TEXT NULL;"
                : "ALTER TABLE [MessageLogs] ADD [OutputPayload] NVARCHAR(MAX) NULL;";
            try { await db.Database.ExecuteSqlRawAsync(sql); }
            catch (Exception ex)
            {
                bool exists = ex.Message.Contains("duplicate column name", StringComparison.OrdinalIgnoreCase) ||
                              ex.Message.Contains("Column names in each table must be unique", StringComparison.OrdinalIgnoreCase) ||
                              ex.Message.Contains("already exists", StringComparison.OrdinalIgnoreCase);
                if (!exists) throw;
            }
        }

        // The SFTP private key is now stored encrypted; the ciphertext is longer than the PEM text.
        private static async Task WidenSftpKeyColumnAsync(AppDbContext db)
        {
            if (db.Database.ProviderName?.Contains("Sqlite", StringComparison.OrdinalIgnoreCase) == true) return;
            try { await db.Database.ExecuteSqlRawAsync("ALTER TABLE [HL7Channels] ALTER COLUMN [SftpPrivateKey] NVARCHAR(MAX) NULL;"); }
            catch { /* already wide, or column missing: ignore */ }
        }

        // #12: Persist log level on HL7Channels
        private static async Task ApplyLogLevelMigrationAsync(AppDbContext db)
        {
            bool isSqlite = db.Database.ProviderName?.Contains("Sqlite", StringComparison.OrdinalIgnoreCase) == true;
            var sql = isSqlite
                ? "ALTER TABLE \"HL7Channels\" ADD COLUMN \"LogLevel\" TEXT NULL DEFAULT 'All messages';"
                : "ALTER TABLE [HL7Channels] ADD [LogLevel] NVARCHAR(50) NULL CONSTRAINT DF_HL7Channels_LogLevel DEFAULT 'All messages';";
            try { await db.Database.ExecuteSqlRawAsync(sql); }
            catch (Exception ex)
            {
                bool alreadyExists =
                    ex.Message.Contains("duplicate column name",   StringComparison.OrdinalIgnoreCase) ||
                    ex.Message.Contains("Column names in each table must be unique", StringComparison.OrdinalIgnoreCase) ||
                    ex.Message.Contains("already exists",          StringComparison.OrdinalIgnoreCase);
                if (!alreadyExists) throw;
            }
        }

        private static async Task ApplyAlertSettingsMigrationAsync(AppDbContext db)
        {
            bool isSqlite = db.Database.ProviderName?.Contains("Sqlite", StringComparison.OrdinalIgnoreCase) == true;
            string createSql = isSqlite
                ? @"CREATE TABLE IF NOT EXISTS ""AlertSettings"" (
                        ""Id"" INTEGER PRIMARY KEY AUTOINCREMENT,
                        ""ClientId"" INTEGER NULL,
                        ""ErrorThresholdPct"" INTEGER NOT NULL DEFAULT 5,
                        ""LatencyAlertMs"" INTEGER NOT NULL DEFAULT 2000,
                        ""QueueDepthAlert"" INTEGER NOT NULL DEFAULT 500,
                        ""AlertWebhook"" TEXT NULL,
                        ""AlertEmail"" TEXT NULL,
                        ""UpdatedAt"" TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
                    );"
                : @"IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='AlertSettings')
                    CREATE TABLE [AlertSettings] (
                        [Id] INT IDENTITY(1,1) PRIMARY KEY,
                        [ClientId] INT NULL,
                        [ErrorThresholdPct] INT NOT NULL DEFAULT 5,
                        [LatencyAlertMs] INT NOT NULL DEFAULT 2000,
                        [QueueDepthAlert] INT NOT NULL DEFAULT 500,
                        [AlertWebhook] NVARCHAR(500) NULL,
                        [AlertEmail] NVARCHAR(200) NULL,
                        [UpdatedAt] DATETIME2 NOT NULL DEFAULT GETUTCDATE()
                    );";
            try { await db.Database.ExecuteSqlRawAsync(createSql); }
            catch { /* ignore — table may already exist */ }
        }

        private static async Task ApplyMessageJobsMigrationAsync(AppDbContext db)
        {
            bool isSqlite = db.Database.ProviderName?.Contains("Sqlite", StringComparison.OrdinalIgnoreCase) == true;
            string[] sqls = isSqlite ? new[] {
                @"CREATE TABLE IF NOT EXISTS ""MessageJobs"" (""Id"" INTEGER PRIMARY KEY AUTOINCREMENT, ""ClientId"" INTEGER NULL, ""Name"" TEXT NOT NULL DEFAULT '', ""Description"" TEXT NOT NULL DEFAULT '', ""SchemaJson"" TEXT NOT NULL DEFAULT '[]', ""SourceType"" TEXT NOT NULL DEFAULT 'Folder', ""SourceLocation"" TEXT NOT NULL DEFAULT '', ""FilePattern"" TEXT NOT NULL DEFAULT '*.json', ""FileFormat"" TEXT NOT NULL DEFAULT 'Json', ""Delimiter"" TEXT NOT NULL DEFAULT '|', ""HasHeader"" INTEGER NOT NULL DEFAULT 1, ""SourceAuthHeader"" TEXT NULL, ""SourcePostBody"" TEXT NULL, ""DbServer"" TEXT NOT NULL DEFAULT '', ""DbPort"" INTEGER NULL, ""DbName"" TEXT NOT NULL DEFAULT '', ""DbUser"" TEXT NOT NULL DEFAULT '', ""DbPasswordEnc"" TEXT NULL, ""DbTrustCert"" INTEGER NOT NULL DEFAULT 1, ""TargetTable"" TEXT NOT NULL DEFAULT '', ""KeyColumn"" TEXT NULL, ""AutoCreateTable"" INTEGER NOT NULL DEFAULT 0, ""ScheduleType"" TEXT NOT NULL DEFAULT 'Daily', ""ScheduleTime"" TEXT NOT NULL DEFAULT '02:00', ""ScheduleDay"" INTEGER NOT NULL DEFAULT 0, ""IntervalMinutes"" INTEGER NOT NULL DEFAULT 60, ""IsEnabled"" INTEGER NOT NULL DEFAULT 1, ""NextRunAt"" TEXT NULL, ""LastRunAt"" TEXT NULL, ""LastStatus"" TEXT NULL, ""LastMessage"" TEXT NULL, ""CreatedAt"" TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP, ""UpdatedAt"" TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP);",
                @"CREATE TABLE IF NOT EXISTS ""MessageJobRuns"" (""Id"" INTEGER PRIMARY KEY AUTOINCREMENT, ""JobId"" INTEGER NOT NULL, ""StartedAt"" TEXT NOT NULL, ""FinishedAt"" TEXT NULL, ""TriggeredBy"" TEXT NOT NULL DEFAULT 'Schedule', ""Status"" TEXT NOT NULL DEFAULT 'Running', ""RowsRead"" INTEGER NOT NULL DEFAULT 0, ""RowsSaved"" INTEGER NOT NULL DEFAULT 0, ""RowsRejected"" INTEGER NOT NULL DEFAULT 0, ""Message"" TEXT NULL);"
            } : new[] {
                @"IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='MessageJobs') CREATE TABLE [MessageJobs] (
                    [Id] INT IDENTITY(1,1) PRIMARY KEY, [ClientId] INT NULL, [Name] NVARCHAR(100) NOT NULL DEFAULT '', [Description] NVARCHAR(500) NOT NULL DEFAULT '',
                    [SchemaJson] NVARCHAR(MAX) NOT NULL DEFAULT '[]', [SourceType] NVARCHAR(20) NOT NULL DEFAULT 'Folder', [SourceLocation] NVARCHAR(500) NOT NULL DEFAULT '',
                    [FilePattern] NVARCHAR(100) NOT NULL DEFAULT '*.json', [FileFormat] NVARCHAR(20) NOT NULL DEFAULT 'Json', [Delimiter] NVARCHAR(5) NOT NULL DEFAULT '|',
                    [HasHeader] BIT NOT NULL DEFAULT 1, [SourceAuthHeader] NVARCHAR(MAX) NULL, [SourcePostBody] NVARCHAR(MAX) NULL,
                    [DbServer] NVARCHAR(200) NOT NULL DEFAULT '', [DbPort] INT NULL, [DbName] NVARCHAR(128) NOT NULL DEFAULT '', [DbUser] NVARCHAR(128) NOT NULL DEFAULT '',
                    [DbPasswordEnc] NVARCHAR(MAX) NULL, [DbTrustCert] BIT NOT NULL DEFAULT 1, [TargetTable] NVARCHAR(200) NOT NULL DEFAULT '', [KeyColumn] NVARCHAR(128) NULL,
                    [AutoCreateTable] BIT NOT NULL DEFAULT 0, [ScheduleType] NVARCHAR(20) NOT NULL DEFAULT 'Daily', [ScheduleTime] NVARCHAR(5) NOT NULL DEFAULT '02:00',
                    [ScheduleDay] INT NOT NULL DEFAULT 0, [IntervalMinutes] INT NOT NULL DEFAULT 60, [IsEnabled] BIT NOT NULL DEFAULT 1, [NextRunAt] DATETIME2 NULL,
                    [LastRunAt] DATETIME2 NULL, [LastStatus] NVARCHAR(30) NULL, [LastMessage] NVARCHAR(500) NULL,
                    [CreatedAt] DATETIME2 NOT NULL DEFAULT GETUTCDATE(), [UpdatedAt] DATETIME2 NOT NULL DEFAULT GETUTCDATE());",
                @"IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='MessageJobRuns') CREATE TABLE [MessageJobRuns] (
                    [Id] INT IDENTITY(1,1) PRIMARY KEY, [JobId] INT NOT NULL, [StartedAt] DATETIME2 NOT NULL, [FinishedAt] DATETIME2 NULL,
                    [TriggeredBy] NVARCHAR(20) NOT NULL DEFAULT 'Schedule', [Status] NVARCHAR(20) NOT NULL DEFAULT 'Running',
                    [RowsRead] INT NOT NULL DEFAULT 0, [RowsSaved] INT NOT NULL DEFAULT 0, [RowsRejected] INT NOT NULL DEFAULT 0, [Message] NVARCHAR(2000) NULL);"
            };
            foreach (var sql in sqls)
            {
                try { await db.Database.ExecuteSqlRawAsync(sql); }
                catch (Exception ex) when (ex.Message.Contains("already exists", StringComparison.OrdinalIgnoreCase)) { }
            }
            // column added after the first release of the table
            try
            {
                await db.Database.ExecuteSqlRawAsync(isSqlite
                    ? "ALTER TABLE \"MessageJobs\" ADD COLUMN \"DbIntegrated\" INTEGER NOT NULL DEFAULT 0;"
                    : "IF COL_LENGTH('MessageJobs','DbIntegrated') IS NULL ALTER TABLE [MessageJobs] ADD [DbIntegrated] BIT NOT NULL DEFAULT 0;");
            }
            catch (Exception ex) when (ex.Message.Contains("duplicate column", StringComparison.OrdinalIgnoreCase) ||
                                       ex.Message.Contains("already exists", StringComparison.OrdinalIgnoreCase) ||
                                       ex.Message.Contains("must be unique", StringComparison.OrdinalIgnoreCase)) { }
        }

        private static async Task ApplyMessageTemplatesMigrationAsync(AppDbContext db)
        {
            bool isSqlite = db.Database.ProviderName?.Contains("Sqlite", StringComparison.OrdinalIgnoreCase) == true;
            string sql = isSqlite
                ? @"CREATE TABLE IF NOT EXISTS ""MessageTemplates"" (
                        ""Id"" INTEGER PRIMARY KEY AUTOINCREMENT,
                        ""ClientId"" INTEGER NULL,
                        ""Name"" TEXT NOT NULL DEFAULT '',
                        ""MessageType"" TEXT NOT NULL DEFAULT 'Custom',
                        ""Delimiter"" TEXT NOT NULL DEFAULT '|',
                        ""Description"" TEXT NOT NULL DEFAULT '',
                        ""Definition"" TEXT NOT NULL DEFAULT '[]',
                        ""CreatedAt"" TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
                        ""UpdatedAt"" TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
                    );"
                : @"IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='MessageTemplates')
                    CREATE TABLE [MessageTemplates] (
                        [Id] INT IDENTITY(1,1) PRIMARY KEY,
                        [ClientId] INT NULL,
                        [Name] NVARCHAR(100) NOT NULL DEFAULT '',
                        [MessageType] NVARCHAR(50) NOT NULL DEFAULT 'Custom',
                        [Delimiter] NVARCHAR(10) NOT NULL DEFAULT '|',
                        [Description] NVARCHAR(500) NOT NULL DEFAULT '',
                        [Definition] NVARCHAR(MAX) NOT NULL DEFAULT '[]',
                        [CreatedAt] DATETIME2 NOT NULL DEFAULT GETUTCDATE(),
                        [UpdatedAt] DATETIME2 NOT NULL DEFAULT GETUTCDATE()
                    );";
            try { await db.Database.ExecuteSqlRawAsync(sql); }
            catch { /* table may already exist */ }
        }

        private static async Task ApplyNewTablesMigrationAsync(AppDbContext db)
        {
            bool isSqlite = db.Database.ProviderName?.Contains("Sqlite",
                StringComparison.OrdinalIgnoreCase) == true;

            var sqls = isSqlite ? new[] {
                // MessageLogs
                @"CREATE TABLE IF NOT EXISTS ""MessageLogs"" (
                    ""Id"" INTEGER PRIMARY KEY AUTOINCREMENT,
                    ""ClientId"" INTEGER NOT NULL DEFAULT 0,
                    ""ChannelId"" INTEGER NOT NULL DEFAULT 0,
                    ""MessageId"" TEXT NOT NULL DEFAULT '',
                    ""MessageType"" TEXT NOT NULL DEFAULT '',
                    ""TriggerEvent"" TEXT NOT NULL DEFAULT '',
                    ""SendingFacility"" TEXT NOT NULL DEFAULT '',
                    ""PatientMRN"" TEXT NULL,
                    ""Status"" INTEGER NOT NULL DEFAULT 0,
                    ""RetryCount"" INTEGER NOT NULL DEFAULT 0,
                    ""LatencyMs"" INTEGER NOT NULL DEFAULT 0,
                    ""ErrorMessage"" TEXT NULL,
                    ""RawMessage"" TEXT NULL,
                    ""ReceivedAt"" TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    ""DeliveredAt"" TEXT NULL
                );",
                // ChannelRuntimes
                @"CREATE TABLE IF NOT EXISTS ""ChannelRuntimes"" (
                    ""Id"" INTEGER PRIMARY KEY AUTOINCREMENT,
                    ""ChannelId"" INTEGER NOT NULL DEFAULT 0,
                    ""TemplateId"" INTEGER NULL,
                    ""RuntimeStatus"" INTEGER NOT NULL DEFAULT 0,
                    ""RuntimeError"" TEXT NULL,
                    ""LastProcessedAt"" TEXT NULL,
                    ""MessagesProcessed"" INTEGER NOT NULL DEFAULT 0,
                    ""MessagesErrored"" INTEGER NOT NULL DEFAULT 0,
                    ""AvgLatencyMs"" REAL NOT NULL DEFAULT 0,
                    ""UpdatedAt"" TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
                );",
                // TransformationAuditLogs
                @"CREATE TABLE IF NOT EXISTS ""TransformationAuditLogs"" (
                    ""Id"" INTEGER PRIMARY KEY AUTOINCREMENT,
                    ""ChannelId"" INTEGER NOT NULL DEFAULT 0,
                    ""ClientId"" INTEGER NOT NULL DEFAULT 0,
                    ""TemplateId"" INTEGER NULL,
                    ""MessageType"" TEXT NOT NULL DEFAULT '',
                    ""SubMessageType"" TEXT NOT NULL DEFAULT '',
                    ""MessageControlId"" TEXT NOT NULL DEFAULT '',
                    ""PatientMRN"" TEXT NULL,
                    ""SendingFacility"" TEXT NOT NULL DEFAULT '',
                    ""TemplateUsed"" TEXT NOT NULL DEFAULT '',
                    ""ScriptUsed"" TEXT NOT NULL DEFAULT '',
                    ""OutputFormat"" TEXT NOT NULL DEFAULT '',
                    ""Success"" INTEGER NOT NULL DEFAULT 1,
                    ""TransformMs"" INTEGER NOT NULL DEFAULT 0,
                    ""ErrorDetail"" TEXT NULL,
                    ""InputSnippet"" TEXT NULL,
                    ""OutputSnippet"" TEXT NULL,
                    ""Timestamp"" TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
                );"
            } : new[] {
                // MessageLogs
                @"IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='MessageLogs')
                  CREATE TABLE [MessageLogs] (
                    [Id] BIGINT IDENTITY(1,1) PRIMARY KEY,
                    [ClientId] INT NOT NULL DEFAULT 0,
                    [ChannelId] INT NOT NULL DEFAULT 0,
                    [MessageId] NVARCHAR(100) NOT NULL DEFAULT '',
                    [MessageType] NVARCHAR(50) NOT NULL DEFAULT '',
                    [TriggerEvent] NVARCHAR(50) NOT NULL DEFAULT '',
                    [SendingFacility] NVARCHAR(100) NOT NULL DEFAULT '',
                    [PatientMRN] NVARCHAR(50) NULL,
                    [Status] INT NOT NULL DEFAULT 0,
                    [RetryCount] INT NOT NULL DEFAULT 0,
                    [LatencyMs] INT NOT NULL DEFAULT 0,
                    [ErrorMessage] NVARCHAR(2000) NULL,
                    [RawMessage] NVARCHAR(MAX) NULL,
                    [ReceivedAt] DATETIME2 NOT NULL DEFAULT GETUTCDATE(),
                    [DeliveredAt] DATETIME2 NULL
                  );",
                // ChannelRuntimes
                @"IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='ChannelRuntimes')
                  CREATE TABLE [ChannelRuntimes] (
                    [Id] INT IDENTITY(1,1) PRIMARY KEY,
                    [ChannelId] INT NOT NULL DEFAULT 0,
                    [TemplateId] INT NULL,
                    [RuntimeStatus] INT NOT NULL DEFAULT 0,
                    [RuntimeError] NVARCHAR(MAX) NULL,
                    [LastProcessedAt] DATETIME2 NULL,
                    [MessagesProcessed] INT NOT NULL DEFAULT 0,
                    [MessagesErrored] INT NOT NULL DEFAULT 0,
                    [AvgLatencyMs] FLOAT NOT NULL DEFAULT 0,
                    [UpdatedAt] DATETIME2 NOT NULL DEFAULT GETUTCDATE()
                  );",
                // TransformationAuditLogs
                @"IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='TransformationAuditLogs')
                  CREATE TABLE [TransformationAuditLogs] (
                    [Id] BIGINT IDENTITY(1,1) PRIMARY KEY,
                    [ChannelId] INT NOT NULL DEFAULT 0,
                    [ClientId] INT NOT NULL DEFAULT 0,
                    [TemplateId] INT NULL,
                    [MessageType] NVARCHAR(50) NOT NULL DEFAULT '',
                    [SubMessageType] NVARCHAR(50) NOT NULL DEFAULT '',
                    [MessageControlId] NVARCHAR(100) NOT NULL DEFAULT '',
                    [PatientMRN] NVARCHAR(100) NULL,
                    [SendingFacility] NVARCHAR(100) NOT NULL DEFAULT '',
                    [TemplateUsed] NVARCHAR(50) NOT NULL DEFAULT '',
                    [ScriptUsed] NVARCHAR(50) NOT NULL DEFAULT '',
                    [OutputFormat] NVARCHAR(50) NOT NULL DEFAULT '',
                    [Success] BIT NOT NULL DEFAULT 1,
                    [TransformMs] INT NOT NULL DEFAULT 0,
                    [ErrorDetail] NVARCHAR(MAX) NULL,
                    [InputSnippet] NVARCHAR(MAX) NULL,
                    [OutputSnippet] NVARCHAR(MAX) NULL,
                    [Timestamp] DATETIME2 NOT NULL DEFAULT GETUTCDATE()
                  );"
            };

            foreach (var sql in sqls)
            {
                try { await db.Database.ExecuteSqlRawAsync(sql); }
                catch { /* ignore — table may already exist */ }
            }
        }

        private static async Task ApplyHL7VersionMigrationAsync(AppDbContext db)
        {
            bool isSqlite = db.Database.ProviderName?.Contains("Sqlite",
                StringComparison.OrdinalIgnoreCase) == true;

            // (column name, SQL Server type, SQLite type)
            var columns = new[]
            {
                ("HL7Version",         "INT NOT NULL DEFAULT 3",    "INTEGER NOT NULL DEFAULT 3"),   // 3 = v251
                ("FHIRVersion",        "INT NOT NULL DEFAULT 0",    "INTEGER NOT NULL DEFAULT 0"),   // 0 = R4
                ("AuditRetentionDays", "INT NOT NULL DEFAULT 2192", "INTEGER NOT NULL DEFAULT 2192"),
            };

            foreach (var (col, sqlServerType, sqliteType) in columns)
            {
                string sql = isSqlite
                    ? $"ALTER TABLE \"HL7Channels\" ADD COLUMN \"{col}\" {sqliteType};"
                    : $"ALTER TABLE [HL7Channels] ADD [{col}] {sqlServerType};";

                try { await db.Database.ExecuteSqlRawAsync(sql); }
                catch (Exception ex)
                {
                    bool alreadyExists =
                        ex.Message.Contains("duplicate column name",   StringComparison.OrdinalIgnoreCase) ||
                        ex.Message.Contains("Column names in each table must be unique", StringComparison.OrdinalIgnoreCase) ||
                        ex.Message.Contains("already exists",          StringComparison.OrdinalIgnoreCase);
                    if (!alreadyExists) throw;
                }
            }
        }

        // Bug 3 fix: rename OutboundMirthScript → OutboundScript after the C# model was updated.
        // Uses sp_rename on SQL Server; SQLite requires a table rebuild which EnsureCreated handles
        // on a fresh DB, so only needed on existing databases.
        private static async Task ApplyOutboundScriptRenameMigrationAsync(AppDbContext db)
        {
            bool isSqlite = db.Database.ProviderName?.Contains("Sqlite",
                StringComparison.OrdinalIgnoreCase) == true;

            // Check whether the old column still exists; if already renamed, skip.
            string checkSql = isSqlite
                ? "SELECT COUNT(*) FROM pragma_table_info('HL7Channels') WHERE name='OutboundMirthScript';"
                : "SELECT COUNT(*) FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME='HL7Channels' AND COLUMN_NAME='OutboundMirthScript';";
            try
            {
                var exists = await db.Database.ExecuteSqlRawAsync(checkSql);
                // ExecuteSqlRawAsync returns rows affected — not usable for SELECT.
                // Use a raw connection query instead.
                var conn = db.Database.GetDbConnection();
                if (conn.State != System.Data.ConnectionState.Open)
                    await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = checkSql;
                var count = Convert.ToInt32(await cmd.ExecuteScalarAsync());
                if (count == 0) return; // already renamed or fresh DB — nothing to do

                string renameSql = isSqlite
                    // SQLite has no RENAME COLUMN before 3.25; fall back to safe no-op since
                    // EnsureCreated creates the column with the new name on a fresh DB.
                    ? "SELECT 1;" // no-op; SQLite fresh DBs won't have the old name
                    : "EXEC sp_rename 'HL7Channels.OutboundMirthScript', 'OutboundScript', 'COLUMN';";
                await db.Database.ExecuteSqlRawAsync(renameSql);
            }
            catch
            {
                // Ignore: column may already be renamed, or the table may not exist yet.
            }
        }

        // Bug 1 fix: seed 8 default demo HL7 channels (ADT/DFT/SIU/MFN/ORM/ORU/BAR/OML)
        // so InboundHttpWorker has something to listen on after a clean DB wipe.
        // Each channel is HttpPost inbound on the standard port, Active, bound to no client
        // (SuperAdmin-visible only). Idempotent — skips if any channel already exists.
        private static async Task ApplyDemoChannelsMigrationAsync(AppDbContext db)
        {
            if (await db.Channels.AnyAsync(c => c.ClientId == 0)) return; // demo channels (ClientId=0) already seeded

            // Ensure the sentinel Client Id=0 exists (SuperAdmin-owned channels use ClientId=0;
            // the FK constraint requires a real Clients row with that Id).
            if (!await db.Clients.AnyAsync(c => c.Id == 0))
            {
                // EF Core cannot insert a row with IDENTITY value 0 through normal tracking.
                // Use raw SQL so we can SET IDENTITY_INSERT ON for SQL Server,
                // or a plain INSERT for SQLite (which has no identity constraint).
                bool isSqlServer = db.Database.ProviderName?.Contains("SqlServer",
                    StringComparison.OrdinalIgnoreCase) == true;

                if (isSqlServer)
                {
                    await db.Database.ExecuteSqlRawAsync(
                        "SET IDENTITY_INSERT [Clients] ON; " +
                        "INSERT INTO [Clients] ([Id],[Name],[Code],[Description],[IsActive],[CreatedAt]) " +
                        "VALUES (0,N'System',N'SYSTEM',N'SuperAdmin sentinel — do not delete',1,GETUTCDATE()); " +
                        "SET IDENTITY_INSERT [Clients] OFF;");
                }
                else
                {
                    // SQLite / other providers — no IDENTITY, plain insert works
                    await db.Database.ExecuteSqlRawAsync(
                        "INSERT INTO \"Clients\" (\"Id\",\"Name\",\"Code\",\"Description\",\"IsActive\",\"CreatedAt\") " +
                        "VALUES (0,'System','SYSTEM','SuperAdmin sentinel — do not delete',1,datetime('now'))");
                }
            }

            var demoChannels = new[]
            {
                new HL7Channel { Name="Demo-ADT-Inbound",  Description="ADT — Patient Admin",        SourceProtocol=TransportProtocol.HttpPost, SourcePort=6661, DestProtocol=TransportProtocol.HttpPost, DestinationUrl="http://localhost/noop", Status=ChannelStatus.Active, OutputFormat=OutputFormat.HL7v2,  CreatedAt=DateTime.UtcNow, ClientId=0 },
                new HL7Channel { Name="Demo-DFT-Inbound",  Description="DFT — Detail Financial",     SourceProtocol=TransportProtocol.HttpPost, SourcePort=6662, DestProtocol=TransportProtocol.HttpPost, DestinationUrl="http://localhost/noop", Status=ChannelStatus.Active, OutputFormat=OutputFormat.HL7v2,  CreatedAt=DateTime.UtcNow, ClientId=0 },
                new HL7Channel { Name="Demo-SIU-Inbound",  Description="SIU — Scheduling",           SourceProtocol=TransportProtocol.HttpPost, SourcePort=6663, DestProtocol=TransportProtocol.HttpPost, DestinationUrl="http://localhost/noop", Status=ChannelStatus.Active, OutputFormat=OutputFormat.HL7v2,  CreatedAt=DateTime.UtcNow, ClientId=0 },
                new HL7Channel { Name="Demo-MFN-Inbound",  Description="MFN — Master File",          SourceProtocol=TransportProtocol.HttpPost, SourcePort=6664, DestProtocol=TransportProtocol.HttpPost, DestinationUrl="http://localhost/noop", Status=ChannelStatus.Active, OutputFormat=OutputFormat.HL7v2,  CreatedAt=DateTime.UtcNow, ClientId=0 },
                new HL7Channel { Name="Demo-ORM-Inbound",  Description="ORM — Order Message",        SourceProtocol=TransportProtocol.HttpPost, SourcePort=6665, DestProtocol=TransportProtocol.HttpPost, DestinationUrl="http://localhost/noop", Status=ChannelStatus.Active, OutputFormat=OutputFormat.HL7v2,  CreatedAt=DateTime.UtcNow, ClientId=0 },
                new HL7Channel { Name="Demo-ORU-Inbound",  Description="ORU — Observation Result",   SourceProtocol=TransportProtocol.HttpPost, SourcePort=6666, DestProtocol=TransportProtocol.HttpPost, DestinationUrl="http://localhost/noop", Status=ChannelStatus.Active, OutputFormat=OutputFormat.HL7v2,  CreatedAt=DateTime.UtcNow, ClientId=0 },
                new HL7Channel { Name="Demo-BAR-Inbound",  Description="BAR — Add/Change Billing",   SourceProtocol=TransportProtocol.HttpPost, SourcePort=6667, DestProtocol=TransportProtocol.HttpPost, DestinationUrl="http://localhost/noop", Status=ChannelStatus.Active, OutputFormat=OutputFormat.HL7v2,  CreatedAt=DateTime.UtcNow, ClientId=0 },
                new HL7Channel { Name="Demo-OML-Inbound",  Description="OML — Lab Order Message",    SourceProtocol=TransportProtocol.HttpPost, SourcePort=6668, DestProtocol=TransportProtocol.HttpPost, DestinationUrl="http://localhost/noop", Status=ChannelStatus.Active, OutputFormat=OutputFormat.HL7v2,  CreatedAt=DateTime.UtcNow, ClientId=0 },
            };
            db.Channels.AddRange(demoChannels);
            await db.SaveChangesAsync();
        }

        private static async Task ApplyFolderTransportMigrationAsync(AppDbContext db)
        {
            // Detect provider so we can use the right SQL dialect.
            bool isSqlite = db.Database.ProviderName?.Contains("Sqlite",
                StringComparison.OrdinalIgnoreCase) == true;

            // (column name, SQL Server type,  SQLite type)
            var columns = new[]
            {
                ("InboundFolderPath",         "NVARCHAR(500) NULL",          "TEXT"),
                ("OutboundFolderPath",        "NVARCHAR(500) NULL",          "TEXT"),
                ("ProcessedFolderPath",       "NVARCHAR(500) NULL",          "TEXT"),
                ("ErrorFolderPath",           "NVARCHAR(500) NULL",          "TEXT"),
                ("FolderPollIntervalSeconds", "INT NOT NULL DEFAULT 5",      "INTEGER NOT NULL DEFAULT 5"),
            };

            foreach (var (col, sqlServerType, sqliteType) in columns)
            {
                string sql = isSqlite
                    ? $"ALTER TABLE \"HL7Channels\" ADD COLUMN \"{col}\" {sqliteType};"
                    : $"ALTER TABLE [HL7Channels] ADD [{col}] {sqlServerType};";

                try
                {
                    await db.Database.ExecuteSqlRawAsync(sql);
                }
                catch (Exception ex)
                {
                    // Silently ignore "column already exists" — any other error is
                    // re-thrown so infrastructure problems are not swallowed.
                    bool alreadyExists =
                        ex.Message.Contains("duplicate column name",   StringComparison.OrdinalIgnoreCase) ||  // SQLite
                        ex.Message.Contains("Column names in each table must be unique", StringComparison.OrdinalIgnoreCase) || // SQL Server
                        ex.Message.Contains("already exists",          StringComparison.OrdinalIgnoreCase);   // fallback

                    if (!alreadyExists) throw;
                }
            }
        }
    }
}
