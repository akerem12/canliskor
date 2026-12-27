using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace CanliSkor.Core.Accounts;

public static class AccountRegistration
{
    /// <summary>Always there: the privacy notice and the clean-up go by them too.</summary>
    internal static IServiceCollection AddAccountOptions(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<AccountOptions>()
            .Bind(configuration.GetSection(AccountOptions.SectionName))
            .PostConfigure(options => options.SiteUrl ??= configuration["RENDER_EXTERNAL_URL"])
            .ValidateDataAnnotations()
            .Validate(
                options => options.SiteUrl is null || (Uri.TryCreate(options.SiteUrl, UriKind.Absolute, out var url) && url.Scheme is "https" or "http"),
                "Accounts:SiteUrl must be the site's address, such as https://example.org.")
            .ValidateOnStart();
        return services;
    }

    /// <summary>
    /// The accounts' own logic, for whoever has a place to keep them (<see cref="IAccountStore"/> and the like).
    /// Without a database none of this is there, and the site has no accounts.
    /// </summary>
    public static IServiceCollection AddAccounts(this IServiceCollection services)
    {
        // Ours first: Identity only adds what isn't there yet.
        services.AddScoped<IUserValidator<Account>, AccountValidator>();
        services.AddScoped<IPasswordValidator<Account>, PasswordRules>();
        services.AddIdentityCore<Account>();

        services.AddSingleton<PasswordWork>();
        services.AddSingleton<EmailOutbox>();
        services.AddScoped<AccountService>();
        services.AddScoped<UserDataService>();
        return services;
    }
}
