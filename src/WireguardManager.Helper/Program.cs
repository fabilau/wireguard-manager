using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using WireguardManager.Helper;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(options =>
{
    options.ServiceName = "WireguardManagerHelper";
});
builder.Services.AddHostedService<HelperWorker>();

var host = builder.Build();
await host.RunAsync();
