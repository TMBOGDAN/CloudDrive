using CloudDrive.Application;
using CloudDrive.Infrastructure.ObjectStorage;
using CloudDrive.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.DataProtection;

namespace CloudDrive.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddCloudDrive(this IServiceCollection services, IConfiguration config)
    {
        services.AddDbContext<AppDbContext>(o => o.UseNpgsql(config.GetConnectionString("Database")
            ?? throw new InvalidOperationException("ConnectionStrings:Database is required."), pg => pg.SetPostgresVersion(17, 0)));
        services.AddIdentityCore<AppUser>(o =>
        {
            o.User.RequireUniqueEmail = true; o.Password.RequiredLength = 12;
            o.Lockout.MaxFailedAccessAttempts = 5; o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
            o.SignIn.RequireConfirmedEmail = true;
        }).AddRoles<IdentityRole<Guid>>().AddEntityFrameworkStores<AppDbContext>().AddDefaultTokenProviders();
        var keyDirectory = config["App:KeyDirectory"] ?? Path.Combine(Directory.GetCurrentDirectory(), ".keys");
        Directory.CreateDirectory(keyDirectory);
        services.AddDataProtection().SetApplicationName("CloudDrive").PersistKeysToFileSystem(new DirectoryInfo(keyDirectory));
        services.Configure<StorageOptions>(config.GetSection("Storage"));
        services.AddSingleton<IObjectStore, S3ObjectStore>();
        services.AddScoped<WorkspaceStore>();
        services.AddScoped<IUploadRepository>(s => s.GetRequiredService<WorkspaceStore>());
        services.AddScoped<UploadCoordinator>();
        services.AddScoped<JobProcessor>();
        services.AddScoped<EmailSender>();
        return services;
    }
}
