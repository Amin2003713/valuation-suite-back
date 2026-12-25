using Microsoft.Extensions.DependencyInjection;
using System.Reflection;

namespace RequestHandlers;

public static class DependencyInjection
{
    public static IServiceCollection AddHandlers(this IServiceCollection services)
    {
        services.AddMediatR(cfg => cfg.RegisterServicesFromAssembly(Assembly.GetExecutingAssembly()));
        services.AddScoped<Tools.SubmissionPdfService>();
        return services;
    }
}
