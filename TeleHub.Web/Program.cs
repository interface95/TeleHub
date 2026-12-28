using TeleHub.Web;
using TeleHub.Web.Configures;
using TeleHub.Web.Middlewares;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddApiEndpoints();
builder.Services.AddTeleHubServices(builder.Configuration, builder.Environment);
builder.Services.ConfigureOptions<ConfigureHttpJsonOptionsSetup>();

var app = builder.Build();

app.EnsureInitialAdminPassword();
app.UseMiddleware<ExceptionHandlingMiddleware>();
app.UseAdminStaticFiles();
app.MapApiEndpoints();

app.Run();

public partial class Program;
