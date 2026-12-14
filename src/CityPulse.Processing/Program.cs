using CityPulse.Core;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

var builder = FunctionsApplication.CreateBuilder(args);

// Episode 16: the Functions host sends logs and traces to Application Insights by itself
// (APPLICATIONINSIGHTS_CONNECTION_STRING is set in Bicep).

// Same pipeline as the laptop. Only the stores behind it change (see CoreSetup).
builder.Services.AddCityPulseCore(builder.Configuration);
builder.Services.AddSignalRServiceRealtime(builder.Configuration);
builder.Services.AddHttpClient();

builder.Build().Run();
