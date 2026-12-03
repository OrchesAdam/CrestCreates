using CrestCreates.Data.EFCore.DataSeed;
using CrestCreates.Domain.Settings;
using CrestCreates.Domain.Shared.Settings;
using CrestCreates.Security.Abstractions;
using CrestCreates.TestServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Npgsql;
using SaaSHelpdesk.EntityFrameworkCore;

namespace SaaSHelpdesk.Tests;

/// <summary>
/// S5 bootstrap credential policy regressions against the formal HostIdentityDataSeeder and the
/// formal password hasher. Each test owns an isolated PostgreSQL schema. The policy: a stored hash
/// equal to the recorded seeder origin follows SeedIdentity:Password; an operator-changed hash
/// (stored != origin) is never overwritten; a pre-provenance user is only adopted when its hash
/// provably matches the configured password.
/// </summary>
public sealed class HostIdentityPasswordRotationTests : BaseTest
{
    private const string InitialPassword = "Bootstrap1!Aa";
    private const string RotatedPassword = "Bootstrap2!Bb";
    private const string OperatorPassword = "Operator3!Cc";

    private readonly string _serverConnection =
        ExternalTestServices.RequiredConnectionString("CREST_HELPDESK_TEST_PG_CONNECTION", "PostgreSQL 16");

    public HostIdentityPasswordRotationTests(Fixtures.HelpdeskWebApplicationFactory factory)
        : base(factory)
    {
    }

    [Fact]
    public async Task Fresh_seed_records_the_origin_and_accepts_the_configured_password()
    {
        var (connection, schema) = await CreateSchemaAsync();
        try
        {
            await using var db = new HelpdeskDbContext(OptionsFor(connection));
            await db.Database.GetService<IRelationalDatabaseCreator>().CreateTablesAsync();
            using var hasherScope = Factory.Services.CreateScope();
            var hasher = hasherScope.ServiceProvider.GetRequiredService<IPasswordHasher>();

            await SeedAsync(db, connection, InitialPassword);

            var user = await db.Users.AsNoTracking().SingleAsync(entry => entry.UserName == "admin");
            hasher.VerifyPassword(user.PasswordHash!, InitialPassword).Should().BeTrue();
            var origin = await OriginRecordAsync(db);
            origin.Should().NotBeNull();
            origin!.Value.Should().Be(user.PasswordHash);
        }
        finally
        {
            await DropSchemaAsync(connection, schema);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t ")]
    [InlineData("invalid-policy-input")]
    public async Task Fresh_seed_requires_a_policy_valid_password_before_writing_any_identity_rows(string? password)
    {
        var (connection, schema) = await CreateSchemaAsync();
        try
        {
            await using var db = new HelpdeskDbContext(OptionsFor(connection));
            await db.Database.GetService<IRelationalDatabaseCreator>().CreateTablesAsync();

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => SeedAsync(db, connection, password));

            exception.Message.Should().Contain("SeedIdentity:Password");
            exception.InnerException.Should().BeNull();
            if (!string.IsNullOrWhiteSpace(password))
            {
                Assert.False(exception.ToString().Contains(password, StringComparison.Ordinal));
            }
            db.ChangeTracker.HasChanges().Should().BeFalse();
            (await db.Tenants.AnyAsync()).Should().BeFalse();
            (await db.TenantConnectionStrings.AnyAsync()).Should().BeFalse();
            (await db.Users.AnyAsync()).Should().BeFalse();
            (await db.Roles.AnyAsync()).Should().BeFalse();
            (await db.UserRoles.AnyAsync()).Should().BeFalse();
            (await db.SettingValues.AnyAsync()).Should().BeFalse();
        }
        finally
        {
            await DropSchemaAsync(connection, schema);
        }
    }

    [Fact]
    public async Task Fresh_seed_rejects_an_empty_hash_before_writing_identity_rows()
    {
        var (connection, schema) = await CreateSchemaAsync();
        try
        {
            await using var db = new HelpdeskDbContext(OptionsFor(connection));
            await db.Database.GetService<IRelationalDatabaseCreator>().CreateTablesAsync();
            var hasher = new Mock<IPasswordHasher>();
            hasher.Setup(service => service.HashPassword(It.IsAny<string>())).Returns(string.Empty);

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(
                () => SeedAsync(db, connection, InitialPassword, hasher.Object));

            exception.Message.Should().Contain("SeedIdentity:Password");
            db.ChangeTracker.HasChanges().Should().BeFalse();
            (await db.Tenants.AnyAsync()).Should().BeFalse();
            (await db.Users.AnyAsync()).Should().BeFalse();
        }
        finally
        {
            await DropSchemaAsync(connection, schema);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rerun_without_a_password_change_keeps_the_stored_hash(bool includePassword)
    {
        var (connection, schema) = await CreateSchemaAsync();
        try
        {
            await using var db = new HelpdeskDbContext(OptionsFor(connection));
            await db.Database.GetService<IRelationalDatabaseCreator>().CreateTablesAsync();
            await SeedAsync(db, connection, InitialPassword);
            var hashBefore = (await db.Users.AsNoTracking().SingleAsync(entry => entry.UserName == "admin")).PasswordHash;

            await SeedAsync(db, connection, includePassword ? InitialPassword : null);

            var user = await db.Users.AsNoTracking().SingleAsync(entry => entry.UserName == "admin");
            user.PasswordHash.Should().Be(hashBefore);
        }
        finally
        {
            await DropSchemaAsync(connection, schema);
        }
    }

    [Fact]
    public async Task Rotating_the_configured_password_invalidates_the_old_seeder_hash()
    {
        var (connection, schema) = await CreateSchemaAsync();
        try
        {
            await using var db = new HelpdeskDbContext(OptionsFor(connection));
            await db.Database.GetService<IRelationalDatabaseCreator>().CreateTablesAsync();
            using var hasherScope = Factory.Services.CreateScope();
            var hasher = hasherScope.ServiceProvider.GetRequiredService<IPasswordHasher>();
            await SeedAsync(db, connection, InitialPassword);
            var oldHash = (await db.Users.AsNoTracking().SingleAsync(entry => entry.UserName == "admin")).PasswordHash!;

            await SeedAsync(db, connection, RotatedPassword);

            var user = await db.Users.AsNoTracking().SingleAsync(entry => entry.UserName == "admin");
            hasher.VerifyPassword(user.PasswordHash!, InitialPassword).Should().BeFalse(
                "the old bootstrap credential must stop authenticating after the configured rotation");
            hasher.VerifyPassword(user.PasswordHash!, RotatedPassword).Should().BeTrue();
            user.PasswordHash.Should().NotBe(oldHash);
            (await OriginRecordAsync(db))!.Value.Should().Be(user.PasswordHash);
        }
        finally
        {
            await DropSchemaAsync(connection, schema);
        }
    }

    [Fact]
    public async Task Invalid_rotation_keeps_the_existing_hash_origin_and_tenant_connection()
    {
        var (connection, schema) = await CreateSchemaAsync();
        try
        {
            await using var db = new HelpdeskDbContext(OptionsFor(connection));
            await db.Database.GetService<IRelationalDatabaseCreator>().CreateTablesAsync();
            await SeedAsync(db, connection, InitialPassword);
            var originalHash = (await OriginRecordAsync(db))!.Value;
            db.ChangeTracker.Clear();

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                SeedAsync(db, connection + ";Application Name=seed-rotation-test", "invalid-policy-input"));

            exception.Message.Should().Contain("SeedIdentity:Password");
            db.ChangeTracker.HasChanges().Should().BeFalse();
            var user = await db.Users.AsNoTracking().SingleAsync();
            Assert.True(user.PasswordHash == originalHash);
            Assert.True((await OriginRecordAsync(db))!.Value == originalHash);
            var tenantConnection = await db.TenantConnectionStrings.AsNoTracking().SingleAsync();
            Assert.True(tenantConnection.Value == connection);
        }
        finally
        {
            await DropSchemaAsync(connection, schema);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_operator_changed_password_is_never_overwritten_by_upgrade(bool usePolicyValidPassword)
    {
        var (connection, schema) = await CreateSchemaAsync();
        try
        {
            await using var db = new HelpdeskDbContext(OptionsFor(connection));
            await db.Database.GetService<IRelationalDatabaseCreator>().CreateTablesAsync();
            using var hasherScope = Factory.Services.CreateScope();
            var hasher = hasherScope.ServiceProvider.GetRequiredService<IPasswordHasher>();
            await SeedAsync(db, connection, InitialPassword);

            var user = await db.Users.SingleAsync(entry => entry.UserName == "admin");
            user.PasswordHash = hasher.HashPassword(OperatorPassword);
            await db.SaveChangesAsync();

            await SeedAsync(db, connection, usePolicyValidPassword ? RotatedPassword : "invalid-policy-input");

            var persisted = await db.Users.AsNoTracking().SingleAsync(entry => entry.UserName == "admin");
            hasher.VerifyPassword(persisted.PasswordHash!, OperatorPassword).Should().BeTrue();
            hasher.VerifyPassword(persisted.PasswordHash!, RotatedPassword).Should().BeFalse();
        }
        finally
        {
            await DropSchemaAsync(connection, schema);
        }
    }

    [Fact]
    public async Task A_legacy_user_with_unknown_origin_is_left_untouched()
    {
        var (connection, schema) = await CreateSchemaAsync();
        try
        {
            await using var db = new HelpdeskDbContext(OptionsFor(connection));
            await db.Database.GetService<IRelationalDatabaseCreator>().CreateTablesAsync();
            using var hasherScope = Factory.Services.CreateScope();
            var hasher = hasherScope.ServiceProvider.GetRequiredService<IPasswordHasher>();
            await SeedAsync(db, connection, InitialPassword);
            var origin = await OriginRecordAsync(db);
            var trackedOrigin = await db.SettingValues.SingleAsync(setting => setting.Id == origin!.Id);
            db.SettingValues.Remove(trackedOrigin);
            var user = await db.Users.SingleAsync(entry => entry.UserName == "admin");
            user.PasswordHash = hasher.HashPassword(OperatorPassword);
            await db.SaveChangesAsync();

            await SeedAsync(db, connection, RotatedPassword);

            var persisted = await db.Users.AsNoTracking().SingleAsync(entry => entry.UserName == "admin");
            hasher.VerifyPassword(persisted.PasswordHash!, OperatorPassword).Should().BeTrue();
            (await OriginRecordAsync(db)).Should().BeNull(
                "an unprovable origin must not be fabricated from an operator-chosen hash");
        }
        finally
        {
            await DropSchemaAsync(connection, schema);
        }
    }

    [Fact]
    public async Task A_legacy_user_matching_the_configuration_is_adopted_and_then_rotates()
    {
        var (connection, schema) = await CreateSchemaAsync();
        try
        {
            await using var db = new HelpdeskDbContext(OptionsFor(connection));
            await db.Database.GetService<IRelationalDatabaseCreator>().CreateTablesAsync();
            using var hasherScope = Factory.Services.CreateScope();
            var hasher = hasherScope.ServiceProvider.GetRequiredService<IPasswordHasher>();
            await SeedAsync(db, connection, InitialPassword);
            var origin = await OriginRecordAsync(db);
            var trackedOrigin = await db.SettingValues.SingleAsync(setting => setting.Id == origin!.Id);
            db.SettingValues.Remove(trackedOrigin);
            await db.SaveChangesAsync();

            await SeedAsync(db, connection, InitialPassword);
            (await OriginRecordAsync(db)).Should().NotBeNull();

            await SeedAsync(db, connection, RotatedPassword);
            var user = await db.Users.AsNoTracking().SingleAsync(entry => entry.UserName == "admin");
            hasher.VerifyPassword(user.PasswordHash!, InitialPassword).Should().BeFalse();
            hasher.VerifyPassword(user.PasswordHash!, RotatedPassword).Should().BeTrue();
        }
        finally
        {
            await DropSchemaAsync(connection, schema);
        }
    }

    [Fact]
    public async Task Legacy_public_bootstrap_hash_is_rotated_to_the_configured_password()
    {
        var legacyPublicPassword = SaaSHelpdesk.Web.HelpdeskSampleCredentials.PublicBootstrapPasswordCandidates[0];
        var (connection, schema) = await CreateSchemaAsync();
        try
        {
            await using var db = new HelpdeskDbContext(OptionsFor(connection));
            await db.Database.GetService<IRelationalDatabaseCreator>().CreateTablesAsync();
            using var hasherScope = Factory.Services.CreateScope();
            var hasher = hasherScope.ServiceProvider.GetRequiredService<IPasswordHasher>();
            await SeedAsync(db, connection, InitialPassword);
            await RemoveOriginAndSetHashAsync(db, hasher.HashPassword(legacyPublicPassword));

            await RunLegacyRotationAsync(db, RotatedPassword, hasher);

            var persisted = await db.Users.AsNoTracking().SingleAsync(entry => entry.UserName == "admin");
            hasher.VerifyPassword(persisted.PasswordHash!, RotatedPassword).Should().BeTrue();
            hasher.VerifyPassword(persisted.PasswordHash!, legacyPublicPassword).Should().BeFalse(
                "a provably public bootstrap password must stop authenticating after upgrade");
            (await OriginRecordAsync(db))!.Value.Should().Be(persisted.PasswordHash);
        }
        finally
        {
            await DropSchemaAsync(connection, schema);
        }
    }

    [Fact]
    public async Task Legacy_rotation_leaves_an_operator_chosen_hash_untouched()
    {
        var (connection, schema) = await CreateSchemaAsync();
        try
        {
            await using var db = new HelpdeskDbContext(OptionsFor(connection));
            await db.Database.GetService<IRelationalDatabaseCreator>().CreateTablesAsync();
            using var hasherScope = Factory.Services.CreateScope();
            var hasher = hasherScope.ServiceProvider.GetRequiredService<IPasswordHasher>();
            await SeedAsync(db, connection, InitialPassword);
            await RemoveOriginAndSetHashAsync(db, hasher.HashPassword(OperatorPassword));

            await RunLegacyRotationAsync(db, RotatedPassword, hasher);

            var persisted = await db.Users.AsNoTracking().SingleAsync(entry => entry.UserName == "admin");
            hasher.VerifyPassword(persisted.PasswordHash!, OperatorPassword).Should().BeTrue();
            (await OriginRecordAsync(db)).Should().BeNull(
                "a non-public legacy hash is operator-chosen and must not be rotated or adopted");
        }
        finally
        {
            await DropSchemaAsync(connection, schema);
        }
    }

    private static async Task RemoveOriginAndSetHashAsync(HelpdeskDbContext db, string hash)
    {
        var origin = await OriginRecordAsync(db);
        db.SettingValues.Remove(await db.SettingValues.SingleAsync(setting => setting.Id == origin!.Id));
        var user = await db.Users.SingleAsync(entry => entry.UserName == "admin");
        user.PasswordHash = hash;
        await db.SaveChangesAsync();
    }

    private async Task RunLegacyRotationAsync(HelpdeskDbContext db, string password, IPasswordHasher hasher)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SeedIdentity:Password"] = password,
            })
            .Build();
        var seeder = new SaaSHelpdesk.Web.HelpdeskLegacyBootstrapPasswordSeeder(
            db, hasher, configuration,
            NullLogger<SaaSHelpdesk.Web.HelpdeskLegacyBootstrapPasswordSeeder>.Instance);
        await seeder.SeedAsync();
    }

    private async Task SeedAsync(HelpdeskDbContext db, string connection, string? password, IPasswordHasher? hasher = null)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SeedIdentity:Password"] = password,
                ["ConnectionStrings:Default"] = connection,
            })
            .Build();
        using var scope = Factory.Services.CreateScope();
        var seeder = new HostIdentityDataSeeder(
            db,
            hasher ?? scope.ServiceProvider.GetRequiredService<IPasswordHasher>(),
            scope.ServiceProvider.GetRequiredService<IPasswordPolicyValidator>(),
            configuration,
            NullLogger<HostIdentityDataSeeder>.Instance);
        await seeder.SeedAsync();
    }

    private static async Task<SettingValue?> OriginRecordAsync(HelpdeskDbContext db)
    {
        var tenantId = (await db.Tenants.AsNoTracking().SingleAsync(entry => entry.Name == "host")).Id;
        var name = HostIdentityDataSeeder.PasswordOriginSettingPrefix + tenantId + "|admin";
        return await db.SettingValues.AsNoTracking()
            .SingleOrDefaultAsync(setting => setting.Name == name && setting.Scope == SettingScope.Global);
    }

    private async Task<(string Connection, string Schema)> CreateSchemaAsync()
    {
        var schema = "seedpwd_" + Guid.NewGuid().ToString("N")[..10];
        await using var connection = new NpgsqlConnection(_serverConnection);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"""CREATE SCHEMA IF NOT EXISTS "{schema}";""";
        await command.ExecuteNonQueryAsync();
        return (_serverConnection + ";Search Path=" + schema, schema);
    }

    private static async Task DropSchemaAsync(string connectionString, string schema)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"DROP SCHEMA IF EXISTS \"{schema}\" CASCADE;";
        await command.ExecuteNonQueryAsync();
    }

    private static DbContextOptions<HelpdeskDbContext> OptionsFor(string connectionString)
        => new DbContextOptionsBuilder<HelpdeskDbContext>()
            .UseNpgsql(connectionString)
            .Options;
}
