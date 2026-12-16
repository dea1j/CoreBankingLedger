using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Threading.RateLimiting;
using CoreBankingLedger.API.Extensions;
using CoreBankingLedger.Application.Common.Interfaces;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.Tokens;

namespace CoreBankingLedger.API.Security;

public static class SecurityExtensions
{
    public const string UnauthorizedErrorCode = "Auth.Unauthorized";
    public const string ForbiddenErrorCode = "Auth.Forbidden";
    public const string RateLimitExceededErrorCode = "RateLimit.Exceeded";

    internal const string UnauthorizedTypeUri = "https://tools.ietf.org/html/rfc9110#section-15.5.2";
    internal const string ForbiddenTypeUri = "https://tools.ietf.org/html/rfc9110#section-15.5.4";
    internal const string TooManyRequestsTypeUri = "https://tools.ietf.org/html/rfc6585#section-4";

    private static readonly JsonSerializerOptions ProblemJsonSerializerOptions = new(JsonSerializerDefaults.Web);

    public static WebApplicationBuilder AddLedgerSecurity(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        var jwtSection = builder.Configuration.GetSection(JwtOptions.SectionName);
        var jwtOptions = new JwtOptions();
        jwtSection.Bind(jwtOptions);
        builder.Services.Configure<JwtOptions>(jwtSection);

        var rateLimitingSection = builder.Configuration.GetSection(RateLimitingOptions.SectionName);
        var rateLimitingOptions = new RateLimitingOptions();
        rateLimitingSection.Bind(rateLimitingOptions);
        builder.Services.Configure<RateLimitingOptions>(rateLimitingSection);

        SymmetricSecurityKey? signingKey = null;
        if (!string.IsNullOrWhiteSpace(jwtOptions.SigningKey))
        {
            var keyBytes = Encoding.UTF8.GetBytes(jwtOptions.SigningKey);
            if (keyBytes.Length < JwtOptions.MinimumSigningKeyByteLength)
            {
                throw new InvalidOperationException(
                    $"Configuration '{JwtOptions.SectionName}:SigningKey' must be at least "
                    + $"{JwtOptions.MinimumSigningKeyByteLength} UTF-8 bytes for HS256 JWT validation.");
            }

            signingKey = new SymmetricSecurityKey(keyBytes);
        }

        builder.Services.AddHttpContextAccessor();
        builder.Services.Replace(ServiceDescriptor.Scoped<IAuditContextAccessor, HttpAuditContextAccessor>());

        builder.Services
            .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options =>
            {
                options.RequireHttpsMetadata = jwtOptions.RequireHttpsMetadata;
                options.SaveToken = false;

                if (!string.IsNullOrWhiteSpace(jwtOptions.Authority))
                {
                    options.Authority = jwtOptions.Authority.Trim();
                }

                var validationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = jwtOptions.Issuer,
                    ValidateAudience = true,
                    ValidAudience = jwtOptions.Audience,
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    ClockSkew = TimeSpan.FromSeconds(30)
                };

                if (signingKey is not null)
                {
                    validationParameters.IssuerSigningKey = signingKey;
                }

                options.TokenValidationParameters = validationParameters;

                options.Events = new JwtBearerEvents
                {
                    OnChallenge = async context =>
                    {
                        context.HandleResponse();

                        if (context.Response.HasStarted)
                        {
                            return;
                        }

                        if (!context.Response.Headers.ContainsKey("WWW-Authenticate"))
                        {
                            context.Response.Headers.Append("WWW-Authenticate", JwtBearerDefaults.AuthenticationScheme);
                        }

                        var detail = context.AuthenticateFailure switch
                        {
                            SecurityTokenExpiredException => "The access token has expired.",
                            not null => "The access token is invalid.",
                            _ => "Authentication is required to access this resource."
                        };

                        await WriteSecurityProblemDetailsAsync(
                            context.HttpContext,
                            StatusCodes.Status401Unauthorized,
                            "Unauthorized",
                            UnauthorizedErrorCode,
                            detail,
                            UnauthorizedTypeUri,
                            context.HttpContext.RequestAborted);
                    },
                    OnForbidden = async context =>
                    {
                        if (context.Response.HasStarted)
                        {
                            return;
                        }

                        await WriteSecurityProblemDetailsAsync(
                            context.HttpContext,
                            StatusCodes.Status403Forbidden,
                            "Forbidden",
                            ForbiddenErrorCode,
                            "You do not have the required scope or role to access this resource.",
                            ForbiddenTypeUri,
                            context.HttpContext.RequestAborted);
                    }
                };
            });

        builder.Services.AddAuthorization(options =>
        {
            options.AddPolicy(LedgerPolicies.Read, policy =>
                policy.RequireAuthenticatedUser()
                    .RequireAssertion(context =>
                        LedgerPolicies.HasRequiredScopeOrAdmin(context.User, LedgerScopes.Read)));

            options.AddPolicy(LedgerPolicies.Write, policy =>
                policy.RequireAuthenticatedUser()
                    .RequireAssertion(context =>
                        LedgerPolicies.HasRequiredScopeOrAdmin(context.User, LedgerScopes.Write)));

            options.AddPolicy(LedgerPolicies.Admin, policy =>
                policy.RequireAuthenticatedUser()
                    .RequireAssertion(context =>
                        LedgerPolicies.HasRequiredScopeOrAdmin(context.User, LedgerScopes.Admin)));
        });

        var permitLimit = Math.Max(1, rateLimitingOptions.PermitLimit);
        var windowSeconds = Math.Max(1, rateLimitingOptions.WindowSeconds);
        var queueLimit = Math.Max(0, rateLimitingOptions.QueueLimit);

        builder.Services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

            options.AddPolicy(RateLimitingOptions.WritePolicyName, httpContext =>
            {
                if (!rateLimitingOptions.Enabled)
                {
                    return RateLimitPartition.GetNoLimiter("disabled");
                }

                var partitionKey = ResolveRateLimitPartitionKey(httpContext);

                return RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey,
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = permitLimit,
                        Window = TimeSpan.FromSeconds(windowSeconds),
                        QueueLimit = queueLimit,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        AutoReplenishment = true
                    });
            });

            options.OnRejected = async (context, cancellationToken) =>
            {
                var retryAfterSeconds = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter)
                    ? Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds))
                    : windowSeconds;

                context.HttpContext.Response.Headers.RetryAfter =
                    retryAfterSeconds.ToString(CultureInfo.InvariantCulture);

                await WriteSecurityProblemDetailsAsync(
                    context.HttpContext,
                    StatusCodes.Status429TooManyRequests,
                    "Too many requests",
                    RateLimitExceededErrorCode,
                    $"Rate limit exceeded. Retry after {retryAfterSeconds} seconds.",
                    TooManyRequestsTypeUri,
                    cancellationToken);
            };
        });

        return builder;
    }

    internal static string ResolveRateLimitPartitionKey(HttpContext httpContext)
    {
        var actorId = HttpAuditContextAccessor.ResolveActorId(httpContext);
        if (!string.IsNullOrWhiteSpace(actorId))
        {
            return $"actor:{actorId}";
        }

        if (httpContext.Connection.RemoteIpAddress is { } remoteIp)
        {
            return $"ip:{remoteIp}";
        }

        return "anonymous";
    }

    private static async Task WriteSecurityProblemDetailsAsync(
        HttpContext httpContext,
        int statusCode,
        string title,
        string errorCode,
        string detail,
        string typeUri,
        CancellationToken cancellationToken)
    {
        var problemDetails = new ProblemDetails
        {
            Status = statusCode,
            Title = title,
            Detail = detail,
            Type = typeUri,
            Instance = httpContext.Request.Path.ToString()
        };

        problemDetails.Extensions[ResultExtensions.TraceIdExtensionKey] = ResultExtensions.ResolveTraceId(httpContext);
        problemDetails.Extensions[ResultExtensions.ErrorCodeExtensionKey] = errorCode;

        httpContext.Response.StatusCode = statusCode;

        var problemDetailsService = httpContext.RequestServices.GetService<IProblemDetailsService>();
        if (problemDetailsService is not null)
        {
            var written = await problemDetailsService.TryWriteAsync(new ProblemDetailsContext
            {
                HttpContext = httpContext,
                ProblemDetails = problemDetails
            });

            if (written)
            {
                return;
            }
        }

        httpContext.Response.ContentType = ResultExtensions.ProblemJsonContentType;
        await httpContext.Response.WriteAsJsonAsync(
            problemDetails,
            ProblemJsonSerializerOptions,
            contentType: ResultExtensions.ProblemJsonContentType,
            cancellationToken: cancellationToken);
    }
}
