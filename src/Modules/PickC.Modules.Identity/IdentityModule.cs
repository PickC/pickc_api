using FluentValidation;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PickC.Modules.Identity.Application.Services;
using PickC.Modules.Identity.Domain.Entities;
using PickC.Modules.Identity.Domain.Interfaces;
using PickC.Modules.Identity.Infrastructure.Data;
using PickC.Modules.Identity.Infrastructure.Repositories;

namespace PickC.Modules.Identity;

public static class IdentityModule
{
    public static IServiceCollection AddIdentityModule(
        this IServiceCollection services, IConfiguration configuration)
    {
        // DbContext
        services.AddDbContext<IdentityDbContext>(options =>
            options.UseSqlServer(
                configuration.GetConnectionString("PickC"),
                sql => sql.MigrationsHistoryTable("__EFMigrationsHistory", "Security")));

        // JWT Settings
        services.Configure<JwtSettings>(configuration.GetSection("JwtSettings"));

        // Services
        services.AddScoped<IJwtTokenService, JwtTokenService>();
        services.AddScoped<IAuthService, AuthService>();
        services.AddScoped<IPasswordHasher<CustomerCredential>, PasswordHasher<CustomerCredential>>();
        services.AddScoped<ICustomerPasswordHasher, CustomerPasswordHasher>();
        services.AddScoped<IDriverLocationService, DriverLocationService>();
        services.AddScoped<IOtpService, OtpService>();
        services.AddScoped<IOtpCodeGenerator, SecureOtpCodeGenerator>();
        services.AddScoped<IOtpVerifier, OtpVerifier>();
        services.AddScoped<ISignupGrantTokenService, SignupGrantTokenService>();

        // Repositories
        services.AddScoped<IAuthRepository, AuthRepository>();
        services.AddScoped<IPhoneOtpChallengeRepository, PhoneOtpChallengeRepository>();

        services.Configure<OtpSecurityOptions>(configuration.GetSection(OtpSecurityOptions.SectionName));
        services.Configure<SignupGrantSecurityOptions>(configuration.GetSection(SignupGrantSecurityOptions.SectionName));

        // Validators
        services.AddValidatorsFromAssembly(typeof(IdentityModule).Assembly);

        return services;
    }
}
