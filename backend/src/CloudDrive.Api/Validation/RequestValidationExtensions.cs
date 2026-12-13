using CloudDrive.Api.Identity;
using CloudDrive.Application;

namespace CloudDrive.Api.Validation;

public static class RequestValidationExtensions
{
    public static IServiceCollection AddRequestValidators(this IServiceCollection services)
    {
        services.AddScoped<IRequestValidator<RegisterRequest>, RegisterRequestValidator>();
        services.AddScoped<IRequestValidator<LoginRequest>, LoginRequestValidator>();
        services.AddScoped<IRequestValidator<ConfirmRequest>, ConfirmRequestValidator>();
        services.AddScoped<IRequestValidator<ResetRequest>, ResetRequestValidator>();
        services.AddScoped<IRequestValidator<EmailRequest>, EmailRequestValidator>();
        services.AddScoped<IRequestValidator<ProfileRequest>, ProfileRequestValidator>();
        services.AddScoped<IRequestValidator<FolderRequest>, FolderRequestValidator>();
        services.AddScoped<IRequestValidator<RenameRequest>, RenameRequestValidator>();
        services.AddScoped<IRequestValidator<MoveRequest>, MoveRequestValidator>();
        services.AddScoped<IRequestValidator<CopyRequest>, CopyRequestValidator>();
        services.AddScoped<IRequestValidator<RestoreRequest>, RestoreRequestValidator>();
        services.AddScoped<IRequestValidator<PartsRequest>, PartsRequestValidator>();
        services.AddScoped<IRequestValidator<GrantRequest>, GrantRequestValidator>();
        services.AddScoped<IRequestValidator<ResolveRequest>, ResolveRequestValidator>();
        services.AddScoped<IRequestValidator<QuotaRequest>, QuotaRequestValidator>();
        services.AddScoped<IRequestValidator<UploadRequest>, UploadRequestValidator>();
        services.AddScoped<IRequestValidator<ShareRequest>, ShareRequestValidator>();
        services.AddScoped<IRequestValidator<Dictionary<string, string>>, MetadataRequestValidator>();
        return services;
    }

    public static RouteHandlerBuilder WithRequestValidation<TRequest>(this RouteHandlerBuilder builder)
        where TRequest : class
    {
        return builder.AddEndpointFilterFactory((context, next) =>
        {
            var parameters = context.MethodInfo.GetParameters();
            var index = Array.FindIndex(parameters, parameter => parameter.ParameterType == typeof(TRequest));
            if (index < 0)
                throw new InvalidOperationException($"The endpoint must have a {typeof(TRequest).Name} parameter.");

            return invocation =>
            {
                var validator = invocation.HttpContext.RequestServices.GetRequiredService<IRequestValidator<TRequest>>();
                validator.Validate(invocation.GetArgument<TRequest>(index));
                return next(invocation);
            };
        });
    }
}
