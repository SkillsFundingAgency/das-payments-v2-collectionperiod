using Azure.Messaging.ServiceBus.Administration;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Identity.Web;
using SFA.DAS.Payments.Application.Repositories;
using SFA.DAS.Payments.CollectionPeriod.Application.Configuration;
using SFA.DAS.Payments.CollectionPeriod.Application.Handlers;
using SFA.DAS.Payments.CollectionPeriod.Application.Mappers;
using SFA.DAS.Payments.CollectionPeriod.Application.Processors;
using SFA.DAS.Payments.CollectionPeriod.Application.Repositories;
using SFA.DAS.Payments.CollectionPeriod.Application.Services;
using SFA.DAS.Payments.CollectionPeriod.Application.Validators;
using SFA.DAS.Payments.CollectionPeriod.Infrastructure.Messaging;
using Azure.Identity;

var builder = FunctionsApplication.CreateBuilder(args);

builder.ConfigureFunctionsWebApplication();

builder.Services
 .AddApplicationInsightsTelemetryWorkerService()
 .ConfigureFunctionsApplicationInsights();

builder.Configuration.AddJsonFile("local.settings.json", optional: true, reloadOnChange: true);
builder.Configuration.AddEnvironmentVariables();
builder.Services
    .AddOptions<CollectionPeriodServiceConfiguration>()
    .Bind(builder.Configuration)
    .ValidateOnStart();

builder.Services.AddMicrosoftIdentityWebAppAuthentication(builder.Configuration)
    .EnableTokenAcquisitionToCallDownstreamApi()
    .AddInMemoryTokenCaches();

builder.Services.AddDbContext<IPaymentsDataContext, PaymentsDataContext>(options =>
{
    options.UseSqlServer(Environment.GetEnvironmentVariable("PaymentsConnectionString"));
});

builder.Services.AddDbContext<IPeriodEndDataContext, PeriodEndDataContext>(options =>
{
    options.UseSqlServer(Environment.GetEnvironmentVariable("PaymentsConnectionString"));
});

builder.Services.AddHttpClient<ISLDJobManagementAPIService, SLDJobManagementAPIService>((sp, client) =>
{
    var endpoint = Environment.GetEnvironmentVariable("SLDJobManagementAPIEndpoint");

    if (string.IsNullOrEmpty(endpoint))
    {
        throw new Exception("SLDJobManagementAPIEndpoint is missing");
    }

    client.BaseAddress = new Uri(endpoint);
}).AddMicrosoftIdentityMessageHandler(options =>
{
    options.Scopes = [$"{builder.Configuration["AzureAd:Audience"]}/.default"];
    options.RequestAppToken = true;
})
.ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
{
    ServerCertificateCustomValidationCallback = (_, cert, _, _) =>
    {
        var thumbprint = Environment.GetEnvironmentVariable("Thumbprint");

        if (string.IsNullOrEmpty(thumbprint))
        {
            throw new Exception("Thumbprint is missing");
        }

        if (cert == null)
        {
            throw new Exception("SLD certificate was not returned with message");
        }
        return cert.Thumbprint == thumbprint;
    }
}); 

builder.Services.AddScoped<IPaymentsDataContext, PaymentsDataContext>();
builder.Services.AddScoped<ICollectionPeriodRepository, CollectionPeriodRepository>();
builder.Services.AddScoped<ICollectionPeriodFunctionProcessor, CollectionPeriodFunctionProcessor>();
builder.Services.AddScoped<ICollectionPeriodMapper, CollectionPeriodMapper>();
builder.Services.AddScoped<ICollectionPeriodHttpTriggerInputValidator, CollectionPeriodHttpTriggerInputValidator>();
builder.Services.AddScoped<ISyncCollectionPeriodMapper, SyncCollectionPeriodMapper>();
builder.Services.AddScoped<ISyncCollectionPeriodsProcessor, SyncCollectionPeriodsFunctionProcessor>();
builder.Services.AddScoped<IPeriodEndStoppedEventHandler, PeriodEndStoppedEventHandler>();
builder.Services.AddScoped<IPeriodEndRepository, PeriodEndRepository>();
builder.Services.AddSingleton<Func<string, ServiceBusAdministrationClient>>(
    _ => serviceBusNamespace =>
        new ServiceBusAdministrationClient(
            serviceBusNamespace,
            new DefaultAzureCredential()));
builder.Services.AddHostedService<SetupMessagingInfrastructure>();

builder.Build().Run();
