using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Extensions.OpenApi.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using TaskCategorisation.Api.Auth;
using TaskCategorisation.Api.Calendar;
using TaskCategorisation.Api.Data;

var host = new HostBuilder()
    .ConfigureFunctionsWebApplication()
    .ConfigureOpenApi()
    .ConfigureServices(services =>
    {
        services.AddApplicationInsightsTelemetryWorkerService();
        services.ConfigureFunctionsApplicationInsights();

        services.AddSingleton<IEntraAuthenticator, EntraAuthenticator>();
        services.AddSingleton<ISqlConnectionFactory, SqlConnectionFactory>();
        services.AddSingleton<IRoleRepository, RoleRepository>();
        services.AddSingleton<IGoalRepository, GoalRepository>();
        services.AddSingleton<ITaskRepository, TaskRepository>();
        services.AddHttpClient();
        services.AddSingleton<ICalendarService, GraphCalendar>();
        services.AddSingleton<ITaskCalendarSync, TaskCalendarSync>();
    })
    .Build();

host.Run();
