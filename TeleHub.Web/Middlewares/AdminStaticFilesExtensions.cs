namespace TeleHub.Web.Middlewares;

public static class AdminStaticFilesExtensions
{
    public static WebApplication UseAdminStaticFiles(this WebApplication app)
    {
        var rawPrefix = app.Configuration["TeleHub:AdminPathPrefix"]?.Trim().Trim('/');
        if (string.IsNullOrEmpty(rawPrefix))
        {
            app.UseDefaultFiles();
            app.UseStaticFiles();
            return app;
        }

        var requestPath = new PathString("/" + rawPrefix);
        app.UseDefaultFiles(new DefaultFilesOptions
        {
            RequestPath = requestPath,
        });
        app.UseStaticFiles(new StaticFileOptions
        {
            RequestPath = requestPath,
        });
        return app;
    }
}
